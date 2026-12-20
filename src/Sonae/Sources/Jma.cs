using Sonae.Model;

namespace Sonae.Sources;

public sealed record JmaOptions
{
    public string? FeedUrl { get; init; }
    public string? LongFeedUrl { get; init; }
    public double? IntervalMs { get; init; }
    public required HttpClient Http { get; init; }
    public Action<string>? Log { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public TimeProvider? Time { get; init; }
}

/// <summary>
/// 気象庁防災情報 XML (PULL 型。src/lib/server/sources/jma.ts)。高頻度フィードを 60 秒ごとに取る。地震火山 (eqvol.xml) と、
/// 気象の随時 (extra.xml) の 2 つを、同じ作りの別の情報源として動かす。気象の情報源は、その他 (other.xml) と
/// 定時 (regular.xml) のフィードも間隔を空けて取る。
/// - `If-None-Match` と `If-Modified-Since` を付ける (変わっていなければ 304)。60 秒より短くしない
/// - 一度取った電文は取り直さない (Atom の id を raw_messages に持つ)。404・410 が返った電文も、そのフィードに
///   載っている間は取り直さない (5xx などの一時的な失敗は次の回に取り直す)
/// - 起動したときと、取得が 10 分以上途切れた後に、長期フィードを 1 回だけ読む
/// - 1 日 10GB を超えると IP が遮断される。種別で絞り、知らない種別は取らない
/// - その時点の状態をまるごと持つ種別は、同じ府県予報区のいちばん新しい電文だけを取る
/// 出典: 気象庁防災情報 XML の公開 (https://www.data.jma.go.jp/developer/xml/feed/)
/// </summary>
public static class Jma
{
    const string FeedBase = "https://www.data.jma.go.jp/developer/xml/feed";
    public const string JmaFeed = FeedBase + "/eqvol.xml";

    /// <summary>
    /// フィードは取れても、電文の本体が続けてこの回数だけ取れなければ (5xx・408・429)、受けられていないとみなして
    /// 状態を「再接続中」にする (予備の源が動き出す)
    /// </summary>
    public const int TelegramMissLimit = 3;

    /// <summary>
    /// 状態をまるごと持つ種別で、同じ府県予報区のものは新しい 1 つだけを残す (並びは新しい順のまま)。
    /// 府県予報区はファイル名の種別の後ろ (`_VPWW55_471000.xml` の `471000`) で見分ける
    /// </summary>
    public static List<FeedEntry> LatestSnapshots(List<FeedEntry> entries, IReadOnlySet<string>? snapshot)
    {
        if (snapshot is null) return entries;
        var seen = new HashSet<string>();
        return entries.FindAll(e =>
        {
            if (!snapshot.Contains(e.Code)) return true;
            if (AreaOf(e.Url, e.Code) is not { } area) return true;
            return seen.Add($"{e.Code}_{area}");
        });
    }

    /// <summary>`_<種別>_([^/]+)\.xml$` の ([^/]+)</summary>
    static string? AreaOf(string url, string code)
    {
        if (!url.EndsWith(".xml", StringComparison.Ordinal)) return null;
        var tag = $"_{code}_";
        for (var i = url.IndexOf(tag, StringComparison.Ordinal); i >= 0; i = url.IndexOf(tag, i + 1, StringComparison.Ordinal))
        {
            var from = i + tag.Length;
            var to = url.Length - 4;
            if (to > from && url.IndexOf('/', from, to - from) < 0) return url[from..to];
        }
        return null;
    }

    /// <summary>地震火山のフィード (eqvol.xml)</summary>
    public static ISource JmaSource(ISourceContext ctx, JmaOptions o) => new JmaFeedSource(ctx, new FeedKind(
        "jma", JmaFeed, FeedBase + "/eqvol_l.xml", JmaXml.WantedCodes, null, (xml, code, _) => JmaXml.ParseJmaXml(xml, code), []), o);

    /// <summary>
    /// 気象の随時のフィード (extra.xml。警報・注意報・竜巻・洪水・台風・解説情報など) と、その他のフィード (other.xml。潮位の解説情報)・
    /// 定時のフィード (regular.xml。早期注意情報)
    /// </summary>
    public static ISource JmaWeatherSource(ISourceContext ctx, JmaOptions o) => new JmaFeedSource(ctx, new FeedKind(
        "jma-weather", FeedBase + "/extra.xml", FeedBase + "/extra_l.xml", JmaWeather.WeatherCodes, JmaWeather.WeatherSnapshotCodes, JmaWeather.ParseWeatherXml,
        [
            // その他のフィード (other.xml) には、潮位の気象解説情報 (VMCJ53〜55) が載る。海上警報などほかの電文が多く、急ぐ電文は無いので 5 分ごと
            new MoreFeed(FeedBase + "/other.xml", FeedBase + "/other_l.xml", 5 * 60_000),
            // 定時のフィード (regular.xml) には早期注意情報 (VPFD61・VPFW60) が載る。取らない電文が多く (約 300KB)、
            // 早期注意情報は 1 日 3 回の定時が主なので 10 分ごと
            new MoreFeed(FeedBase + "/regular.xml", FeedBase + "/regular_l.xml", 10 * 60_000),
        ]), o);
}

/// <summary>一緒に取るほかのフィード。EveryMs ごとに取る (急がない電文だけが載るフィード)</summary>
sealed record MoreFeed(string FeedUrl, string LongFeedUrl, double EveryMs);

/// <summary>フィードごとに違うところ。Parse の 3 つ目はフィードのリンク (府県予報区のコードがファイル名の後ろにある)</summary>
sealed record FeedKind(
    string Id,
    string FeedUrl,
    string LongFeedUrl,
    IReadOnlySet<string> Wanted,
    IReadOnlySet<string>? Snapshot,
    Func<string, string, string?, List<Normalized>> Parse,
    List<MoreFeed> More);

sealed class JmaFeedSource : ISource
{
    const double GapMs = 10 * 60_000;

    readonly ISourceContext ctx;
    readonly FeedKind kind;
    readonly JmaOptions o;
    readonly double interval;
    readonly StatusTracker status;
    readonly Action<string> log;
    readonly Dictionary<string, (string? Etag, string? Modified)> cache = [];
    /// <summary>
    /// フィードごとの、404・410 が返った電文 (Atom の id)。そのフィードを読んで載っていなければ忘れる。
    /// 長期フィードと高頻度のフィードに同じ電文が載るので、どちらかで覚えていれば取得しない
    /// </summary>
    readonly Dictionary<string, HashSet<string>> gone = [];
    readonly string tag;

    public JmaFeedSource(ISourceContext ctx, FeedKind kind, JmaOptions o)
    {
        this.ctx = ctx;
        this.kind = kind;
        this.o = o;
        interval = Math.Max(60_000, o.IntervalMs ?? 60_000);
        status = new StatusTracker(kind.Id, ctx.OnStatus, new SourceTransport { Kind = "poll", EveryMs = interval }, o.Time);
        log = o.Log ?? Console.WriteLine;
        tag = $"[{kind.Id}]";
    }

    public string Id => kind.Id;
    public SourceStatus Status() => status.Get();

    bool IsGone(string id) => gone.Values.Any(s => s.Contains(id));

    double Now() => Time.NowMs(o.Time);

    static HttpRequestMessage Request(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
        return req;
    }

    /// <summary>
    /// フィードを取り、まだ取っていない電文を渡す。電文を全部取れてから控える (途中で失敗したら、次も
    /// 304 にならず読み直して、取り残しを取得する)
    /// </summary>
    async Task<bool> Feed(string url, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(20_000);
        using var req = Request(url);
        if (cache.TryGetValue(url, out var c))
        {
            if (c.Etag is not null) req.Headers.TryAddWithoutValidation("if-none-match", c.Etag);
            if (c.Modified is not null) req.Headers.TryAddWithoutValidation("if-modified-since", c.Modified);
        }
        using var res = await o.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if ((int)res.StatusCode == 304) return true;
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"フィードが {(int)res.StatusCode} を返しました");
        var text = await Fetching.ReadTextCapped(res, url, timeout.Token);
        if (!await Take(url, JmaXml.ParseFeed(text), stop)) return false;
        cache[url] = (PollSource.Header(res, "etag"), PollSource.Header(res, "last-modified"));
        return true;
    }

    /// <summary>まだ取っていない電文を、古い順に取って渡す。取れなかった電文があれば false</summary>
    async Task<bool> Take(string feedUrl, List<FeedEntry> entries, CancellationToken stop)
    {
        var listed = entries.Select(e => e.Id).ToHashSet();
        var missing = (gone.GetValueOrDefault(feedUrl) ?? []).Where(listed.Contains).ToHashSet();
        gone[feedUrl] = missing;
        var todo = Jma.LatestSnapshots(entries.FindAll(e => kind.Wanted.Contains(e.Code)), kind.Snapshot)
            .Where(e => !IsGone(e.Id) && !ctx.Seen(kind.Id, e.Id))
            .Reverse()
            .ToList();
        var all = true;
        foreach (var e in todo)
        {
            if (stop.IsCancellationRequested) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(20_000);
            using var req = Request(e.Url);
            using var res = await o.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var code = (int)res.StatusCode;
            if (!res.IsSuccessStatusCode)
            {
                log($"{tag} {e.Url} が {code} を返しました");
                // 取り直すのは、待てば取れそうなもの (5xx・408・429) だけ。404・410 は覚えて、
                // フィードが変わって読み直しても、載っている間は取得しない
                if (Fetching.RetryableStatus(code)) all = false;
                else if (code is 404 or 410) missing.Add(e.Id);
                continue;
            }
            string body;
            try
            {
                body = await Fetching.ReadTextCapped(res, e.Url, timeout.Token);
            }
            catch (BodyTooLargeException err)
            {
                // 大きすぎる電文は取り直しても同じなので、404 と同じく載っている間は取得しない
                log($"{tag} {err.Message}");
                missing.Add(e.Id);
                continue;
            }
            try
            {
                ctx.Emit(new Incoming { Source = kind.Id, Key = e.Id, Code = e.Code, Body = body, Items = kind.Parse(body, e.Code, e.Url) });
            }
            catch (Exception err)
            {
                // 読めない電文も原文は残す (読み方を直したら流し直す)
                log($"{tag} {e.Code} を読めませんでした: {Fetching.Describe(err)}");
                ctx.Emit(new Incoming { Source = kind.Id, Key = e.Id, Code = e.Code, Body = body, Items = [], Error = Fetching.Describe(err) });
            }
            status.Seen(true);
        }
        return all;
    }

    public async Task RunAsync(CancellationToken stop)
    {
        var wait = o.Sleep ?? Fetching.Sleep;
        // 電文まで全部取れた最後の時刻と、長期フィードを最後に取得した時刻
        double lastOk = 0;
        var lastLong = double.NegativeInfinity;
        // 長期フィードの回で電文を取り残したか。取り切れるまで (10 分に 1 回) 長期フィードを読む
        var longPending = false;
        // 一緒に取るほかのフィードの、次に取る時刻・最後に取れた時刻・長期フィードを最後に取得した時刻・取り残し
        var moreNext = new Dictionary<string, double>();
        var moreOk = new Dictionary<string, double>();
        var moreLong = new Dictionary<string, double>();
        var morePending = new HashSet<string>();
        // フィードは取れたが、電文の本体を取り残した回が続いた数
        var missed = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var complete = true;
                // 10 分以上取り残しがあれば長期フィードで埋める。長期フィード (大きい) を取得するのは 10 分に 1 回まで
                var now0 = Now();
                if ((now0 - lastOk > GapMs || longPending) && now0 - lastLong > GapMs)
                {
                    complete = await Feed(o.LongFeedUrl ?? kind.LongFeedUrl, stop);
                    longPending = !complete;
                    // フィードが取れたときだけ数える (フィードが落ちている間は、戻った回にすぐ取る)
                    lastLong = now0;
                }
                complete = await Feed(o.FeedUrl ?? kind.FeedUrl, stop) && complete;
                if (complete) lastOk = Now();
                // 急がないほかのフィードの失敗は、記録して次の間隔に回すだけにする (主のフィードの状態と間隔に響かせない)
                foreach (var m in kind.More)
                {
                    var now = Now();
                    if (now < moreNext.GetValueOrDefault(m.FeedUrl)) continue;
                    moreNext[m.FeedUrl] = now + m.EveryMs - 1000;
                    try
                    {
                        // 電文を取り残した回は「取れた」に数えない (次の回に長期フィードで埋める)
                        var done = true;
                        if ((now - moreOk.GetValueOrDefault(m.FeedUrl) > GapMs + m.EveryMs || morePending.Contains(m.FeedUrl))
                            && now - moreLong.GetValueOrDefault(m.FeedUrl, double.NegativeInfinity) > GapMs)
                        {
                            done = await Feed(m.LongFeedUrl, stop);
                            moreLong[m.FeedUrl] = now;
                            if (done) morePending.Remove(m.FeedUrl);
                            else morePending.Add(m.FeedUrl);
                        }
                        done = await Feed(m.FeedUrl, stop) && done;
                        if (done) moreOk[m.FeedUrl] = Now();
                    }
                    catch (Exception err) when (!stop.IsCancellationRequested)
                    {
                        log($"{tag} {m.FeedUrl} を取れませんでした: {Fetching.Describe(err)}");
                    }
                }
                // 電文の本体を取り残した回は、受けたことにしない。続けば「再接続中」にする
                if (complete)
                {
                    missed = 0;
                    status.Seen(false);
                    status.Set("connected");
                }
                else if (++missed >= Jma.TelegramMissLimit)
                    status.Set("retrying", $"電文を {missed} 回続けて取れません (配信元が 5xx などを返しています)");
            }
            catch (Exception err)
            {
                if (stop.IsCancellationRequested) break;
                log($"{tag} フィードを取れませんでした: {Fetching.Describe(err)}");
                status.Set("retrying", Fetching.Describe(err));
            }
            await wait(interval, stop);
        }
        status.Set("stopped");
    }
}
