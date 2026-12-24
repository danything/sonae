using System.Text;
using System.Text.Json;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>SSE の 1 件</summary>
public sealed record SseMessage(string Event, string Data);

/// <summary>SSE の字を少しずつ受けて、1 件ずつに分ける (コメント行 <c>: ping</c> は数えない)</summary>
public sealed class SseParser
{
    string buf = "";
    string ev = "";
    readonly List<string> data = [];

    public List<SseMessage> Push(string chunk)
    {
        buf += chunk;
        if (buf.Length > Fetching.MaxBodyBytes) throw new FormatException("SSE の 1 行が長すぎます");
        var out_ = new List<SseMessage>();
        int nl;
        while ((nl = buf.AsSpan().IndexOfAny('\r', '\n')) >= 0)
        {
            // CRLF の間で切れているかもしれないので、次を待つ
            if (buf[nl] == '\r' && nl == buf.Length - 1) break;
            var line = buf[..nl];
            var sep = buf.AsSpan(nl).StartsWith("\r\n") ? 2 : 1;
            buf = buf[(nl + sep)..];
            if (line == "")
            {
                if (data.Count > 0) out_.Add(new SseMessage(ev == "" ? "message" : ev, string.Join("\n", data)));
                ev = "";
                data.Clear();
                continue;
            }
            if (line.StartsWith(':')) continue;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var name = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..];
            if (value.StartsWith(' ')) value = value[1..];
            if (name == "event") ev = value;
            else if (name == "data") data.Add(value);
        }
        return out_;
    }
}

public sealed record TremOptions
{
    public string Url { get; init; } = "https://api.lb.exptech.dev/api/v1/trem/sse/rts";
    /// <summary>観測点の表。2 つのノードは同じ表を返す (ETag はノードごと)。先のほうから取る</summary>
    public IReadOnlyList<string> StationUrls { get; init; } =
    [
        "https://static.core-tnn1.exptech.dev/resource/station",
        "https://static.core-tyo1.exptech.dev/resource/station",
    ];
    public HttpClient? Http { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public Func<double>? Random { get; init; }
    /// <summary>何も来なければ切れたとみなす時間 (文書の 90 秒)</summary>
    public double IdleMs { get; init; } = 90_000;
    /// <summary>観測点の表を取り直す間隔 (1 日)</summary>
    public double StationsEveryMs { get; init; } = 24 * 60 * 60_000;
    public Action<SourceStatus>? OnStatus { get; init; }
    public Action<string>? Log { get; init; }
    public TimeProvider? Time { get; init; }
}

/// <summary>
/// ExpTech の TREM-RTS (台湾の TREM-net の観測点のいまの揺れ)。docs/design.md の 2.9。
///
/// - 授權頁で RTS は「註明來源・不可商用」。token は要らない。出典は画面の「出典と注意」の窓と地図の隅
/// - <b>通知には使わない。</b> 受けたものは DB に入れず、Broker にも流さない。<see cref="RtsBoard"/> に今の値だけを持つ
/// - 既定の sleep のモードでつなぐ (地震の間だけ 0.5 秒ごとに送り、ふだんは 60 秒ごとの <c>: ping</c> だけ)
/// - 張り直しは文書のとおり 3 秒から倍々、上限 60 秒に揺らぎを足す。429 は 60 秒より短く張り直さない。
///   90 秒何も来なければ (ping も含めて) 切れたとみなす
/// - 観測点の表は起動したときと 1 日に 1 回、返したノードごとの ETag で <c>If-None-Match</c> を付けて取る (CSV)
/// - 壊れても他の情報源に響かない (この中で例外を受け、状態に出すだけ)
/// </summary>
public sealed class TremSource : ISource
{
    static readonly HttpClient SharedHttp = new();

    readonly RtsBoard board;
    readonly TremOptions o;
    readonly StatusTracker status;
    readonly HttpClient http;
    readonly Func<double, CancellationToken, Task> wait;
    readonly Action<string> log;
    readonly TimeProvider time;
    readonly Dictionary<string, string> etags = [];

    public TremSource(RtsBoard board, TremOptions? options = null)
    {
        this.board = board;
        o = options ?? new TremOptions();
        time = o.Time ?? TimeProvider.System;
        status = new StatusTracker("trem", o.OnStatus, new SourceTransport { Kind = "sse" }, time);
        http = o.Http ?? SharedHttp;
        wait = o.Sleep ?? Fetching.Sleep;
        log = o.Log ?? Console.WriteLine;
    }

    public string Id => "trem";
    public SourceStatus Status() => status.Get();

    /// <summary>観測点の表 (CSV、見出しの行つき) を読む。使っている (<c>work</c> が 1) 観測点だけ。id → [経度, 緯度]</summary>
    public static OrderedDictionary<string, RtsStation> ParseStations(string text)
    {
        var out_ = new OrderedDictionary<string, RtsStation>();
        var lines = ForeignJs.Trim(text).Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l).ToList();
        var head = lines[0].Split(',').Select(ForeignJs.Trim).ToList();
        lines.RemoveAt(0);
        var id = head.IndexOf("id");
        var lat = head.IndexOf("lat");
        var lon = head.IndexOf("lon");
        var work = head.IndexOf("work");
        if (id < 0 || lat < 0 || lon < 0) throw new FormatException("観測点の表に id・lat・lon の列がありません");
        foreach (var line in lines)
        {
            var f = line.Split(',');
            string? At(int k) => k < f.Length ? f[k] : null;
            if (work >= 0 && (At(work) is { } w ? ForeignJs.Trim(w) : null) != "1") continue;
            var key = At(id) is { } k ? ForeignJs.Trim(k) : null;
            var y = At(lat) is { } a ? ForeignJs.ToNumber(a) : double.NaN;
            var x = At(lon) is { } b ? ForeignJs.ToNumber(b) : double.NaN;
            if (string.IsNullOrEmpty(key) || !double.IsFinite(x) || !double.IsFinite(y)) continue;
            if (Math.Abs(y) > 90 || Math.Abs(x) > 180) continue;
            out_[key] = new RtsStation(x, y);
        }
        return out_;
    }

    /// <summary>RTS の 1 つのスナップショット (base64 の gzip の JSON) を読む。観測点 id → 計測震度 (<c>i</c>)</summary>
    public static List<KeyValuePair<string, double>> DecodeRts(string data)
    {
        var plain = Relay.Gunzip(Convert.FromBase64String(data.Trim()), Fetching.MaxBodyBytes) ?? throw new FormatException("gzip を開けないか、大きすぎます");
        var doc = ForeignJs.ParseJson(Encoding.UTF8.GetString(plain));
        var stations = ForeignJs.Get(doc, "stations");
        if (stations is not { ValueKind: JsonValueKind.Object or JsonValueKind.Array } s) throw new FormatException("stations がありません");
        var i = new List<KeyValuePair<string, double>>();
        foreach (var (k, v) in JsJson.Entries(s))
            if (JsJson.Num(JsJson.Get(v, "i")) is { } n) i.Add(new(k, n));
        return i;
    }

    /// <summary>
    /// 張り直すまでの時間。文書のとおり 3 秒から倍々で上限 60 秒、それに 1 秒までの揺らぎを足す。
    /// 429 (使いすぎ) のときは 60 秒より短くしない
    /// </summary>
    public static double Delay(int attempt, bool limited, Func<double>? random = null)
    {
        var b = Math.Min(60_000, 3_000 * Math.Pow(2, Math.Min(attempt, 10)));
        var d = b + ForeignJs.Round((random ?? System.Random.Shared.NextDouble)() * 1_000);
        return limited ? Math.Max(60_000, d) : d;
    }

    /// <summary>観測点の表を取る。変わっていなければ (304) 何もしない。取れたら true</summary>
    async Task<bool> LoadStations(CancellationToken stop)
    {
        foreach (var u in o.StationUrls)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(20_000);
                using var req = new HttpRequestMessage(HttpMethod.Get, u);
                req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
                if (etags.TryGetValue(u, out var tag)) req.Headers.TryAddWithoutValidation("if-none-match", tag);
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if ((int)res.StatusCode == 304) return true;
                if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"{u} が {(int)res.StatusCode} を返しました");
                // 中身は CSV (Content-Type は application/json だが、文書のとおり字として読む)
                var m = ParseStations(await Fetching.ReadTextCapped(res, u, timeout.Token));
                if (m.Count == 0) throw new InvalidOperationException("使える観測点がありません");
                var next = res.Headers.ETag?.ToString();
                // ETag は返したノードのものだけを、そのノードに送る
                etags.Clear();
                if (!string.IsNullOrEmpty(next)) etags[u] = next;
                board.SetStations(m);
                return true;
            }
            catch (Exception e)
            {
                if (stop.IsCancellationRequested) return false;
                log($"[trem] 観測点の表を取れませんでした: {Fetching.Describe(e)}");
            }
        }
        return false;
    }

    /// <summary>1 回つないで、切れるまで読む。つながった時刻と、429 だったかを返す</summary>
    async Task<(long? OpenedAt, bool Limited)> Once(CancellationToken stop)
    {
        using var ctl = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var gate = new Lock();
        ITimer? timer = null;
        var done = false;
        // つながるまでは 30 秒、つながってからは 90 秒何も来なければ切る
        void Arm(double ms)
        {
            lock (gate)
            {
                timer?.Dispose();
                timer = time.CreateTimer(_ =>
                {
                    lock (gate)
                    {
                        if (done) return;
                        log($"[trem] {JsNumber.Text(ms / 1000)} 秒何も来ないので張り直します");
                        status.Set("retrying", "無通信");
                        ctl.Cancel();
                    }
                }, null, TimeSpan.FromMilliseconds(ms), Timeout.InfiniteTimeSpan);
            }
        }
        long? openedAt = null;
        try
        {
            Arm(30_000);
            using var req = new HttpRequestMessage(HttpMethod.Get, o.Url);
            req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
            req.Headers.TryAddWithoutValidation("accept", "text/event-stream");
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ctl.Token);
            if ((int)res.StatusCode == 429)
            {
                status.Set("retrying", "429 (使いすぎ)");
                return (null, true);
            }
            if (!res.IsSuccessStatusCode)
            {
                status.Set("retrying", $"{(int)res.StatusCode} が返りました");
                return (null, false);
            }
            openedAt = Time.NowMs(time);
            status.Set("connected");
            status.Seen(false);
            Arm(o.IdleMs);
            var parser = new SseParser();
            var decoder = Encoding.UTF8.GetDecoder();
            await using var body = await res.Content.ReadAsStreamAsync(ctl.Token);
            var buf = new byte[16384];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(buf.Length) + 2];
            // 読めないスナップショットが続く間 (地震の間は 0.5 秒ごとに来る) は、最初の 1 回だけ知らせる
            var unreadable = false;
            int n;
            while ((n = await body.ReadAsync(buf, ctl.Token)) > 0)
            {
                Arm(o.IdleMs);
                status.Seen(false);
                var c = decoder.GetChars(buf, 0, n, chars, 0, false);
                foreach (var m in parser.Push(new string(chars, 0, c)))
                {
                    if (m.Event != "message") continue;
                    try
                    {
                        board.Put(DecodeRts(m.Data));
                        status.Seen(true);
                        if (unreadable)
                        {
                            unreadable = false;
                            status.Recovered();
                        }
                    }
                    catch (Exception e)
                    {
                        if (unreadable) continue;
                        unreadable = true;
                        status.Set("connected", $"読めないスナップショット: {Fetching.Describe(e)}");
                    }
                }
            }
            status.Set("retrying", "切れました");
        }
        catch (Exception e)
        {
            if (!stop.IsCancellationRequested && !ctl.IsCancellationRequested) status.Set("retrying", Fetching.Describe(e));
        }
        finally
        {
            lock (gate)
            {
                done = true;
                timer?.Dispose();
            }
        }
        return (openedAt, false);
    }

    public async Task RunAsync(CancellationToken stop)
    {
        // 1 日ごとに観測点の表を取り直す
        _ = Refresh(stop);
        var attempt = 0;
        while (!stop.IsCancellationRequested)
        {
            status.Set("connecting");
            var r = await Once(stop);
            if (stop.IsCancellationRequested) break;
            // 60 秒つながっていたら間隔を戻す
            if (r.OpenedAt is { } at && Time.NowMs(time) - at >= 60_000) attempt = 0;
            var delay = Delay(attempt, r.Limited, o.Random);
            attempt += 1;
            status.Set("retrying");
            log($"[trem] {JsNumber.Text(ForeignJs.Round(delay / 100) / 10)} 秒後に張り直します");
            await wait(delay, stop);
        }
        status.Set("stopped");
    }

    async Task Refresh(CancellationToken stop)
    {
        try
        {
            await RefreshLoop.Run(LoadStations, o.StationsEveryMs, wait, stop);
        }
        catch (Exception e)
        {
            log($"[trem] 観測点の表の取得が止まりました: {Fetching.Describe(e)}");
        }
    }
}
