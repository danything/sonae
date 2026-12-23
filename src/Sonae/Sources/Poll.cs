using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>読むときに使える道具 (一覧から本文を取得する情報源が使う)</summary>
public interface IPollTools
{
    /// <summary>本文を 1 つ取る (同じヘッダーを付け、20 秒で打ち切る)。200 でなければ例外</summary>
    Task<string> FetchText(string url);
    CancellationToken Stop { get; }
    /// <summary>この回で取り残したものがある (次の回も一覧を 304 にせず読み直す)</summary>
    void LeftLater();
}

public sealed record PollOptions
{
    public required string Id { get; init; }
    public required string Url { get; init; }
    /// <summary>起動したときと、長く途切れた後に読む URL</summary>
    public string? BackfillUrl { get; init; }
    public required double IntervalMs { get; init; }
    public required double MinIntervalMs { get; init; }
    /// <summary>続けて失敗したときの間隔の上限 (既定は 15 分)</summary>
    public double? MaxBackoffMs { get; init; }
    /// <summary>答えが返らない失敗 (回線切れなど) のときの間隔の上限。回数制限のある相手では延ばす</summary>
    public double MaxOfflineMs { get; init; } = 2 * 60_000;
    public double? GapMs { get; init; }
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
    /// <summary>受けた本文から、渡すものを作る。読めなければ例外を投げる</summary>
    public required Func<string, string, IPollTools, Task<List<Incoming>>> Parse { get; init; }
    public required HttpClient Http { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public Action<string>? Log { get; init; }
    public TimeProvider? Time { get; init; }
}

/// <summary>
/// HTTP で決まった間隔に取得する情報源のループ。
/// 間隔は minIntervalMs より短くしない・条件付きの取得 (304 なら何もしない)・続けて失敗したら間隔を倍々に空ける・
/// 起動したときと取得が gapMs より長く途切れた後に backfillUrl を 1 回読む
/// </summary>
public sealed partial class PollSource : ISource
{
    readonly ISourceContext ctx;
    readonly PollOptions o;
    readonly double interval;
    readonly StatusTracker status;
    readonly Dictionary<string, (string? Etag, string? Modified)> cache = [];

    public PollSource(ISourceContext ctx, PollOptions o)
    {
        this.ctx = ctx;
        this.o = o;
        interval = Math.Max(o.MinIntervalMs, o.IntervalMs);
        status = new StatusTracker(o.Id, ctx.OnStatus, new SourceTransport { Kind = "poll", EveryMs = interval }, o.Time);
    }

    public string Id => o.Id;
    public SourceStatus Status() => status.Get();

    /// <summary>文の中の URL に入る API のキー (Authorization=・key=・token= の値) を伏せる</summary>
    public static string Redact(string s) => KeyPattern().Replace(s, "$1***");

    [GeneratedRegex(@"([?&](?:authorization|api_?key|key|token)=)[^&\s""'<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex KeyPattern();

    HttpRequestMessage Request(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
        foreach (var (k, v) in o.Headers ?? new Dictionary<string, string>()) req.Headers.TryAddWithoutValidation(k, v);
        return req;
    }

    async Task<string> FetchText(string url, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(20_000);
        using var req = Request(url);
        using var res = await o.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{Redact(url)} が {(int)res.StatusCode} を返しました");
        return await res.Content.ReadAsStringAsync(timeout.Token);
    }

    sealed class Tools(PollSource s, CancellationToken stop) : IPollTools
    {
        public bool Leftover;
        public Task<string> FetchText(string url) => s.FetchText(url, stop);
        public CancellationToken Stop => stop;
        public void LeftLater() => Leftover = true;
    }

    async Task Once(string url, CancellationToken stop)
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
        if ((int)res.StatusCode == 304) return;
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"{(int)res.StatusCode} が返りました", null, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync(timeout.Token);
        var tools = new Tools(this, stop);
        var items = await o.Parse(text, url, tools);
        var fresh = false;
        foreach (var m in items)
        {
            if (ctx.Seen(m.Source, m.Key)) continue;
            ctx.Emit(m);
            fresh = true;
        }
        // 渡し終えてから控える (途中で失敗したら、次も 304 にならず読み直す)。取り残しがあれば控えない
        if (tools.Leftover) cache.Remove(url);
        else
            cache[url] = (Header(res, "etag"), Header(res, "last-modified"));
        status.Seen(fresh);
    }

    /// <summary>応答のヘッダーを、受けた文字のまま (本体のヘッダーも見る)</summary>
    public static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.NonValidated.TryGetValues(name, out var v) || res.Content.Headers.NonValidated.TryGetValues(name, out v)
            ? string.Join(", ", v)
            : null;

    public async Task RunAsync(CancellationToken stop)
    {
        var wait = o.Sleep ?? Fetching.Sleep;
        var log = o.Log ?? Console.WriteLine;
        var maxBackoff = Math.Max(interval, o.MaxBackoffMs ?? 15 * 60_000);
        var maxOffline = Math.Clamp(o.MaxOfflineMs, interval, maxBackoff);
        var gap = o.GapMs ?? 10 * 60_000;
        long lastOk = 0;
        var failures = 0;
        var offline = false;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (o.BackfillUrl is { } back && Time.NowMs(o.Time) - lastOk > gap) await Once(back, stop);
                await Once(o.Url, stop);
                lastOk = Time.NowMs(o.Time);
                failures = 0;
                status.Seen(false);
                status.Set("connected");
            }
            catch (Exception err)
            {
                if (stop.IsCancellationRequested) break;
                failures++;
                offline = err is HttpRequestException { StatusCode: null } or OperationCanceledException;
                var why = Redact(Fetching.Describe(err));
                log($"[{o.Id}] 取れませんでした: {why}");
                status.Set("retrying", why);
            }
            var delay = failures == 0 ? interval : Math.Min(offline ? maxOffline : maxBackoff, interval * Math.Pow(2, failures - 1));
            await wait(delay, stop);
        }
        status.Set("stopped");
    }
}
