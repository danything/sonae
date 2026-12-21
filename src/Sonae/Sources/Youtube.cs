using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>
/// YouTube のライブカメラの表 (src/lib/map/livecams.ts の LIVECAMS)。サーバーが使う項目 (id・名前・チャンネル・見分ける言葉・目安の ID) だけ。
/// 動画の ID は配信をやり直すたびに替わるので、チャンネルと、いまの配信をタイトルで見分ける言葉 (Match) を持ち、ID は目安 (Seed) にとどめる
/// </summary>
public sealed record Livecam(string Id, string Name, string Channel, string Match, string Seed);

public static partial class Livecams
{
    /// <summary>表 (2026-11-28 に作った。入れた訳と入れなかったものは docs/design.md の 1 章「YouTube のライブカメラ」)</summary>
    public static readonly IReadOnlyList<Livecam> All =
    [
        new("zenpukujigawa-haradera", "善福寺川 原寺分橋", "UC8oWZuLFc_cBA0LmgWfA2Rw", "原寺分橋", "78jvZ8JXYOM"),
        new("oshima-motomachi", "元町港 (伊豆大島)", "UCqdejTsUrCvZ55Y8u9v5h9w", "元町港", "wOvC84yodk4"),
        new("miyake-miike", "三池港 (三宅島)", "UCqdejTsUrCvZ55Y8u9v5h9w", "三池港", "FPDC_vKXuzk"),
        new("kimotsukigawa", "肝属川", "UCJ9F_aQ05kuUkQRCcrh1XgA", "肝属川", "HB7vPHTg2Vc"),
        new("kumagawa", "球磨川", "UC8ZZlK9HyQ7WmLZbamIvwcg", "球磨川", "iq6oWIf76Mg"),
        new("shirakawa", "白川", "UCCn1d6KhxWkANtNgRU995Uw", "白川", "ZgzUisFZKIY"),
        new("sendaigawa", "川内川", "UCcoGrsRbhwDXPXE_pW2ICzQ", "川内川", "FKmTLo2I9E8"),
    ];

    /// <summary>YouTube の動画の ID の形式 (11 文字)</summary>
    public static bool IsVideoId(string? v) => v is not null && VideoId().IsMatch(v);

    [GeneratedRegex("^[A-Za-z0-9_-]{11}\\z")]
    private static partial Regex VideoId();
}

/// <summary><c>videos.list</c> の 1 件 (使う所だけ)。文字でない値は null、真偽は true のときだけ true</summary>
public sealed record YtVideo(string? Id, string? ChannelId, string? Title, string? LiveBroadcastContent, string? PrivacyStatus, bool Embeddable, bool MadeForKids)
{
    public static YtVideo From(JsonElement v)
    {
        var snippet = ForeignJs.Get(v, "snippet");
        var status = ForeignJs.Get(v, "status");
        static string? S(JsonElement? e) => e is { ValueKind: JsonValueKind.String } s ? JsJson.StringOf(s) : null;
        return new YtVideo(
            S(ForeignJs.Get(v, "id")),
            S(ForeignJs.Get(snippet, "channelId")),
            S(ForeignJs.Get(snippet, "title")),
            S(ForeignJs.Get(snippet, "liveBroadcastContent")),
            S(ForeignJs.Get(status, "privacyStatus")),
            ForeignJs.Get(status, "embeddable") is { ValueKind: JsonValueKind.True },
            ForeignJs.Get(status, "madeForKids") is { ValueKind: JsonValueKind.True });
    }

    /// <summary>
    /// このカメラのいまの配信として出してよいか。ライブ配信中・公開・埋め込みが許されている・子ども向けでない・表のチャンネル・
    /// タイトルに表の言葉を含むもの。子ども向けの動画は埋め込むと追跡を止める決まりがあり (Developer Policies III.E.4.j)、出さない
    /// </summary>
    public bool Usable(Livecam c) =>
        Livecams.IsVideoId(Id)
        && ChannelId == c.Channel
        && LiveBroadcastContent == "live"
        && (Title ?? "").Contains(c.Match, StringComparison.Ordinal)
        && PrivacyStatus == "public"
        && Embeddable
        && !MadeForKids;
}

public sealed record YoutubeOptions
{
    public required HttpClient Http { get; init; }
    public Action<SourceStatus>? OnStatus { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public Action<string>? Log { get; init; }
    public TimeProvider? Time { get; init; }
    public IReadOnlyList<Livecam>? Cams { get; init; }
}

/// <summary>
/// YouTube のライブカメラの、いま配信中の動画を確かめる (src/lib/server/sources/youtube.ts・docs/design.md の 2.13)。
/// <list type="bullet">
/// <item>API のキー (<c>YOUTUBE_API_KEY</c>) が無ければ作らない。地図の中では再生せず、チャンネルのページへのリンクだけにする</item>
/// <item>5 分ごとに、いま覚えている ID (初めは表の Seed) を <c>videos.list</c> でまとめて確かめる (1 回 1 単位)。ライブでなくなった
/// カメラがあれば、そのチャンネルを <c>search.list</c> (1 回 100 単位) で探し直す。探し直すのはチャンネルごとに 3 時間に 1 回まで
/// (1 日の割り当て 1 万単位を守る)</item>
/// <item>取ったものはメモリに置くだけで、DB に残さない (API のデータを 30 日を超えて持たない決まり)</item>
/// <item>キーは URL の query で送る (Data API の決まった形)。ログ・状態の欄・ブラウザには出さない</item>
/// </list>
/// </summary>
public sealed class YoutubeSource : ISource
{
    const string Api = "https://www.googleapis.com/youtube/v3";
    /// <summary>いまの ID を確かめる間隔</summary>
    const double CheckMs = 5 * 60_000;
    /// <summary>同じチャンネルを探し直す間の下限。search.list は 1 回 100 単位で重い</summary>
    public const double SearchMinMs = 3 * 60 * 60_000;
    /// <summary>最後に確かめてからこれより古ければ、配信中とは言わない (終わった配信の録画を、いまの映像と取り違えないため)</summary>
    public const double StaleMs = 20 * 60_000;
    const double RetryMs = 60_000;
    const double MaxRetryMs = 30 * 60_000;
    const int TimeoutMs = 30_000;

    /// <summary>いまの配信 (キーの無いサーバーでも、答えの形は同じ。enabled: false で中は空)</summary>
    static volatile YoutubeSource? current;

    public static LivecamResponse CurrentResponse() => current?.Response() ?? new LivecamResponse(false, []);

    /// <summary>環境変数の API のキー。無ければ null</summary>
    public static string? Key() => Environment.GetEnvironmentVariable("YOUTUBE_API_KEY")?.Trim() is { Length: > 0 } k ? k : null;

    readonly string key;
    readonly YoutubeOptions o;
    readonly IReadOnlyList<Livecam> cams;
    readonly StatusTracker status;
    readonly Action<string> log;
    readonly Func<double, CancellationToken, Task> wait;
    readonly Lock gate = new();
    /// <summary>カメラの id → いま覚えている動画の ID と、それが配信中か</summary>
    readonly Dictionary<string, (string VideoId, bool Live)> known;
    string? checkedAt;
    /// <summary>チャンネル → 最後に探した時刻</summary>
    readonly Dictionary<string, double> searchedAt = [];

    YoutubeSource(string key, YoutubeOptions o)
    {
        this.key = key;
        this.o = o;
        cams = o.Cams ?? Livecams.All;
        status = new StatusTracker("youtube", o.OnStatus, new SourceTransport { Kind = "poll", EveryMs = CheckMs }, o.Time);
        log = o.Log ?? Console.WriteLine;
        wait = o.Sleep ?? Fetching.Sleep;
        known = cams.ToDictionary(c => c.Id, c => (c.Seed, false));
    }

    /// <summary>キーがあれば作る。無ければ null (受信の一覧には off で並べる)</summary>
    public static YoutubeSource? Create(string? key, YoutubeOptions o)
    {
        var k = key?.Trim();
        if (string.IsNullOrEmpty(k)) return null;
        var s = new YoutubeSource(k, o);
        current = s;
        return s;
    }

    public string Id => "youtube";
    public SourceStatus Status() => status.Get();

    double Now() => Time.NowMs(o.Time);

    /// <summary>URLSearchParams の書き方 (英数字と <c>*-._</c> はそのまま、空白は +、ほかは UTF-8 の %XX)</summary>
    internal static string Form(IEnumerable<(string Key, string Value)> q)
    {
        var sb = new StringBuilder();
        void Add(string s)
        {
            foreach (var b in Encoding.UTF8.GetBytes(s))
            {
                if (b is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9') or (byte)'*' or (byte)'-' or (byte)'.' or (byte)'_')
                    sb.Append((char)b);
                else if (b == ' ') sb.Append('+');
                else sb.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        foreach (var (k, v) in q)
        {
            if (sb.Length > 0) sb.Append('&');
            Add(k);
            sb.Append('=');
            Add(v);
        }
        return sb.ToString();
    }

    async Task<List<JsonElement>> Get(string path, (string, string)[] q, CancellationToken stop)
    {
        var url = $"{Api}/{path}?{Form([.. q, ("key", key)])}";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeoutMs);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
        req.Headers.TryAddWithoutValidation("accept", "application/json");
        using var res = await o.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        // URL にキーが入るので、エラーには API の名前 (path) と HTTP のステータスだけを出す。
        // HttpClient が投げたエラーの文も、ログと状態の欄に出す前に Redact でキーを伏せる
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"YouTube Data API の {path} が {(int)res.StatusCode} を返しました");
        var doc = ForeignJs.ParseJson(await Fetching.ReadTextCapped(res, $"YouTube Data API の {path}", timeout.Token));
        return ForeignJs.Get(doc, "items") is { ValueKind: JsonValueKind.Array } items ? [.. items.EnumerateArray()] : [];
    }

    async Task<List<YtVideo>> Videos(List<string> ids, CancellationToken stop)
    {
        var output = new List<YtVideo>();
        for (var i = 0; i < ids.Count; i += 50)
        {
            var items = await Get("videos", [
                ("part", "snippet,status"),
                ("id", string.Join(",", ids.Skip(i).Take(50))),
                ("fields", "items(id,snippet(channelId,title,liveBroadcastContent),status(privacyStatus,embeddable,madeForKids))"),
            ], stop);
            output.AddRange(items.Select(YtVideo.From));
        }
        return output;
    }

    /// <summary>
    /// 1 回の確認。videos.list が通れば、確かめた時刻を進める (配信中のカメラは出し続ける)。探し直し (search.list) の失敗は、
    /// チャンネルごとにログに残して次へ進み、失敗の訳を返す (割り当て切れで探し直しだけが失敗しても、ほかのカメラを止めない)
    /// </summary>
    async Task<List<string>> Check(CancellationToken stop)
    {
        List<string> ids;
        lock (gate) ids = [.. known.Values.Select(v => v.VideoId).Where(Livecams.IsVideoId).Distinct()];
        var byId = new Dictionary<string, YtVideo>();
        foreach (var v in await Videos(ids, stop))
            if (v.Id is not null) byId[v.Id] = v;
        var lost = new List<string>();
        lock (gate)
        {
            foreach (var c in cams)
            {
                var cur = known.TryGetValue(c.Id, out var k) ? k.VideoId : c.Seed;
                var live = byId.TryGetValue(cur, out var v) && v.Usable(c);
                known[c.Id] = (cur, live);
                if (!live && !lost.Contains(c.Channel)) lost.Add(c.Channel);
            }
            checkedAt = ForeignJs.Iso(Now());
        }
        var errors = new List<string>();
        // ライブでなくなったカメラのチャンネルを探し直す (チャンネルごとに 3 時間に 1 回まで)
        foreach (var ch in lost)
        {
            if (searchedAt.TryGetValue(ch, out var last) && Now() - last < SearchMinMs) continue;
            searchedAt[ch] = Now();
            try
            {
                await Research(ch, stop);
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                var why = $"{ch} を探し直せませんでした: {PollSource.Redact(Fetching.Describe(e))}";
                log($"[youtube] {why}");
                errors.Add(why);
            }
        }
        return errors;
    }

    /// <summary>チャンネルのいまのライブを探し、タイトルの合う配信をカメラに当てる</summary>
    async Task Research(string ch, CancellationToken stop)
    {
        var items = await Get("search", [
            ("part", "id"),
            ("channelId", ch),
            ("eventType", "live"),
            ("type", "video"),
            ("maxResults", "50"),
            ("fields", "items(id(videoId))"),
        ], stop);
        var found = items
            .Select(i => ForeignJs.Get(ForeignJs.Get(i, "id"), "videoId") is { ValueKind: JsonValueKind.String } s ? JsJson.StringOf(s) : null)
            .Where(Livecams.IsVideoId)
            .Select(s => s!)
            .ToList();
        var vs = await Videos(found, stop);
        foreach (var c in cams)
        {
            string id;
            lock (gate)
            {
                if (c.Channel != ch || (known.TryGetValue(c.Id, out var k) && k.Live)) continue;
                if (vs.Find(x => x.Usable(c)) is not { Id: { } found1 }) continue;
                id = found1;
                known[c.Id] = (id, true);
            }
            log($"[youtube] {c.Name} の配信が替わりました ({id})");
        }
    }

    /// <summary><c>/api/livecams</c> の答え</summary>
    public LivecamResponse Response()
    {
        lock (gate)
        {
            var fresh = checkedAt is not null && Now() - Time.Parse(checkedAt) <= StaleMs;
            var result = new Dictionary<string, LivecamState>();
            foreach (var c in cams)
            {
                var has = known.TryGetValue(c.Id, out var v);
                result[c.Id] = new LivecamState(fresh && has && v.Live ? v.VideoId : null, checkedAt);
            }
            return new LivecamResponse(true, result);
        }
    }

    public async Task RunAsync(CancellationToken stop)
    {
        var failures = 0;
        while (!stop.IsCancellationRequested)
        {
            var delay = CheckMs;
            try
            {
                var errors = await Check(stop);
                failures = 0;
                status.Seen(true);
                if (errors.Count > 0) status.Set("connected", string.Join(" / ", errors));
                else
                {
                    status.Recovered();
                    status.Set("connected");
                }
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                failures++;
                var why = PollSource.Redact(Fetching.Describe(e));
                log($"[youtube] 確かめられませんでした: {why}");
                string? at;
                lock (gate) at = checkedAt;
                status.Set(at is not null ? "connected" : "retrying", why);
                delay = Math.Min(MaxRetryMs, RetryMs * Math.Pow(2, failures - 1));
            }
            await wait(delay, stop);
        }
        status.Set("stopped");
    }
}
