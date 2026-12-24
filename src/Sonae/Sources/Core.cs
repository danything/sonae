using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

// 情報源の共通の道具 (張り直し・決まった間隔の取得・時刻・HTTP。張り直しの間隔は src/lib/backoff.ts と同じ)。

/// <summary>1 つの情報源。止めるまで受け続け、切れたら自分で張り直す</summary>
public interface ISource
{
    string Id { get; }
    Task RunAsync(CancellationToken stop);
    SourceStatus Status();
}

/// <summary>情報源から受け手 (Store と Broker) への口</summary>
public interface ISourceContext
{
    void Emit(Incoming m);
    /// <summary>もう受けた鍵か (取り直さないため)</summary>
    bool Seen(string source, string key);
    void OnStatus(SourceStatus s) { }
}

/// <summary>時刻の道具。日本時間は固定の +09:00 (日本に夏時間は無いので TimeZoneInfo に頼らない)</summary>
public static partial class Time
{
    public static readonly TimeSpan Jst = TimeSpan.FromHours(9);

    /// <summary>ISO 8601 の時刻 (UTC、ミリ秒まで、Z)</summary>
    public static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static string Iso(long ms) => Iso(DateTimeOffset.FromUnixTimeMilliseconds(ms));

    public static string NowIso(TimeProvider? time = null) => Iso((time ?? TimeProvider.System).GetUtcNow());

    public static long NowMs(TimeProvider? time = null) => (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>P2P・Wolfx の時刻 (<c>2006/01/02 15:04:05.999</c>、日本時間) を ISO 8601 (+09:00) に。形式が違えば null</summary>
    public static string? JstToIso(string? value)
    {
        if (value is null) return null;
        var m = JstPattern().Match(value.Trim());
        if (!m.Success) return null;
        var s = m.Groups[6].Success ? m.Groups[6].Value : "00";
        return $"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}T{m.Groups[4].Value}:{m.Groups[5].Value}:{s}{m.Groups[7].Value}+09:00";
    }

    [GeneratedRegex(@"^([0-9]{4})/([0-9]{2})/([0-9]{2}) ([0-9]{2}):([0-9]{2})(?::([0-9]{2})(\.[0-9]+)?)?\z")]
    private static partial Regex JstPattern();

    /// <summary>ISO 8601 と RFC 1123 の時刻をミリ秒に。読めなければ NaN</summary>
    public static double Parse(string? s)
    {
        if (string.IsNullOrEmpty(s)) return double.NaN;
        // 日付だけ (YYYY-MM-DD) は UTC
        if (DateOnlyPattern().IsMatch(s))
            return DateTimeOffset.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds();
        // 時差の無い日時は日本時間
        if (LocalPattern().IsMatch(s) && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return new DateTimeOffset(local, Jst).ToUnixTimeMilliseconds();
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t))
            return t.ToUnixTimeMilliseconds();
        return double.NaN;
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z")]
    private static partial Regex DateOnlyPattern();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2}(\.[0-9]+)?)?\z")]
    private static partial Regex LocalPattern();
}

/// <summary>張り直しの間隔。指数のバックオフに揺らぎを足す (既定は 1 秒から倍々、上限 30 秒、full jitter)</summary>
public sealed class Backoff(double min = 1_000, double max = 30_000, Func<double>? random = null, double spread = 1)
{
    int attempt;
    readonly Func<double> random = random ?? Random.Shared.NextDouble;

    public double Next()
    {
        var cap = Math.Min(max, min * Math.Pow(2, attempt));
        attempt = Math.Min(attempt + 1, 30);
        return Math.Round(cap * (1 - spread + random() * spread), MidpointRounding.AwayFromZero);
    }

    public void Reset() => attempt = 0;
}

/// <summary>情報源ごとの状態。変わったら onChange に知らせる</summary>
public sealed class StatusTracker
{
    readonly Lock gate = new();
    readonly Action<SourceStatus>? onChange;
    readonly TimeProvider time;
    SourceStatus value;

    public StatusTracker(string id, Action<SourceStatus>? onChange = null, SourceTransport? transport = null, TimeProvider? time = null)
    {
        this.onChange = onChange;
        this.time = time ?? TimeProvider.System;
        value = new SourceStatus { Id = id, State = "connecting", Since = Time.NowIso(this.time), Transport = transport };
    }

    public SourceStatus Get()
    {
        lock (gate) return value;
    }

    public void Set(string state, string? error = null)
    {
        SourceStatus now;
        bool changed;
        lock (gate)
        {
            changed = state != value.State;
            value = value with { State = state, Since = changed ? Time.NowIso(time) : value.Since, LastError = error ?? value.LastError };
            now = value;
        }
        if (changed || error is not null) onChange?.Invoke(now);
    }

    /// <summary>直ったとき。直近のエラーを消して知らせる (エラーが無ければ何もしない)</summary>
    public void Recovered()
    {
        SourceStatus now;
        lock (gate)
        {
            if (value.LastError is null) return;
            value = value with { LastError = null };
            now = value;
        }
        onChange?.Invoke(now);
    }

    /// <summary>状態に添える中身 (災害時の通行止めの見つけた災害) を替えて知らせる</summary>
    public void Detail(RoadDiscoverStatus roads)
    {
        SourceStatus now;
        lock (gate)
        {
            value = value with { Roads = roads };
            now = value;
        }
        onChange?.Invoke(now);
    }

    public void Seen(bool message)
    {
        var at = Time.NowIso(time);
        lock (gate) value = value with { LastSeenAt = at, LastMessageAt = message ? at : value.LastMessageAt };
    }
}

/// <summary>情報源の HTTP の道具</summary>
public static class Fetching
{
    /// <summary>情報源に名乗る名前。個人の連絡先は入れない</summary>
    public const string UserAgent = "sonae (+https://github.com/danything/sonae)";
    /// <summary>sonae から外へ送る HttpClient (通知・ログイン) にも同じ User-Agent を付ける</summary>
    public static void Named(HttpClient c) => c.DefaultRequestHeaders.TryAddWithoutValidation("user-agent", UserAgent);

    /// <summary>情報源の本体を読む上限 (開いた後の大きさ)</summary>
    public const int MaxBodyBytes = 8 * 1024 * 1024;

    /// <summary>待てば取れそうな HTTP の失敗か (5xx・408・429)</summary>
    public static bool RetryableStatus(int status) => status >= 500 || status == 408 || status == 429;

    /// <summary>止める合図が来たら早く起きる sleep</summary>
    public static async Task Sleep(double ms, CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, ms)), stop);
        }
        catch (OperationCanceledException)
        {
            // 止めた
        }
    }

    /// <summary>本体を上限まで読んで文字にする。超えたら <see cref="BodyTooLargeException"/></summary>
    public static async Task<string> ReadTextCapped(HttpResponseMessage res, string url, CancellationToken stop, int max = MaxBodyBytes)
    {
        await using var s = await res.Content.ReadAsStreamAsync(stop);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buf, stop)) > 0)
        {
            if (ms.Length + n > max) throw new BodyTooLargeException(url, max);
            ms.Write(buf, 0, n);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length).TrimStart('\ufeff');
    }

    /// <summary>
    /// 状態や理由に出す文 (<c>Error: …</c>。時間切れは <c>TimeoutError: …</c>)。例外の型の名前は出さず、中身の文だけを出す
    /// </summary>
    public static string Describe(Exception e) => e switch
    {
        OperationCanceledException => "TimeoutError: The operation timed out.",
        _ => $"Error: {e.Message}",
    };
}

public sealed class BodyTooLargeException(string url, int max = Fetching.MaxBodyBytes)
    : Exception($"{url} の本体が {max / 1024 / 1024}MB を超えました");

/// <summary>`load` を `everyMs` ごとに呼ぶ。false が返ったら 10 分から倍々 (上限 6 時間) の間隔で呼び直す</summary>
public static class RefreshLoop
{
    public static async Task Run(Func<CancellationToken, Task<bool>> load, double everyMs, Func<double, CancellationToken, Task> wait, CancellationToken stop)
    {
        var fail = 0;
        while (!stop.IsCancellationRequested)
        {
            var ok = await load(stop);
            fail = ok ? 0 : fail + 1;
            await wait(ok ? everyMs : Math.Min(6 * 60 * 60_000, 10 * 60_000 * Math.Pow(2, fail - 1)), stop);
        }
    }
}

/// <summary>WebSocket の必要なところだけ (テストで差し替える)</summary>
public interface ISocket : IAsyncDisposable
{
    Task ConnectAsync(CancellationToken stop);
    Task SendAsync(string text, CancellationToken stop);
    /// <summary>次の 1 通 (文字)。閉じたら null</summary>
    Task<string?> ReceiveAsync(CancellationToken stop);
    Task CloseAsync();
}

/// <summary>本物の WebSocket (ClientWebSocket)</summary>
public sealed class ClientSocket(string url, IReadOnlyDictionary<string, string>? headers = null) : ISocket
{
    readonly ClientWebSocket ws = new();
    readonly SemaphoreSlim sending = new(1, 1);
    /// <summary>こちらから閉じたのに、相手が閉じないときの打ち切り</summary>
    readonly CancellationTokenSource closing = new();

    public async Task ConnectAsync(CancellationToken stop)
    {
        ws.Options.SetRequestHeader("user-agent", Fetching.UserAgent);
        foreach (var (k, v) in headers ?? new Dictionary<string, string>()) ws.Options.SetRequestHeader(k, v);
        await ws.ConnectAsync(new Uri(url), stop);
    }

    public async Task SendAsync(string text, CancellationToken stop)
    {
        await sending.WaitAsync(stop);
        try
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, stop);
        }
        finally
        {
            sending.Release();
        }
    }

    public async Task<string?> ReceiveAsync(CancellationToken stop)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(stop, closing.Token);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        while (true)
        {
            var r = await ws.ReceiveAsync(buf, life.Token);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, r.Count);
            if (ms.Length > Fetching.MaxBodyBytes) throw new BodyTooLargeException(url);
            if (r.EndOfMessage) return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
    }

    public async Task CloseAsync()
    {
        try
        {
            closing.CancelAfter(TimeSpan.FromSeconds(5));
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var t = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, t.Token);
            }
        }
        catch
        {
            // もう閉じている
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        ws.Dispose();
        sending.Dispose();
        closing.Dispose();
    }
}

public sealed record SocketLoopOptions
{
    public required string Url { get; init; }
    public required StatusTracker Status { get; init; }
    public Func<string, ISocket>? Connect { get; init; }
    public Backoff? Backoff { get; init; }
    /// <summary>何も来なければ切れたとみなす時間。null で見ない (P2P・AXIS)。つながるまでは 30 秒で打ち切る</summary>
    public double? IdleMs { get; init; } = 90_000;
    public double StableMs { get; init; } = 60_000;
    /// <summary>つながったとき (埋め直しに使う)</summary>
    public Func<ISocket, Task>? OnOpen { get; init; }
    public required Action<string, ISocket> OnMessage { get; init; }
    /// <summary>つながっていた接続が切れたとき (止めたときも)</summary>
    public Action<ISocket>? OnClose { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public Action<string>? Log { get; init; }
    /// <summary>止めたときに状態を「停止」にしない</summary>
    public bool KeepStateOnStop { get; init; }
    public TimeProvider? Time { get; init; }
}

/// <summary>止めるまで WebSocket を張り続ける</summary>
public static class SocketLoop
{
    const double ConnectTimeout = 30_000;

    public static async Task Run(SocketLoopOptions o, CancellationToken stop)
    {
        var connect = o.Connect ?? (url => new ClientSocket(url));
        var backoff = o.Backoff ?? new Backoff();
        var wait = o.Sleep ?? Fetching.Sleep;
        var log = o.Log ?? Console.WriteLine;
        var time = o.Time ?? TimeProvider.System;
        while (!stop.IsCancellationRequested)
        {
            o.Status.Set("connecting");
            var openedAt = await Once(o, connect, log, time, stop);
            if (stop.IsCancellationRequested) break;
            if (openedAt is { } at && Time.NowMs(time) - at >= o.StableMs) backoff.Reset();
            var delay = backoff.Next();
            o.Status.Set("retrying");
            log($"[{o.Status.Get().Id}] 切れました。{JsNumber.Text(Math.Round(delay / 100, MidpointRounding.AwayFromZero) / 10)} 秒後に張り直します");
            await wait(delay, stop);
        }
        if (!o.KeepStateOnStop) o.Status.Set("stopped");
    }

    /// <summary>1 回つないで、切れるまで待つ。つながった時刻を返す (つながらなければ null)</summary>
    static async Task<long?> Once(SocketLoopOptions o, Func<string, ISocket> connect, Action<string> log, TimeProvider time, CancellationToken stop)
    {
        long? openedAt = null;
        ISocket ws;
        try
        {
            ws = connect(o.Url);
        }
        catch (Exception e)
        {
            o.Status.Set("retrying", Fetching.Describe(e));
            return null;
        }
        // 無通信の見張り。受けるたびに延ばす
        using var idle = new CancellationTokenSource();
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, idle.Token);
        void Arm()
        {
            var limit = openedAt is null ? ConnectTimeout : o.IdleMs;
            if (limit is { } l) idle.CancelAfter(TimeSpan.FromMilliseconds(l));
            else idle.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        void TimedOut()
        {
            var limit = openedAt is null ? ConnectTimeout : o.IdleMs ?? 0;
            log($"[{o.Status.Get().Id}] {JsNumber.Text(limit / 1000)} 秒何も来ないので張り直します");
            o.Status.Set("retrying", "無通信");
        }
        try
        {
            Arm();
            try
            {
                await ws.ConnectAsync(both.Token);
            }
            catch (OperationCanceledException) when (idle.IsCancellationRequested && !stop.IsCancellationRequested)
            {
                TimedOut();
                return null;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception e)
            {
                o.Status.Set("retrying", e.Message);
                return null;
            }
            openedAt = Time.NowMs(time);
            o.Status.Set("connected");
            o.Status.Seen(false);
            Arm();
            if (o.OnOpen is { } open)
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await open(ws);
                    }
                    catch (Exception e)
                    {
                        log($"[{o.Status.Get().Id}] 埋め直しに失敗しました: {Fetching.Describe(e)}");
                    }
                }, CancellationToken.None);
            while (true)
            {
                string? text;
                try
                {
                    text = await ws.ReceiveAsync(both.Token);
                }
                catch (OperationCanceledException) when (idle.IsCancellationRequested && !stop.IsCancellationRequested)
                {
                    TimedOut();
                    break;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception e)
                {
                    o.Status.Set("retrying", e.Message);
                    break;
                }
                if (text is null) break;
                Arm();
                try
                {
                    o.OnMessage(text, ws);
                }
                catch (Exception e)
                {
                    log($"[{o.Status.Get().Id}] 受けたものを扱えませんでした: {Fetching.Describe(e)}");
                }
            }
        }
        finally
        {
            await ws.DisposeAsync();
            if (openedAt is not null)
            {
                try
                {
                    o.OnClose?.Invoke(ws);
                }
                catch (Exception e)
                {
                    log($"[{o.Status.Get().Id}] 切れたときの後始末に失敗しました: {Fetching.Describe(e)}");
                }
            }
        }
        return openedAt;
    }
}
