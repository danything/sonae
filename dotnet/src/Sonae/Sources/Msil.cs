using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>
/// 点の properties (src/lib/map/marine.ts の MarinePoint)。サーバーが海しるの属性から作る (画面は海しるの属性の名前を使わない)。
/// <c>Kind</c> は gnssa (海底地殻変動観測点)・volcano (海域火山データベース)・office (海上保安部署等)・tide (潮汐推算の地点)
/// </summary>
public sealed record MarinePoint
{
    public string Kind { get; init; } = "";
    public required string Name { get; init; }
    /// <summary>海域火山: 位置を示す点の名前。火山の名前と同じなら無し</summary>
    public string? Point { get; init; }
    /// <summary>海底地殻変動観測点: 設置水深 (m)</summary>
    public double? DepthM { get; init; }
    /// <summary>海域火山: 標高 (m)。海の下は負</summary>
    public double? HeightM { get; init; }
    public string? Org { get; init; }
    public string? Since { get; init; }
    public string? Basis { get; init; }
    /// <summary>海上保安庁のページ (https だけ)</summary>
    public string? Url { get; init; }
    /// <summary>海上保安部署等: 所在地 (郵便番号を前に付けたもの)</summary>
    public string? Address { get; init; }
    public string? Phone { get; init; }
    /// <summary>潮汐推算の地点: 地点のコード (<c>/api/tide?station=</c> に渡す)</summary>
    public string? Code { get; init; }
}

public sealed record MarineGeometry(double[] Coordinates)
{
    [JsonPropertyOrder(-1)]
    public string Type { get; init; } = "Point";
}

public sealed record MarineFeature(MarineGeometry Geometry, MarinePoint Properties)
{
    [JsonPropertyOrder(-1)]
    public string Type { get; init; } = "Feature";
}

public sealed record MarineCollection(List<MarineFeature> Features)
{
    [JsonPropertyOrder(-1)]
    public string Type { get; init; } = "FeatureCollection";
}

/// <summary>置いてある点 (形は確かめずに、置いたまま渡す)</summary>
public sealed record StoredCollection(List<JsonElement> Features)
{
    [JsonPropertyOrder(-1)]
    public string Type { get; init; } = "FeatureCollection";
}

/// <summary><c>/api/marine</c> の答え。キーが無ければ <c>Enabled</c> が false で点は空 (層を出さない)</summary>
public sealed record MarineResponse(bool Enabled, Dictionary<string, string> FetchedAt, StoredCollection Data);

/// <summary>潮汐推算の 1 日分 (marine.ts の TideDay)。<c>Start</c> は最初の値の時刻、<c>StepSec</c> は値の間隔 (秒)</summary>
public sealed record TideDay(string Code, string Date, string Start, double StepSec, List<double> Tide);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MarineCollection))]
[JsonSerializable(typeof(MarineResponse))]
[JsonSerializable(typeof(TideDay))]
[JsonSerializable(typeof(List<MarinePoint>))]
public sealed partial class MsilJson : JsonSerializerContext
{
    /// <summary>日本語を逃がさずに書く (JSON.stringify と同じ)</summary>
    public static MsilJson Plain { get; } = new(new JsonSerializerOptions(Json.Options) { TypeInfoResolver = null });
}

/// <summary>
/// 海しるの 1 つの層。<c>Path</c>・<c>Layer</c> は <c>https://api.msil.go.jp/&lt;path&gt;/v2/MapServer/&lt;layer&gt;/query</c>。
/// <c>Url</c> は ArcGIS の MapServer ではない API (潮汐推算の地点の一覧) の URL。あれば Path・Layer からは組まず、続きも取らない
/// </summary>
public sealed record MsilLayer(string Kind, string Path, int Layer, Func<JsonElement?, MarinePoint?> Parse, string? Url = null);

/// <summary>取得せずに断ったとき (地点が無い・回数の上限)。文はそのまま画面に出す。<c>Status</c> は 404 か 429</summary>
public sealed class TideRefused(string message, int status) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed record MsilOptions
{
    public HttpClient? Http { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public Func<long>? Now { get; init; }
    public Action<string>? Log { get; init; }
    public Action<SourceStatus>? OnStatus { get; init; }
}

/// <summary>
/// 海しる (海上保安庁の海洋状況表示システム) の API から、地図の点の層を 1 日 1 回取る (msil.ts。docs/design.md の 2.11)。
///
/// - 取るのは海底地殻変動観測点・海域火山データベース・海上保安部署等・潮汐推算の地点の一覧。どれもめったに変わらない
/// - 潮汐推算の値 (1 日分) は、人が地点を押したときだけ取る (<see cref="TideFetcher"/>)
/// - API のキー (<c>MSIL_API_KEY</c>) が無ければ作らない。キーはヘッダー <c>Ocp-Apim-Subscription-Key</c> で送り、
///   URL・ログ・状態の欄・ブラウザには出さない
/// - 取ったものは表 <c>layer_cache</c> に置く。起動し直しても、前に取ってから 1 日たつまでは取得しない
///   (利用規約の「短い間に大量に取得しない」)。層は 1 つずつ順に取る
/// - 1 回の答えは 1,000 件まで。超えると <c>exceededTransferLimit</c> が付くので、<c>resultOffset</c> で続きを取る
/// - 失敗したら 15 分から倍々に空ける (上限 6 時間)。前に取ったものがあれば、それを出し続ける
///
/// 通知には使わない (DB の events にも Broker にも入れない)
/// </summary>
public static partial class Msil
{
    public const string Api = "https://api.msil.go.jp";

    /// <summary>続きを取得する回数の上限 (1 回 1,000 件。いまは 1 回で済む)</summary>
    const int MaxPages = 20;
    public const double IntervalMs = 24 * 60 * 60_000;
    const double RetryMs = 15 * 60_000;
    const double MaxRetryMs = 6 * 60 * 60_000;
    /// <summary>1 回目の答えに 19 秒かかったことがある (2026-11-20)</summary>
    const int TimeoutMs = 90_000;

    static string? Str(JsonElement? p, string name) => ForeignJs.StrTrim(ForeignJs.Get(p, name));

    /// <summary>海上保安庁のページの URL だけを採る (画面にリンクとして出すため)</summary>
    static string? KaihoUrl(JsonElement? p, string name)
    {
        if (Str(p, name) is not { } s) return null;
        // 海域火山 DB は <c>&lt;a href="…" target="_blank"&gt;…&lt;/A&gt;</c> の形で来る
        var m = HrefPattern().Match(s);
        var href = m.Success ? m.Groups[1].Value : s;
        return KaihoPattern().IsMatch(href) ? href : null;
    }

    // JS の /i を [xX] で書く (.NET の IgnoreCase は K と KELVIN SIGN を同じに見る)
    [GeneratedRegex(@"[hH][rR][eE][fF]" + ForeignJs.Space + "*=" + ForeignJs.Space + @"*""([^""]+)""")]
    private static partial Regex HrefPattern();

    [GeneratedRegex(@"^[hH][tT][tT][pP][sS]://[a-zA-Z0-9.-]*\.[mM][lL][iI][tT]\.[gG][oO]\.[jJ][pP]/[^\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff""<>]*\z")]
    private static partial Regex KaihoPattern();

    /// <summary>「732m」「-81m」「‐95m」(全角や別のハイフン) を m の数に。読めなければ null</summary>
    public static double? HeightOf(string? v)
    {
        if (v is null || ForeignJs.Trim(v) == "") return null;
        var s = DashPattern().Replace(ForeignJs.Trim(v), "-");
        s = SpacePattern().Replace(s, "");
        var m = HeightPattern().Match(s);
        return m.Success ? ForeignJs.ToNumber(m.Groups[1].Value) : null;
    }

    [GeneratedRegex("[‐‑‒–—−－]")]
    private static partial Regex DashPattern();

    [GeneratedRegex(ForeignJs.Space)]
    private static partial Regex SpacePattern();

    [GeneratedRegex(@"^(-?[0-9]+(?:\.[0-9]+)?)[mM]\z")]
    private static partial Regex HeightPattern();

    /// <summary>潮汐推算の地点のコード (「0114」)。<c>/api/tide</c> で受けるコードもこの形だけ</summary>
    public static bool IsTideCode(string code) => TideCodePattern().IsMatch(code);

    [GeneratedRegex(@"^[0-9A-Za-z]{1,10}\z")]
    private static partial Regex TideCodePattern();

    public static readonly MsilLayer Gnssa = new("gnssa", "seabed-crust-deformation-info", 1, p =>
    {
        if (Str(p, "観測地点名") is not { } name) return null;
        return new MarinePoint
        {
            Name = name,
            DepthM = ForeignJs.Num(ForeignJs.Get(p, "設置水深_m")),
            Org = Str(p, "設置機関"),
            Since = Str(p, "設置年月"),
            Url = KaihoUrl(p, "URL"),
        };
    });

    public static readonly MsilLayer Volcano = new("volcano", "marine-volcano-DB", 1, p =>
    {
        if (Str(p, "火山名") is not { } name) return null;
        var point = Str(p, "点名");
        return new MarinePoint
        {
            Name = name,
            Point = point is not null && point != name ? point : null,
            HeightM = HeightOf(ForeignJs.Str(ForeignJs.Get(p, "標高_水深"))),
            Basis = Str(p, "出典"),
            Url = KaihoUrl(p, "URL"),
        };
    });

    // 属性は 名称・読み・郵便番号・所在地・電話番号・リンク (a 要素)・更新日 (海しるの開発者ポータルの例)
    public static readonly MsilLayer Office = new("office", "coast-guard-office", 1, p =>
    {
        if (Str(p, "名称") is not { } name) return null;
        var zip = Str(p, "郵便番号");
        var addr = Str(p, "所在地");
        return new MarinePoint
        {
            Name = name,
            Address = addr is null ? null : zip is null ? addr : $"〒{zip} {addr}",
            Phone = Str(p, "電話番号"),
            Url = KaihoUrl(p, "リンク"),
        };
    });

    // 属性は stationCode・nameJa・nameEn (海しるの開発者ポータルの仕様)
    public static readonly MsilLayer Tide = new("tide", "tide-prediction", 0, p =>
    {
        var name = Str(p, "nameJa");
        var code = Str(p, "stationCode");
        if (name is null || code is null || !IsTideCode(code)) return null;
        return new MarinePoint { Name = name, Code = code };
    }, $"{Api}/tide-prediction/v3/station");

    public static readonly IReadOnlyList<MsilLayer> Layers = [Gnssa, Volcano, Office, Tide];

    public static string Url(MsilLayer l, int offset = 0) =>
        $"{Api}/{l.Path}/v2/MapServer/{l.Layer}/query?f=geojson&where=1%3D1&outFields=*" + (offset > 0 ? $"&resultOffset={offset}" : "");

    public static string CacheId(string kind) => $"msil-{kind}";

    /// <summary>1 回の答え (GeoJSON) を点に。形が違えば例外。<c>More</c> は続きがあるか (<c>exceededTransferLimit</c>)</summary>
    public static (List<MarineFeature> Features, int Count, bool More) Parse(MsilLayer l, string text)
    {
        var doc = ForeignJs.ParseJson(text);
        if (ForeignJs.Get(doc, "features") is not { ValueKind: JsonValueKind.Array } list)
            throw new FormatException($"{l.Path} の答えに features がありません");
        var features = new List<MarineFeature>();
        foreach (var f in list.EnumerateArray())
        {
            var g = ForeignJs.Get(f, "geometry");
            var c = ForeignJs.Get(g, "coordinates");
            if (ForeignJs.Str(ForeignJs.Get(g, "type")) != "Point" || c is not { ValueKind: JsonValueKind.Array } arr) continue;
            double? At(int i) => i < arr.GetArrayLength() ? ForeignJs.Num(arr[i]) : null;
            if (At(0) is not { } x || At(1) is not { } y) continue;
            var props = ForeignJs.Get(f, "properties");
            if (l.Parse(props) is not { } p) continue;
            // 0.00001 度 (約 1 m) に丸める
            features.Add(new MarineFeature(new MarineGeometry([ForeignJs.Round(x * 1e5) / 1e5, ForeignJs.Round(y * 1e5) / 1e5]), p with { Kind = l.Kind }));
        }
        var more = ForeignJs.Get(doc, "exceededTransferLimit") is { ValueKind: JsonValueKind.True }
            || ForeignJs.Get(ForeignJs.Get(doc, "properties"), "exceededTransferLimit") is { ValueKind: JsonValueKind.True };
        return (features, list.GetArrayLength(), more);
    }

    /// <summary>置いてある点を、画面に渡す形にまとめる (<c>/api/marine</c>)</summary>
    public static MarineResponse Response(Database db, bool enabled)
    {
        var cache = new LayerCache(db);
        var fetchedAt = new Dictionary<string, string>();
        var features = new List<JsonElement>();
        if (enabled)
            foreach (var l in Layers)
            {
                if (cache.Get(CacheId(l.Kind)) is not { } c) continue;
                fetchedAt[l.Kind] = c.FetchedAt;
                if (ForeignJs.Get(c.Data, "features") is { ValueKind: JsonValueKind.Array } fs) features.AddRange(fs.EnumerateArray());
            }
        return new MarineResponse(enabled, fetchedAt, new StoredCollection(features));
    }

    /// <summary>環境変数の API のキー。無ければ null</summary>
    public static string? Key(Func<string, string?>? env = null) =>
        (env ?? Environment.GetEnvironmentVariable)("MSIL_API_KEY") is { } k && ForeignJs.Trim(k) is { Length: > 0 } t ? t : null;

    /// <summary>キーがあれば海しるの情報源を作る。無ければ null (受信の一覧には off で並べる)</summary>
    public static ISource? Source(Database db, string? key, MsilOptions? o = null) =>
        key is not null && ForeignJs.Trim(key) is { Length: > 0 } k ? new MsilSource(db, k, o ?? new MsilOptions()) : null;

    /// <summary>キーを付けて GET する。キーを付けたまま、ほかの所へ送られないよう、HTTP は転送を追わないものを使う</summary>
    internal static HttpRequestMessage Request(string url, string key, string accept)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
        req.Headers.TryAddWithoutValidation("accept", accept);
        req.Headers.TryAddWithoutValidation("ocp-apim-subscription-key", key);
        return req;
    }

    internal static readonly HttpClient NoRedirect = new(new SocketsHttpHandler { AllowAutoRedirect = false });

    // 潮汐推算

    /// <summary>潮汐推算の値を取得する回数の上限 (10 分の間に)。家族の数台が地点を押す量には足りる</summary>
    public const int TideMaxFetches = 30;

    public static string TideUrl(string code, string date) =>
        $"{Api}/tide-prediction/v3/data?stationCode={FormEncode(code)}&date={FormEncode(date.Replace("-", "", StringComparison.Ordinal))}";

    /// <summary>URLSearchParams と同じ書き方 (英数字と *-._ はそのまま、空白は +、ほかは UTF-8 の %XX)</summary>
    static string FormEncode(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            if (b is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (byte)'*' or (byte)'-' or (byte)'.' or (byte)'_')
                sb.Append((char)b);
            else if (b == (byte)' ') sb.Append('+');
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>
    /// 推算潮位の答え (<c>{ time, interval, stationCode, tide }</c>) を読む。形が違えば例外。
    /// <c>interval</c> は秒 (仕様の説明は「1分毎」で既定は 60)。値の並びが半日に満たないときは、分とみなす
    /// (仕様の例は 1 時間ごと 24 個に見えるため)。<c>time</c> が無ければその日の 0 時 (日本時間) から。時差の無い <c>time</c> は日本時間
    /// </summary>
    public static TideDay ParseTide(string code, string date, string text)
    {
        var doc = ForeignJs.ParseJson(text);
        var tide = ForeignJs.Get(doc, "tide");
        if (tide is not { ValueKind: JsonValueKind.Array } arr || arr.GetArrayLength() is < 2 or > 5000
            || arr.EnumerateArray().Any(v => ForeignJs.Num(v) is null))
            throw new FormatException("推算潮位の答えに tide がありません");
        var values = arr.EnumerateArray().Select(v => v.GetDouble()).ToList();
        var interval = ForeignJs.Num(ForeignJs.Get(doc, "interval")) is { } n && n > 0 ? n : 60;
        var stepSec = values.Count * interval < 12 * 60 * 60 ? interval * 60 : interval;
        // 時差の付かない時刻 (「2026-11-28T00:00:00」) は日本時間と読む (サーバーの時計の地域に頼らない)
        var raw = ForeignJs.Str(ForeignJs.Get(doc, "time")) is { } t ? ForeignJs.Trim(t) : "";
        var time = LocalTimePattern().IsMatch(raw) ? $"{raw}+09:00" : raw;
        var at = Time.Parse(time);
        if (!double.IsFinite(at)) at = Time.Parse($"{date}T00:00:00+09:00");
        if (!double.IsFinite(at)) throw new FormatException("Invalid Date");
        return new TideDay(code, date, ForeignJs.Iso(at), stepSec, values);
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2}(\.[0-9]+)?)?\z")]
    private static partial Regex LocalTimePattern();

    /// <summary>海しるの情報源 (msilSource の中身)</summary>
    sealed class MsilSource : ISource
    {
        readonly LayerCache cache;
        readonly string key;
        readonly StatusTracker status;
        readonly HttpClient http;
        readonly Func<double, CancellationToken, Task> wait;
        readonly Func<long> now;
        readonly Action<string> log;

        public MsilSource(Database db, string key, MsilOptions o)
        {
            cache = new LayerCache(db);
            this.key = key;
            status = new StatusTracker("msil", o.OnStatus, new SourceTransport { Kind = "poll", EveryMs = IntervalMs });
            http = o.Http ?? NoRedirect;
            wait = o.Sleep ?? Fetching.Sleep;
            now = o.Now ?? (() => Time.NowMs());
            log = o.Log ?? Console.WriteLine;
        }

        public string Id => "msil";
        public SourceStatus Status() => status.Get();

        async Task<List<MarineFeature>> FetchLayer(MsilLayer l, CancellationToken stop)
        {
            var all = new List<MarineFeature>();
            var offset = 0;
            for (var page = 0; page < MaxPages; page++)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeoutMs);
                var url = l.Url ?? Url(l, offset);
                using var req = Request(url, key, "application/geo+json, application/json");
                using var res = await http.SendAsync(req, timeout.Token);
                // 答えの本文にキーは入らないが、念のため状態の欄には番号だけを出す
                if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"{l.Path} が {(int)res.StatusCode} を返しました");
                var r = Parse(l, await Fetching.ReadTextCapped(res, url, timeout.Token));
                all.AddRange(r.Features);
                if (l.Url is not null || !r.More || r.Count == 0) return all;
                offset += r.Count;
            }
            throw new InvalidOperationException($"{l.Path} の続きが {MaxPages} 回で終わりませんでした");
        }

        double FetchedAt(string kind) => Time.Parse(cache.Get(CacheId(kind))?.FetchedAt ?? "");

        /// <summary>取り直す時刻 (ミリ秒)。置いていない層があればいま</summary>
        double Due() => Layers.Min(l => FetchedAt(l.Kind) is var t && double.IsFinite(t) ? t + IntervalMs : 0);

        bool HasAll() => Layers.All(l => cache.Get(CacheId(l.Kind)) is not null);

        public async Task RunAsync(CancellationToken stop)
        {
            var failures = 0;
            while (!stop.IsCancellationRequested)
            {
                double delay;
                try
                {
                    foreach (var l in Layers)
                    {
                        var t = FetchedAt(l.Kind);
                        if (double.IsFinite(t) && now() - t < IntervalMs) continue;
                        var features = await FetchLayer(l, stop);
                        // 空の答えは、相手の不具合とみなして前のものを残す (どの層も、点が急に無くなることは無い)
                        if (features.Count == 0) throw new InvalidOperationException($"{l.Path} の点が 0 でした");
                        cache.Put(CacheId(l.Kind), JsonSerializer.Serialize(new MarineCollection(features), MsilJson.Plain.MarineCollection), Time.Iso(now()));
                        status.Seen(true);
                        log($"[msil] {l.Path} を取りました ({features.Count} 点)");
                    }
                    failures = 0;
                    status.Seen(false);
                    status.Recovered();
                    status.Set("connected");
                    delay = Math.Max(60_000, Due() - now());
                }
                catch (Exception e)
                {
                    if (stop.IsCancellationRequested) break;
                    failures++;
                    var why = Fetching.Describe(e);
                    log($"[msil] 取れませんでした: {why}");
                    // 前に取ったものがあれば、それを出し続けているので「受信中」のまま、直近のエラーだけを出す
                    status.Set(HasAll() ? "connected" : "retrying", why);
                    delay = Math.Min(MaxRetryMs, RetryMs * Math.Pow(2, failures - 1));
                }
                await wait(delay, stop);
            }
            status.Set("stopped");
        }
    }
}

/// <summary>
/// 潮汐推算の 1 日分の値を、人が地点を押したときだけ取る (<c>/api/tide</c>)。推算の値は日ごとに決まって変わらないので、
/// 地点と日ごとにメモリに覚え、同じ地点を押し直しても取得しない。取得する回数は 10 分に 30 回まで
/// (海しる API 利用規約の「短い間に大量に取得しない」)。地点は、1 日 1 回取った地点の一覧にあるコードだけ
/// </summary>
public sealed class TideFetcher(Database db, string key, HttpClient? http = null, Func<long>? now = null)
{
    const long WindowMs = 10 * 60_000;
    /// <summary>覚えておく地点と日の数 (1 つ 1 日分で 6KB ほど)</summary>
    const int CacheSize = 64;
    const int TimeoutMs = 30_000;

    readonly HttpClient http = http ?? Msil.NoRedirect;
    readonly Func<long> now = now ?? (() => Time.NowMs());
    readonly Lock gate = new();
    readonly OrderedDictionary<string, TideDay> cache = [];
    readonly Dictionary<string, Task<TideDay>> inflight = [];
    List<long> fetches = [];

    /// <summary>地点の名前 (一覧にあれば)。無ければ null</summary>
    public string? Station(string code)
    {
        if (!Msil.IsTideCode(code)) return null;
        if (new LayerCache(db).Get(Msil.CacheId("tide")) is not { } c) return null;
        foreach (var f in JsJson.Arr(JsJson.Get(c.Data, "features")))
        {
            var p = JsJson.Get(f, "properties");
            if (JsJson.Text(JsJson.Get(p, "code")) == code) return JsJson.Text(JsJson.Get(p, "name"));
        }
        return null;
    }

    /// <summary>今日 (日本時間) の推算の値。地点が無い・回数の上限なら <see cref="TideRefused"/> を投げる</summary>
    public Task<TideDay> Today(string code)
    {
        if (Station(code) is null) throw new TideRefused("この地点の潮汐推算はありません", 404);
        var t = now();
        var date = DateTimeOffset.FromUnixTimeMilliseconds(t).ToOffset(Time.Jst).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var id = $"{code}-{date}";
        lock (gate)
        {
            if (cache.TryGetValue(id, out var hit)) return Task.FromResult(hit);
            if (inflight.TryGetValue(id, out var running)) return running;
            fetches = [.. fetches.Where(x => t - x < WindowMs)];
            if (fetches.Count >= Msil.TideMaxFetches)
                throw new TideRefused("潮汐推算を短い間に読みすぎています。しばらくしてから開き直してください", 429);
            fetches.Add(t);
            var p = Fetch(code, date, id);
            if (!p.IsCompleted) inflight[id] = p;
            return p;
        }
    }

    async Task<TideDay> Fetch(string code, string date, string id)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeoutMs);
            var url = Msil.TideUrl(code, date);
            using var req = Msil.Request(url, key, "application/json");
            using var res = await http.SendAsync(req, timeout.Token);
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"潮汐推算が {(int)res.StatusCode} を返しました");
            var day = Msil.ParseTide(code, date, await Fetching.ReadTextCapped(res, url, timeout.Token));
            lock (gate)
            {
                cache[id] = day;
                // 古い日と、多すぎる分を捨てる (足した順)
                foreach (var k in cache.Keys.ToList())
                    if (!k.EndsWith(date, StringComparison.Ordinal) || cache.Count > CacheSize) cache.Remove(k);
            }
            return day;
        }
        finally
        {
            lock (gate) inflight.Remove(id);
        }
    }
}
