using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>
/// 災害時の通行止め。国土交通省が災害ごとに出す GeoJSON (「通れるマップ」の道路規制情報と
/// ETC2.0 の平均速度) を、30 分ごとに取る (docs/design.md の 2.12)。
/// <list type="bullet">
/// <item>URL は、道路局のページから 3 時間ごとに自動で見つける (<see cref="RoadDiscover"/>。<c>SONAE_ROAD_DISCOVER=off</c> で切る) のと、
/// 環境変数 <c>SONAE_ROAD_GEOJSON</c> に書いたもの (カンマか空白で区切る。見つからないときの予備) を合わせる</item>
/// <item>取得するのは https の <c>*.go.jp</c> だけ (サーバーが取得する先を、国の機関に絞る)</item>
/// <item>取ったものは表 layer_cache に置き、取れない間は前のものを出す</item>
/// <item>道路規制情報は、全面通行止めで、まだ解除されていないものだけを採る。解除は規制内容の「解除」と、通れるマップの色
/// (灰色は「規制解除後」) で見分ける。ETC2.0 の平均速度は色 (橙は時速 20 km 以下、青は 21 km 以上) を区分にする</item>
/// </list>
/// 通知には使わない (DB の events にも Broker にも入れない)
/// </summary>
public static partial class Roads
{
    public const double IntervalMs = 30 * 60_000;
    const int MaxUrls = 10;
    /// <summary>1 つのファイルの大きさの上限 (ETC2.0 の速度は 1 つ 3〜12MB だった)</summary>
    public const int MaxBytes = 30 * 1024 * 1024;
    const int TimeoutMs = 60_000;
    const int MaxRedirects = 3;

    /// <summary>登録できる URL か (https の <c>*.go.jp</c>)。だめなら理由</summary>
    public static string? UrlProblem(string raw)
    {
        if (!SchemePattern().IsMatch(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var u)) return "URL として読めません";
        if (u.Scheme != "https") return "https ではありません";
        if (u.UserInfo.Length > 0) return "ユーザー名やパスワードは書けません";
        if (!GoJpPattern().IsMatch(u.Host)) return "国の機関 (go.jp) の URL ではありません";
        return null;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex SchemePattern();

    [GeneratedRegex(@"(^|\.)go\.jp\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GoJpPattern();

    public sealed record Rejected(string Url, string Why);

    /// <summary>環境変数 (SONAE_ROAD_GEOJSON) から URL の並びを読む。だめなものは理由を添えて外す</summary>
    public static (List<string> Urls, List<Rejected> Rejected) Urls(string? env)
    {
        var urls = new List<string>();
        var rejected = new List<Rejected>();
        foreach (var raw in SplitPattern().Split(env ?? ""))
        {
            if (raw.Length == 0) continue;
            var why = UrlProblem(raw) ?? (urls.Count >= MaxUrls ? $"{MaxUrls} より多くは登録できません" : null);
            if (why is not null) rejected.Add(new Rejected(raw, why));
            else if (!urls.Contains(raw)) urls.Add(raw);
        }
        return (urls, rejected);
    }

    [GeneratedRegex("(?:" + ForeignJs.Space + "|,)+")]
    private static partial Regex SplitPattern();

    // ---- GeoJSON を読む

    static string? Str(JsonElement? v) => v switch
    {
        { ValueKind: JsonValueKind.String } s when ForeignJs.Trim(JsJson.StringOf(s)) is { Length: > 0 } t => t,
        { ValueKind: JsonValueKind.Number } n when n.TryGetDouble(out var d) && double.IsFinite(d) => JsNumber.Text(d),
        _ => null,
    };

    static double? Num(JsonElement? v) => Str(v) is { } s && ForeignJs.ToNumber(s) is var n && double.IsFinite(n) ? n : null;

    /// <summary><c>#rrggbb</c> を (r, g, b) に</summary>
    static (int R, int G, int B)? Rgb(JsonElement? v)
    {
        var m = RgbPattern().Match(Str(v) ?? "");
        if (!m.Success) return null;
        static int Hex(string s) => Convert.ToInt32(s, 16);
        return (Hex(m.Groups[1].Value), Hex(m.Groups[2].Value), Hex(m.Groups[3].Value));
    }

    [GeneratedRegex("^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RgbPattern();

    /// <summary>通れるマップの凡例の「規制解除後」の灰色 (色みが無く明るい)</summary>
    static bool ReleasedGray((int R, int G, int B)? c) =>
        c is { } t && Math.Max(t.R, Math.Max(t.G, t.B)) - Math.Min(t.R, Math.Min(t.G, t.B)) < 16 && Math.Min(t.R, Math.Min(t.G, t.B)) >= 0x90;

    /// <summary>ETC2.0 の速度の色。橙 (#ff9900) は時速 20 km 以下 (slow)、青 (#0000ff) は 21 km 以上 (fast)。ほかは分からない</summary>
    static string? SpeedClass((int R, int G, int B)? c)
    {
        if (c is not { } t) return null;
        var (r, g, b) = t;
        if (b > 0xa0 && r < 0x60) return "fast";
        if (r > 0xc0 && g > 0x60 && g < 0xd0 && b < 0x60) return "slow";
        return null;
    }

    static double[]? Round(JsonElement p) =>
        p.ValueKind == JsonValueKind.Array && p.GetArrayLength() >= 2 && ForeignJs.Num(p[0]) is { } x && ForeignJs.Num(p[1]) is { } y
            ? [ForeignJs.Round(x * 1e5) / 1e5, ForeignJs.Round(y * 1e5) / 1e5]
            : null;

    static List<double[]>? Line(JsonElement c)
    {
        if (c.ValueKind != JsonValueKind.Array) return null;
        var pts = c.EnumerateArray().Select(Round).OfType<double[]>().ToList();
        return pts.Count >= 2 ? pts : null;
    }

    static RoadGeometry? GeometryOf(JsonElement? g)
    {
        if (g is not { ValueKind: JsonValueKind.Object } o) return null;
        var type = ForeignJs.Str(ForeignJs.Get(o, "type"));
        var coords = ForeignJs.Get(o, "coordinates");
        if (type == "LineString") return coords is { } c && Line(c) is { } l ? new RoadGeometry(l, null) : null;
        if (type == "MultiLineString" && coords is { ValueKind: JsonValueKind.Array } cs)
        {
            var ls = cs.EnumerateArray().Select(Line).OfType<List<double[]>>().ToList();
            return ls.Count > 0 ? new RoadGeometry(null, ls) : null;
        }
        return null;
    }

    /// <summary>区間。「八代JCT〜八代南IC」、無ければ住所、それも無ければ市町村</summary>
    static string? SectionOf(JsonElement? p)
    {
        static string? Pair(string? a, string? b) => a is not null && b is not null ? (a == b ? a : $"{a}〜{b}") : a ?? b;
        var place = string.Concat(Str(ForeignJs.Get(p, "県名")), Str(ForeignJs.Get(p, "市町村名")));
        return Pair(Str(ForeignJs.Get(p, "始点")), Str(ForeignJs.Get(p, "終点")))
            ?? Pair(Str(ForeignJs.Get(p, "始点住所")), Str(ForeignJs.Get(p, "終点住所")))
            ?? (place.Length > 0 ? place : null);
    }

    static readonly string[] ClosureKeys = ["規制内容", "規制開始_内容", "規制種別", "路線名", "道路種別"];

    /// <summary>1 つの feature を線に。採らないもの (解除・全面通行止め でない規制・色の分からない速度) は null</summary>
    static RoadFeature? RoadLineOf(JsonElement f, string updated)
    {
        if (f.ValueKind != JsonValueKind.Object) return null;
        if (GeometryOf(ForeignJs.Get(f, "geometry")) is not { } geometry) return null;
        JsonElement? p = ForeignJs.Get(f, "properties") is { ValueKind: not JsonValueKind.Null } x ? x : null;
        // properties が文字・数・真偽なら、形が違うとして例外
        if (p is { ValueKind: JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False })
            throw new FormatException("properties がオブジェクトではありません");
        var color = Rgb(ForeignJs.Get(p, "_color"));
        RoadLine props;
        if (p is { ValueKind: JsonValueKind.Object } po && ClosureKeys.Any(k => po.TryGetProperty(k, out _)))
        {
            var rule = Str(ForeignJs.Get(p, "規制内容")) ?? Str(ForeignJs.Get(p, "規制開始_内容"));
            var released = (rule ?? "").Contains("解除", StringComparison.Ordinal)
                || Str(ForeignJs.Get(p, "規制解除_日時")) is not null
                || ReleasedGray(color);
            if (rule is null || !rule.Contains("全面通行止", StringComparison.Ordinal) || released) return null;
            props = new RoadLine
            {
                Kind = "closed",
                Route = Str(ForeignJs.Get(p, "路線名")) ?? Str(ForeignJs.Get(p, "道路種別")),
                Section = SectionOf(p),
                Rule = rule.EndsWith("全面通行止", StringComparison.Ordinal) ? rule + "め" : rule,
                Reason = Str(ForeignJs.Get(p, "規制理由")),
                Since = Str(ForeignJs.Get(p, "規制開始_日時")),
                LengthKm = Num(ForeignJs.Get(p, "規制延長_Km")) ?? Num(ForeignJs.Get(p, "延長_Km")),
                Updated = updated,
            };
        }
        else
        {
            if (SpeedClass(color) is not { } s) return null;
            props = new RoadLine { Kind = "speed", Slow = s == "slow", Updated = updated };
        }
        return new RoadFeature { Properties = props, Geometry = geometry };
    }

    /// <summary>答えの本文を線の並びに。形が違えば例外</summary>
    public static List<RoadFeature> Parse(string text, string updated)
    {
        var doc = ForeignJs.ParseJson(text.StartsWith('\ufeff') ? text[1..] : text);
        if (ForeignJs.Get(doc, "features") is not { ValueKind: JsonValueKind.Array } features)
            throw new FormatException("GeoJSON の features がありません");
        return [.. features.EnumerateArray().Select(f => RoadLineOf(f, updated)).OfType<RoadFeature>()];
    }

    // ---- 取得

    /// <summary>取れた本文と、次の条件付きの取得に使う見出し</summary>
    public sealed record Page(string Text, string? Etag, string? Modified);

    /// <summary>
    /// https の go.jp の URL を、If-None-Match・If-Modified-Since を付けて取り、本文を上限まで読む。304 なら null。
    /// リダイレクトは自分で 3 回まで辿り、行き先も https の go.jp か確かめる (go.jp に絞った意味を、リダイレクトで崩さない。
    /// HttpClient は自動で辿らない設定 (App.cs の feed) にする)。200 でなければ例外。content-length が上限を超えていれば読まずに例外
    /// </summary>
    public static async Task<Page?> FetchGoJp(HttpClient http, string url, CancellationToken stop, string accept, string? etag = null, string? modified = null, int maxBytes = MaxBytes)
    {
        if (UrlProblem(url) is { } first) throw new GoJpException($"{url} は使いません ({first})");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeoutMs);
        var at = url;
        HttpResponseMessage res;
        for (var hop = 0; ; hop++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, at);
            req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
            req.Headers.TryAddWithoutValidation("accept", accept);
            if (etag is not null) req.Headers.TryAddWithoutValidation("if-none-match", etag);
            if (modified is not null) req.Headers.TryAddWithoutValidation("if-modified-since", modified);
            res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var status = (int)res.StatusCode;
            if (status is < 300 or >= 400 or 304) break;
            var next = PollSource.Header(res, "location");
            res.Dispose();
            if (next is null || hop >= MaxRedirects) throw new GoJpException($"{url} のリダイレクトを辿れません ({status})");
            at = new Uri(new Uri(at), next).AbsoluteUri;
            if (UrlProblem(at) is { } why) throw new GoJpException($"{url} のリダイレクト先 {at} は使いません ({why})");
        }
        using (res)
        {
            if ((int)res.StatusCode == 304) return null;
            if (!res.IsSuccessStatusCode) throw new GoJpException($"{url} が {(int)res.StatusCode} を返しました");
            var size = res.Content.Headers.ContentLength ?? 0;
            if (size > maxBytes) throw new GoJpException($"{url} が大きすぎます ({size} バイト)");
            // content-length の無い応答もあるので、読みながら上限で打ち切る
            var text = await Fetching.ReadTextCapped(res, url, timeout.Token, maxBytes);
            return new Page(text, PollSource.Header(res, "etag"), PollSource.Header(res, "last-modified"));
        }
    }

    static string CacheId(string url) => $"road:{url}";

    internal static CachedRoads? Cached(LayerCache cache, string url) => cache.Get(CacheId(url), RoadsJson.Relaxed.CachedRoads)?.Data;

    /// <summary>登録してある URL の、置いてある線をまとめる (<c>/api/roads</c>)。速度の細い線を先に、通行止めを後に</summary>
    public static RoadResponse Response(Database db, IReadOnlyCollection<string> urls)
    {
        var cache = new LayerCache(db);
        var all = urls.SelectMany(u => Cached(cache, u)?.Data.Features ?? []).ToList();
        List<RoadFeature> features = [.. all.Where(f => f.Properties.Kind == "speed"), .. all.Where(f => f.Properties.Kind == "closed")];
        return new RoadResponse(urls.Count > 0, new RoadCollection { Features = features });
    }

    /// <summary>地図に出す URL。環境変数で登録したものと、自動で見つけたもの (<c>/api/roads</c> と取得するループで同じものを使う)</summary>
    public static List<string> ActiveUrls(Database db, IEnumerable<string> manual, bool discover) =>
        [.. manual.Concat(discover ? RoadDiscover.DiscoveredUrls(RoadDiscover.Discovered(db)) : []).Distinct()];

    /// <summary>もう出さない URL (終わった災害など) の、置いてある線を捨てる</summary>
    internal static void Forget(Database db, IReadOnlyCollection<string> urls)
    {
        var keep = urls.Select(CacheId).ToHashSet();
        db.Use(c =>
        {
            foreach (var id in Sql.Texts(c, "SELECT id FROM layer_cache WHERE id LIKE 'road:https:%'"))
                if (!keep.Contains(id)) Sql.Run(c, "DELETE FROM layer_cache WHERE id = ?", id);
        });
    }

    /// <summary>本文の書き方の決まり (<see cref="CachedRoads"/> を書く)</summary>
    internal static void Put(LayerCache cache, string url, CachedRoads data, string fetchedAt) =>
        cache.Put(CacheId(url), data, RoadsJson.Relaxed.CachedRoads, fetchedAt);
}

/// <summary>go.jp の取得の失敗 (理由の文を状態の欄に出す)</summary>
public sealed class GoJpException(string message) : Exception(message);

public sealed record RoadOptions
{
    public required HttpClient Http { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public Action<string>? Log { get; init; }
    public Action<SourceStatus>? OnStatus { get; init; }
    public TimeProvider? Time { get; init; }
    /// <summary>道路局のページから災害を自動で見つけるか (既定はしない。受信の組み立てが環境変数から渡す)</summary>
    public bool Discover { get; init; }
}

/// <summary>通行止めの GeoJSON を 30 分ごとに取る情報源</summary>
public sealed class RoadSource : ISource
{
    const double RetryMs = 5 * 60_000;

    readonly Database db;
    readonly IReadOnlyList<string> manual;
    readonly RoadOptions o;
    readonly LayerCache cache;
    readonly StatusTracker status;
    readonly Action<string> log;
    readonly Func<double, CancellationToken, Task> wait;
    /// <summary>自動の発見の問題 (「受信の状態」に出す)</summary>
    string? problem;

    RoadSource(Database db, IReadOnlyList<string> manual, RoadOptions o)
    {
        this.db = db;
        this.manual = manual;
        this.o = o;
        cache = new LayerCache(db);
        status = new StatusTracker("roads", o.OnStatus, new SourceTransport { Kind = "poll", EveryMs = Roads.IntervalMs }, o.Time);
        log = o.Log ?? Console.WriteLine;
        wait = o.Sleep ?? Fetching.Sleep;
        ShowDetail();
    }

    /// <summary>登録した URL があるか、自動の発見を使うなら作る。どちらも無ければ null (「受信の状態」には off で並べる)</summary>
    public static RoadSource? Create(Database db, IReadOnlyList<string> manual, RoadOptions o) =>
        manual.Count == 0 && !o.Discover ? null : new RoadSource(db, manual, o);

    public string Id => "roads";
    public SourceStatus Status() => status.Get();

    double Now() => Time.NowMs(o.Time);

    void ShowDetail()
    {
        var d = o.Discover ? RoadDiscover.Discovered(db) : null;
        status.Detail(new RoadDiscoverStatus
        {
            Discover = o.Discover,
            Disasters = [.. d?.Disasters.Select(x => x.Name) ?? []],
            Manual = manual.Count,
            CheckedAt = d?.CheckedAt,
            Problem = problem,
        });
    }

    async Task<bool> FetchOne(string url, CancellationToken stop)
    {
        var prev = Roads.Cached(cache, url);
        var page = await Roads.FetchGoJp(o.Http, url, stop, "application/geo+json, application/json", prev?.Etag, prev?.Modified);
        if (page is null) return false;
        var t = Time.Parse(page.Modified);
        var updated = ForeignJs.Iso(double.IsFinite(t) ? t : Now());
        var features = Roads.Parse(page.Text, updated);
        Roads.Put(cache, url, new CachedRoads { Etag = page.Etag, Modified = page.Modified, Data = new RoadCollection { Features = features } }, ForeignJs.Iso(Now()));
        log($"[roads] {url} を取りました (通行止め {features.Count(f => f.Properties.Kind == "closed")}・速度 {features.Count(f => f.Properties.Kind == "speed")})");
        return true;
    }

    public async Task RunAsync(CancellationToken stop)
    {
        var failures = 0;
        // 起動し直したときは、前に一覧を読んだ時刻から 3 時間たつまで読み直さない
        var last = Time.Parse(RoadDiscover.Discovered(db)?.CheckedAt);
        var nextDiscover = double.IsFinite(last) ? last + RoadDiscover.IntervalMs : 0;
        while (!stop.IsCancellationRequested)
        {
            var errors = new List<string>();
            var fresh = false;
            if (o.Discover && Now() >= nextDiscover)
            {
                try
                {
                    var r = await RoadDiscover.DiscoverOnce(db, o.Http, stop, Now);
                    problem = r.Problems.Count > 0 ? $"{string.Join("、", r.Problems.Select(p => p.Name))}の地図のページが読めません" : null;
                    errors.AddRange(r.Problems.Select(p => p.Error));
                    log($"[roads] 一覧を読みました (災害 {r.Data.Disasters.Count} 件{string.Concat(r.Data.Disasters.Select(d => $"・{d.Name}"))})");
                    // 地図のページが読めない災害があれば、一覧が読めないときと同じく 30 分後に読み直す
                    nextDiscover = Now() + (r.Problems.Count > 0 ? Roads.IntervalMs : RoadDiscover.IntervalMs);
                }
                catch (Exception) when (stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    problem = "一覧が読めません";
                    errors.Add($"一覧が読めません: {Fetching.Describe(e)}");
                    // 読めなければ 30 分後に読み直す
                    nextDiscover = Now() + Roads.IntervalMs;
                }
                ShowDetail();
            }
            var urls = Roads.ActiveUrls(db, manual, o.Discover);
            Roads.Forget(db, urls);
            // 1 つずつ順に取る (同じホストへ並行して取得しない)
            foreach (var url in urls)
            {
                if (stop.IsCancellationRequested) break;
                try
                {
                    if (await FetchOne(url, stop)) fresh = true;
                }
                catch (Exception) when (stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    errors.Add(Fetching.Describe(e));
                }
            }
            if (stop.IsCancellationRequested) break;
            status.Seen(fresh);
            var delay = Roads.IntervalMs;
            if (errors.Count == 0)
            {
                failures = 0;
                status.Recovered();
                status.Set("connected");
            }
            else
            {
                failures++;
                var why = string.Join(" / ", errors);
                log($"[roads] 取れませんでした: {why}");
                // 前に取ったものがあれば出し続けているので「受信中」のまま、直近のエラーだけを出す。
                // 取得する URL が無いとき (一覧が読めないだけ) も「受信中」のまま
                var cached = urls.Count == 0 || urls.Any(u => Roads.Cached(cache, u) is not null);
                status.Set(cached ? "connected" : "retrying", why);
                delay = Math.Min(Roads.IntervalMs, RetryMs * Math.Pow(2, failures - 1));
            }
            await wait(delay, stop);
        }
        status.Set("stopped");
    }
}
