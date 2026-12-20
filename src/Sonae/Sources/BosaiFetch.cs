using Sonae.Model;

namespace Sonae.Sources;

/// <summary>条件付きの取得の控え (ETag・Last-Modified)</summary>
public sealed record BosaiValidators(string? Etag = null, string? Modified = null);

/// <summary>取った本文と、次に条件を付けるための控え</summary>
public sealed record BosaiBody(string Text, BosaiValidators Validators);

/// <summary>200 でも 304 でもないとき。Status を見て、取り直すか (5xx など) 諦めるか (404・410) を決める</summary>
public sealed class BosaiHttpException(string url, int status, string? message = null)
    : Exception(message ?? $"{url} が {status} を返しました")
{
    public int Status { get; } = status;
}

/// <summary>
/// 気象庁ホームページ (bosai) の JSON を取る道具 (bosai-fetch.ts)。予備の源 (jma-bosai-weather・jma-bosai-eqvol) が使う。
/// - 一覧は条件付きで取る (If-None-Match と If-Modified-Since)。変わっていなければ 304 で本体を運ばない
/// - 控えを覚えるのは呼ぶ側が決める (Remember)。採れなかった報があっても控えは覚え、読み直すときは手元の本文を使う
/// - 圧縮は HttpClient の自動の展開に任せる (渡す HttpClient の handler で AutomaticDecompression を付ける)
/// - 本体は開いた後で 8MB までしか読まない
/// </summary>
public sealed class BosaiFetcher(HttpClient http, double timeoutMs = 20_000)
{
    readonly Dictionary<string, BosaiValidators> validators = [];
    readonly Lock gate = new();

    /// <summary>取る。conditional なら覚えた控えを付け、304 なら null。200 でも 304 でもなければ <see cref="BosaiHttpException"/></summary>
    public async Task<BosaiBody?> Get(string url, CancellationToken stop, bool conditional)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
        BosaiValidators? v = null;
        if (conditional)
            lock (gate) validators.TryGetValue(url, out v);
        if (!string.IsNullOrEmpty(v?.Etag)) req.Headers.TryAddWithoutValidation("if-none-match", v.Etag);
        if (!string.IsNullOrEmpty(v?.Modified)) req.Headers.TryAddWithoutValidation("if-modified-since", v.Modified);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var status = (int)res.StatusCode;
        if (status == 304) return null;
        if (status is < 200 or > 299) throw new BosaiHttpException(url, status);
        string text;
        try
        {
            text = await Fetching.ReadTextCapped(res, url, timeout.Token);
        }
        catch (BodyTooLargeException e)
        {
            throw new BosaiHttpException(url, 413, e.Message);
        }
        static string? Header(HttpResponseMessage r, string name) =>
            r.Headers.TryGetValues(name, out var a) || r.Content.Headers.TryGetValues(name, out a) ? string.Join(", ", a) : null;
        return new BosaiBody(text, new BosaiValidators(Header(res, "etag"), Header(res, "last-modified")));
    }

    /// <summary>次からこの控えを付けて取る。控えが無い応答なら前の控えを捨てる (古い控えで 304 をもらい、変わった本文を読み損ねない)</summary>
    public void Remember(string url, BosaiValidators v)
    {
        lock (gate)
        {
            if (!string.IsNullOrEmpty(v.Etag) || !string.IsNullOrEmpty(v.Modified)) validators[url] = v;
            else validators.Remove(url);
        }
    }

    /// <summary>取り直してよい失敗か (5xx・408・429・つながらない・時間切れ)。404・410・大きすぎる本文などは取り直しても取れない</summary>
    public static bool Retryable(Exception err) => err is not BosaiHttpException h || Fetching.RetryableStatus(h.Status);
}

/// <summary>予備の 1 つの一覧を取る処理。読めない報・取れない報の訳を返す (待つ長さは延ばさず、受信の状態に出す)</summary>
public delegate Task<List<string>?> StandbyPart(CancellationToken stop, double since);

public sealed record StandbyLoop
{
    public required StatusTracker Status { get; init; }
    /// <summary>主の源のいまの状態</summary>
    public required Func<SourceStatus> Primary { get; init; }
    /// <summary>一覧ごとの名前と取る処理。1 つの一覧の失敗で、ほかの一覧を待たせない</summary>
    public required IReadOnlyList<(string Name, StandbyPart Part)> Parts { get; init; }
    public required Func<double> Now { get; init; }
    public required Func<double, CancellationToken, Task> Wait { get; init; }
    public required Action<string> Log { get; init; }
    public required string Tag { get; init; }
}

/// <summary>主の源が取れない間だけ回すループ (bosai-fetch.ts の runStandby)。2 つの予備で同じものを使う</summary>
public static class Standby
{
    /// <summary>予備の 1 回の間隔。配信元の max-age (60 秒) より短くしない</summary>
    public const double IntervalMs = 60_000;
    /// <summary>主のフィードがこれより長く取れなければ、予備を取得する (主は 60 秒ごとなので、続けて 3 回ほど取れないとき)</summary>
    public const double GraceMs = 3 * 60_000;
    /// <summary>主のフィードが最後に取れた時刻から、これだけ前の報までは予備でも採る (フィードに載るまでの遅れの分)</summary>
    const double OverlapMs = 10 * 60_000;
    /// <summary>主のフィードが一度も取れていないときに、予備で採る報の古さの上限</summary>
    const double ColdStartMs = 24 * 60 * 60_000;
    const double MaxBackoffMs = 15 * 60_000;

    /// <summary>主のフィードが取れていないか (予備を取得するか)</summary>
    public static bool PrimaryDown(SourceStatus s, double now)
    {
        if (s.State is "connected" or "off") return false;
        var last = Time.Parse(s.LastSeenAt ?? s.Since);
        return !double.IsFinite(last) || now - last > GraceMs;
    }

    /// <summary>予備で採る報の時刻の下限。主のフィードが最後に取れた時刻 (に余裕を持たせる) より前の報は、気象庁 XML で受けている</summary>
    static double Cutoff(SourceStatus p, double now)
    {
        var last = p.LastSeenAt is { Length: > 0 } s ? Time.Parse(s) : double.NaN;
        return double.IsFinite(last) ? last - OverlapMs : now - ColdStartMs;
    }

    /// <summary>
    /// 主の源が取れない間だけ、1 分ごとに一覧を取る。取れている間は standby で何も取得しない。
    /// 続けて取れない一覧だけ、倍々 (上限 15 分) に間を空ける (ほかの一覧は 1 分ごとのまま)
    /// </summary>
    public static async Task Run(StandbyLoop o, CancellationToken stop)
    {
        var status = o.Status;
        // 一覧ごとの、続けて取れなかった数と、次に取得する時刻と、最後の訳
        var held = new Dictionary<string, (int Fail, double Until, string Error)>();
        while (!stop.IsCancellationRequested)
        {
            if (!PrimaryDown(o.Primary(), o.Now()))
            {
                held.Clear();
                status.Set("standby");
                await o.Wait(IntervalMs, stop);
                continue;
            }
            // 主が落ちている間は主の最後に取れた時刻が動かないので、境は落ちてから変わらない。
            // 一覧が 304 の間に境が動いても、受けた報は Seen で除くので二重にはならない
            var since = Cutoff(o.Primary(), o.Now());
            var errors = new List<string>();
            // 一覧は取れたが、読めない報・取れない報があった訳
            var problems = new List<string>();
            foreach (var (name, part) in o.Parts)
            {
                var has = held.TryGetValue(name, out var h);
                if (has && h.Until > o.Now())
                {
                    errors.Add(h.Error);
                    continue;
                }
                try
                {
                    problems.AddRange(await part(stop, since) ?? []);
                    held.Remove(name);
                }
                catch (Exception err)
                {
                    if (stop.IsCancellationRequested) break;
                    var text = Fetching.Describe(err);
                    o.Log($"{o.Tag} 取れませんでした: {text}");
                    var fail = (has ? h.Fail : 0) + 1;
                    var backoff = Math.Min(MaxBackoffMs, IntervalMs * Math.Pow(2, fail - 1));
                    // 1 回目の失敗は次の回 (1 分後) に取り直す。間は回の間隔から少し引いて、時計のずれで 1 回飛ばさない
                    held[name] = (fail, o.Now() + backoff - IntervalMs / 2, text);
                    errors.Add(text);
                }
            }
            if (stop.IsCancellationRequested) break;
            if (errors.Count == 0)
            {
                status.Seen(false);
                if (problems.Count > 0) status.Set("retrying", string.Join(" / ", problems));
                else
                {
                    status.Set("connected");
                    status.Recovered();
                }
            }
            else status.Set("retrying", string.Join(" / ", [.. errors, .. problems]));
            // 回の間はいつも 1 分 (主が戻れば次の回で待機に戻る)
            await o.Wait(IntervalMs, stop);
        }
        status.Set("stopped");
    }
}
