using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>動かすかを決めるのに使う、いまの状態</summary>
public sealed record ProbeState(IReadOnlyList<Tsunami> Tsunamis, IReadOnlyList<Quake> Quakes, IReadOnlyList<WeatherWarning> Warnings);

/// <summary>1 回の更新の記録 (時刻は ISO 8601 の UTC、遅れは秒)。<c>AfterGap</c> は前に取れた回から 90 秒より空いている (起動・測り始め・失敗の後)</summary>
public sealed record TideRow(string FetchedAt, string DataTime, string? LastModified, double FetchDelaySec, double? ModifiedDelaySec, List<string> Triggers, bool AfterGap);

public sealed record TideProbeOptions
{
    public required Func<ProbeState> State { get; init; }
    public HttpClient? Http { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public Action<string>? Log { get; init; }
    public Func<long>? Now { get; init; }
    public double IntervalMs { get; init; } = 60_000;
}

/// <summary>
/// 気象庁 bosai の潮位観測情報 (tidelevel) の遅れを測る (tide-probe.ts。docs/design.md の「潮位観測情報を測った結果」)。
///
/// - 津波の警報・注意報の間、震度 5 弱以上か津波に触れたコメントのある地震から 2 時間、波浪警報の間だけ動く
/// - 動いている間は <c>tide_time.json</c> だけを 1 分ごとに取る (<c>If-None-Match</c>・<c>If-Modified-Since</c> を付ける)。
///   検潮所ごとの値は取らない
/// - 中の時刻が変わったら 1 行を <c>tide_latency</c> に足し、<c>tide-latency</c> で始まる 1 行をログに出力する
/// - 画面・通知には出さない。失敗してもほかの受信には響かない。<c>SONAE_TIDE_PROBE=off</c> で切る
/// </summary>
public sealed partial class TideProbe
{
    public const string TimeUrl = "https://www.jma.go.jp/bosai/tidelevel/data/tide/tide_time.json";

    /// <summary>地震の後に測る時間</summary>
    public const double QuakeWindowMs = 2 * 60 * 60_000;
    /// <summary>残す期間と行の数</summary>
    const int KeepDays = 90;
    public const int KeepRows = 10_000;
    /// <summary>前に取れた時刻からこれより空いていれば、その回の「取った時刻からの遅れ」は更新の時刻を表さない</summary>
    const long GapMs = 90_000;

    static readonly HttpClient SharedHttp = new();

    readonly Database db;
    readonly TideProbeOptions o;
    readonly HttpClient http;
    readonly Func<double, CancellationToken, Task> wait;
    readonly Action<string> log;
    readonly Func<long> now;
    string? etag;
    string? modified;
    string? lastData;
    long? lastOkAt;
    List<string> active = [];

    public TideProbe(Database db, TideProbeOptions o)
    {
        this.db = db;
        this.o = o;
        http = o.Http ?? SharedHttp;
        wait = o.Sleep ?? Fetching.Sleep;
        log = o.Log ?? Console.WriteLine;
        now = o.Now ?? (() => Time.NowMs());
        // 再起動の前と同じ更新を、もう一度足さない
        lastData = db.Use(c => Sql.Text(c, "SELECT data_time FROM tide_latency ORDER BY id DESC LIMIT 1"));
    }

    /// <summary>津波に触れたコメントか。「津波の心配はありません」「津波の影響はありません」は外す。「若干の海面変動」は入れる</summary>
    public static bool TsunamiComment(string c)
    {
        if (!c.Contains("津波", StringComparison.Ordinal) && !c.Contains("海面変動", StringComparison.Ordinal)) return false;
        return !c.Contains("津波の心配はありません", StringComparison.Ordinal) && !c.Contains("津波の影響はありません", StringComparison.Ordinal);
    }

    /// <summary>いま動かす理由 (tsunami・quake・wave)。無ければ空</summary>
    public static List<string> Triggers(ProbeState s, long now)
    {
        var out_ = new List<string>();
        // 大津波警報・津波警報・津波注意報のどれかが、どこかの予報区に出ている (津波予報だけなら入れない)
        if (s.Tsunamis.Any(t => t.Status == "normal" && !t.Ended && !t.Cancelled && t.Areas.Any(a => a.Grade is "major" or "warning" or "watch")))
            out_.Add("tsunami");
        if (s.Quakes.Any(q =>
        {
            if (q.Status != "normal" || q.Cancelled) return false;
            var at = Time.Parse(q.OriginTime ?? q.UpdatedAt);
            if (!double.IsFinite(at) || now - at >= QuakeWindowMs) return false;
            var strong = q.MaxInt is { } m && Intensity.Rank(m) >= Intensity.Rank("5-");
            return strong || q.Comments.Any(TsunamiComment);
        }))
            out_.Add("quake");
        // 波浪 (VPWW59) で警報以上 (波浪警報・波浪特別警報) がどこかの市町村等に出ている
        if (s.Warnings.Any(w => w.Status == "normal" && w.Code == "VPWW59" && w.Areas.Any(a => a.Kinds.Any(k => k.Level >= 3))))
            out_.Add("wave");
        return out_;
    }

    /// <summary><c>tide_time.json</c> の時刻をミリ秒で。読めなければ例外</summary>
    public static double ParseTime(string text)
    {
        var v = ForeignJs.ParseJson(text);
        // 気象庁の書き方は 2026-11-16T19:14:45+09:00。時差の無い書き方は読まない (どの時刻か決まらない)
        if (ForeignJs.Str(ForeignJs.Get(v, "time")) is not { } time || !TimePattern().IsMatch(time))
            throw new FormatException("tide_time.json の time が読めません");
        var at = Time.Parse(time);
        if (!double.IsFinite(at)) throw new FormatException("tide_time.json の time が読めません");
        return at;
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?(Z|[+-][0-9]{2}:[0-9]{2})\z")]
    private static partial Regex TimePattern();

    /// <summary>ログに出力する 1 行。<c>grep tide-latency</c> で探せる</summary>
    static string LogLine(TideRow r) =>
        $"tide-latency data={r.DataTime} fetched={r.FetchedAt} lastModified={r.LastModified ?? "-"} fetchDelay={Json.NumberText(r.FetchDelaySec)}s " +
        $"modifiedDelay={(r.ModifiedDelaySec is { } m ? $"{Json.NumberText(m)}s" : "-")} triggers={string.Join(",", r.Triggers)} afterGap={(r.AfterGap ? 1 : 0)}";

    /// <summary>1 分ごとの 1 回。動かす理由があれば取り、新しい更新なら記録を返す</summary>
    public async Task<TideRow?> Step(CancellationToken stop)
    {
        var triggers = Triggers(o.State(), now());
        var was = string.Join(",", active);
        active = triggers;
        if (string.Join(",", triggers) != was)
            log(triggers.Count > 0 ? $"[tide-probe] 潮位観測情報の遅れを測ります ({string.Join(",", triggers)})" : "[tide-probe] 潮位観測情報の遅れを測るのをやめます");
        if (triggers.Count == 0)
        {
            lastOkAt = null;
            return null;
        }
        return await FetchOnce(triggers, stop);
    }

    static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.NonValidated.TryGetValues(name, out var a) ? string.Join(", ", a)
        : res.Content.Headers.NonValidated.TryGetValues(name, out var b) ? string.Join(", ", b) : null;

    async Task<TideRow?> FetchOnce(List<string> triggers, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(20_000);
        using var req = new HttpRequestMessage(HttpMethod.Get, TimeUrl);
        req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
        if (etag is not null) req.Headers.TryAddWithoutValidation("if-none-match", etag);
        if (modified is not null) req.Headers.TryAddWithoutValidation("if-modified-since", modified);
        using var res = await http.SendAsync(req, timeout.Token);
        var fetchedAt = now();
        var afterGap = lastOkAt is not { } ok || fetchedAt - ok > GapMs;
        if ((int)res.StatusCode == 304)
        {
            lastOkAt = fetchedAt;
            return null;
        }
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"{(int)res.StatusCode} が返りました");
        var data = ParseTime(await Fetching.ReadTextCapped(res, TimeUrl, timeout.Token));
        lastOkAt = fetchedAt;
        etag = Header(res, "etag");
        var modifiedHeader = Header(res, "last-modified");
        modified = modifiedHeader;
        var dataTime = ForeignJs.Iso(data);
        if (dataTime == lastData) return null;
        var modifiedAt = modifiedHeader is null ? double.NaN : Time.Parse(modifiedHeader);
        var row = new TideRow(
            Time.Iso(fetchedAt),
            dataTime,
            double.IsFinite(modifiedAt) ? ForeignJs.Iso(modifiedAt) : null,
            ForeignJs.Round((fetchedAt - data) / 1000),
            double.IsFinite(modifiedAt) ? ForeignJs.Round((modifiedAt - data) / 1000) : null,
            triggers,
            afterGap);
        Save(row);
        lastData = dataTime;
        log(LogLine(row));
        return row;
    }

    void Save(TideRow r) => db.Use(c =>
    {
        Sql.Run(c, """
            INSERT INTO tide_latency (fetched_at, data_time, last_modified, fetch_delay_s,
              modified_delay_s, triggers, after_gap) VALUES (?, ?, ?, ?, ?, ?, ?)
            """, r.FetchedAt, r.DataTime, r.LastModified, (long)r.FetchDelaySec, r.ModifiedDelaySec is { } m ? (long)m : null,
            string.Join(",", r.Triggers), r.AfterGap ? 1 : 0);
        var before = ForeignJs.Iso(Time.Parse(r.FetchedAt) - KeepDays * 24 * 60 * 60_000.0);
        Sql.Run(c, "DELETE FROM tide_latency WHERE fetched_at < ?", before);
        Sql.Run(c, "DELETE FROM tide_latency WHERE id <= (SELECT id FROM tide_latency ORDER BY id DESC LIMIT 1 OFFSET ?)", KeepRows);
    });

    /// <summary>止めるまで 1 分ごとに回す。失敗はログに出力するだけで、続けて失敗したら間隔を空ける (上限 15 分)</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        var failures = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Step(stop);
                failures = 0;
            }
            catch (Exception e)
            {
                if (stop.IsCancellationRequested) break;
                failures++;
                lastOkAt = null;
                log($"[tide-probe] 測れませんでした: {Fetching.Describe(e)}");
            }
            var delay = failures == 0 ? o.IntervalMs : Math.Min(15 * 60_000, o.IntervalMs * Math.Pow(2, failures - 1));
            await wait(delay, stop);
        }
    }
}
