using System.Text;
using System.Text.Json;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>替えたトークンと、最後に Token Refresh API を呼んだ時刻の置き場 (DB の settings)</summary>
public interface IAxisTokenStore
{
    string? Token();
    void SaveToken(string token);
    double? RefreshedAt();
    void MarkRefresh(double at);
}

/// <summary>DB の settings に置く (settings.ts の readSetting・writeSetting と同じ形: 値は JSON、updated_by は axis)</summary>
public sealed class DbAxisTokenStore(Database db) : IAxisTokenStore
{
    JsonElement? Read(string key)
    {
        var text = db.Use(c => Sql.Text(c, "SELECT value FROM settings WHERE key = ?", key));
        if (text is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    void Write(string key, string json) => db.Use(c => Sql.Run(c, """
        INSERT INTO settings (key, value, updated_by, updated_at) VALUES (?, ?, 'axis', ?)
        ON CONFLICT (key) DO UPDATE SET value = excluded.value, updated_by = excluded.updated_by, updated_at = excluded.updated_at
        """, key, json, Time.NowMs()));

    public string? Token() => Read("axis-token") is { ValueKind: JsonValueKind.String } v && JsJson.StringOf(v) is { Length: > 0 } s ? s : null;

    public void SaveToken(string token)
    {
        var sb = new StringBuilder();
        JsJson.WriteString(sb, token);
        Write("axis-token", sb.ToString());
    }

    public double? RefreshedAt() => Read("axis-token-refresh-at") is { ValueKind: JsonValueKind.Number } v ? JsJson.Number(v) : null;

    public void MarkRefresh(double at) => Write("axis-token-refresh-at", JsJson.NumberText(at));
}

public sealed record AxisOptions
{
    public HttpClient? Http { get; init; }
    /// <summary>つなぐ (URL と、送るヘッダー)。既定は ClientSocket</summary>
    public Func<string, IReadOnlyDictionary<string, string>, ISocket>? Connect { get; init; }
    public Action<string>? Log { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    /// <summary>トークンを替える時期を決める時計 (ミリ秒)</summary>
    public Func<double>? Now { get; init; }
    public Backoff? Backoff { get; init; }
    public double HeartbeatMs { get; init; } = 60_000;
    public int MaxFailedConnects { get; init; } = 5;
    public Action<SourceStatus>? OnStatus { get; init; }
    public TimeProvider? Time { get; init; }
}

/// <summary>
/// AXIS (合同会社プリオリス、https://axis.prioris.jp/) の WebSocket (axis.ts)。緊急地震速報 (eew チャンネル) を、
/// Wolfx と P2P地震情報に足す 3 つ目の源として受ける (docs/design.md の 2.1)。同じ接続で気象庁の電文のチャンネル (jmx-*) も受け、
/// 気象庁のフィードより早く着いた電文を気象庁のフィードと同じ源と鍵で入れる (<see cref="AxisJmx"/>)。
/// - 家庭ごとに AXIS に登録したトークン (AXIS_TOKEN) があるときだけ作る。無ければどこにもつながない。
///   登録した人が自分のサーバーで受け、自分と同居の家族の画面と通知にだけ出す使い方は私的な利用に入ると、2026-11-30 にプリオリスから確かめた
/// - トークンは秘密。ログ・受信の状態・URL には出さない (Authorization のヘッダーで送る)
/// - 接続先は Available Servers List API で 1 つ選ぶ。使い始めと、60 秒続かない接続が 5 回続いたときに選び直す。接続は 1 本
/// - つながると文字の hello が来る。JSON はその後から読む。上限を超えると error: … が来るので、切って間隔を空ける
/// - 接続を保つため、60 秒ごとに hb を送る。無通信では切らず、切れたことは close で知る
/// - 張り直しは 5 秒から倍々、上限 10 分 (full jitter)
/// - トークンは月末で切れる。有効期限 (読めなければ日本時間の月末) まで 7 日を切ったら Token Refresh API で翌月末までのものに替え、
///   DB の設定に覚える。呼ぶのは 1 日に 1 回まで。AXIS_TOKEN を新しいものに替えたら、有効期限の遅いほうを使う
/// - 受けたものの原文は残す。読めない形のものも、訳を付けて原文を残す
/// </summary>
public static class Axis
{
    public const string ServerList = "https://axis.prioris.jp/api/server/list/";
    public const string TokenRefresh = "https://axis.prioris.jp/api/token/refresh/";

    const double DayMs = 24 * 60 * 60_000;
    /// <summary>有効期限までがこれより短くなったら、トークンを替える (文書は、今月の残りが 7 日を切ったら替えるよう書いている)</summary>
    const double RefreshBeforeMs = 7 * DayMs;
    /// <summary>トークンを替える時期か確かめる間隔 (手元の時計だけで決める。API を呼ぶのは 1 日に 1 回まで)</summary>
    const double RefreshCheckMs = 6 * 60 * 60_000;
    /// <summary>トークンが受け付けられないとき・契約が切れたときに、接続先の一覧を取り直すまで待つ長さ</summary>
    const double RejectedWaitMs = 6 * 60 * 60_000;
    /// <summary>この長さ続いた接続は、うまくつながったとみなす</summary>
    const double StableMs = 60_000;
    /// <summary>接続先の一覧と Token Refresh API の答えを待つ長さ</summary>
    const double HttpTimeoutMs = 20_000;

    /// <summary>環境変数のトークン。空なら null (この源は作らない)</summary>
    public static string? TokenFrom(string? env) => env is null || JsJson.Trim(env) is not { Length: > 0 } t ? null : t;

    /// <summary>
    /// JWT の有効期限 (exp、ミリ秒)。読めなければ null。署名は確かめない (AXIS のサーバーが確かめる)。
    /// 使うのは、どちらのトークンを使うかと、替える時期を決めるためだけ
    /// </summary>
    public static double? TokenExpiry(string token)
    {
        var parts = token.Split('.');
        if (parts.Length < 2 || parts[1] == "") return null;
        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Base64Loose(parts[1])));
            return JsJson.Get(doc.RootElement, "exp") is { ValueKind: JsonValueKind.Number } e && JsJson.Num(e) is { } exp ? exp * 1000 : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Buffer.from(s, "base64") に寄せた読み方 (base64url の字も受け、= を求めない。読めない字の所で止める)</summary>
    static byte[] Base64Loose(string s)
    {
        var bytes = new List<byte>();
        int acc = 0, bits = 0;
        foreach (var c in s)
        {
            int v = c switch
            {
                >= 'A' and <= 'Z' => c - 'A',
                >= 'a' and <= 'z' => c - 'a' + 26,
                >= '0' and <= '9' => c - '0' + 52,
                '+' or '-' => 62,
                '/' or '_' => 63,
                _ => -1,
            };
            if (v < 0) break;
            acc = (acc << 6) | v;
            bits += 6;
            if (bits >= 8)
            {
                bits -= 8;
                bytes.Add((byte)(acc >> bits));
                acc &= (1 << bits) - 1;
            }
        }
        return [.. bytes];
    }

    /// <summary>日本時間で今月の終わり (翌月 1 日の 0 時)</summary>
    static double MonthEndJst(double now)
    {
        var jst = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Floor(now)).ToOffset(Time.Jst);
        var next = new DateTimeOffset(jst.Year, jst.Month, 1, 0, 0, 0, Time.Jst).AddMonths(1);
        return next.ToUnixTimeMilliseconds();
    }

    /// <summary>トークンを替える時期か。有効期限が読めなければ、日本時間の今月の終わりまでで決める</summary>
    public static bool RefreshDue(string token, double now) => (TokenExpiry(token) ?? MonthEndJst(now)) - now < RefreshBeforeMs;

    /// <summary>環境変数のものと覚えたもののうち、有効期限の遅いほう (読めなければ環境変数のもの)</summary>
    public static string PickToken(string env, string? saved)
    {
        if (string.IsNullOrEmpty(saved) || saved == env) return env;
        var a = TokenExpiry(env);
        var b = TokenExpiry(saved);
        return b is not null && (a is null || b > a) ? saved : env;
    }

    /// <summary>wss://… を、つなぐ URL (/socket) に。wss でなければ null</summary>
    public static string? SocketUrl(string? server)
    {
        if (server is null || !Uri.TryCreate(server, UriKind.Absolute, out var u) || u.Scheme != "wss") return null;
        var path = u.AbsolutePath is "" or "/" ? "/socket" : u.AbsolutePath;
        var user = u.UserInfo is { Length: > 0 } ui ? ui + "@" : "";
        var port = u.IsDefaultPort || u.Port < 0 ? "" : $":{u.Port}";
        return $"wss://{user}{u.Host}{port}{path}{u.Query}{u.Fragment}";
    }

    /// <summary>トークンが空なら null (どこにもつながない)</summary>
    public static ISource? Source(ISourceContext ctx, string? envToken, IAxisTokenStore? store = null, AxisOptions? o = null) =>
        string.IsNullOrEmpty(envToken) ? null : new AxisSource(ctx, envToken, store, o ?? new AxisOptions());

    /// <summary>接続先の一覧の答え。Rejected はトークンか契約の問題 (取り直しても同じなので長く待つ)</summary>
    sealed record Servers(string? Url, bool Rejected = false, string? Why = null);

    sealed class AxisSource : ISource
    {
        static readonly HttpClient SharedHttp = new();

        readonly ISourceContext ctx;
        readonly IAxisTokenStore? store;
        readonly AxisOptions o;
        readonly StatusTracker status;
        readonly HttpClient http;
        readonly Action<string> log;
        readonly Func<double, CancellationToken, Task> wait;
        readonly Func<double> now;
        volatile string token;

        public AxisSource(ISourceContext ctx, string envToken, IAxisTokenStore? store, AxisOptions o)
        {
            this.ctx = ctx;
            this.store = store;
            this.o = o;
            status = new StatusTracker("axis", o.OnStatus ?? ctx.OnStatus, new SourceTransport { Kind = "websocket" }, o.Time);
            http = o.Http ?? SharedHttp;
            log = o.Log ?? Console.WriteLine;
            wait = o.Sleep ?? Fetching.Sleep;
            now = o.Now ?? (() => Time.NowMs(o.Time));
            token = PickToken(envToken, store?.Token());
        }

        public string Id => "axis";
        public SourceStatus Status() => status.Get();

        Dictionary<string, string> Auth() => new() { ["authorization"] = $"Bearer {token}", ["user-agent"] = Fetching.UserAgent };

        async Task<(int Status, string Text)> Get(string url, CancellationToken stop)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(HttpTimeoutMs));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (k, v) in Auth()) req.Headers.TryAddWithoutValidation(k, v);
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var code = (int)res.StatusCode;
            return (code, code is >= 200 and <= 299 ? await Fetching.ReadTextCapped(res, url, timeout.Token) : "");
        }

        /// <summary>例外の訳 (Bun の e.message に寄せる)</summary>
        static string Message(Exception e) => e is OperationCanceledException ? "The operation timed out." : e.Message;

        async Task<Servers> List(CancellationToken stop)
        {
            try
            {
                var (code, text) = await Get(ServerList, stop);
                if (code is 401 or 403) return new(null, true, "トークンが受け付けられません (期限切れか、取り消されています)");
                if (code == 402) return new(null, true, "AXIS の契約が切れています");
                if (code is < 200 or > 299) return new(null, false, $"接続先の一覧を取れません (HTTP {code})");
                var body = ForeignJs.ParseJson(text);
                var url = JsJson.Arr(JsJson.Get(body, "servers")).Select(s => SocketUrl(JsJson.Text(s))).FirstOrDefault(u => u is not null);
                return url is not null ? new(url) : new(null, false, "接続先の一覧が空です");
            }
            catch (Exception e)
            {
                return new(null, false, $"接続先の一覧を取れません ({Message(e)})");
            }
        }

        /// <summary>有効期限まで 7 日を切っていて、前に Token Refresh API を呼んでから 1 日たっていれば、トークンを替える</summary>
        async Task Refresh(CancellationToken stop)
        {
            var t = now();
            if (!RefreshDue(token, t)) return;
            var last = store?.RefreshedAt();
            if (last is { } l && t - l < DayMs) return;
            try
            {
                store?.MarkRefresh(t);
                var (code, text) = await Get(TokenRefresh, stop);
                if (code == 402)
                {
                    log("[axis] AXIS の契約が切れているので、トークンを替えられません");
                    status.Set(status.Get().State, "AXIS の契約が切れています");
                    return;
                }
                if (code is < 200 or > 299)
                {
                    log($"[axis] トークンを替えられませんでした (HTTP {code})");
                    return;
                }
                var body = ForeignJs.ParseJson(text);
                var next = JsJson.Text(JsJson.Get(body, "token")) is { } s ? JsJson.Trim(s) : "";
                if (next == "" || next == token)
                {
                    log("[axis] トークンはまだ替わりません");
                    return;
                }
                token = next;
                store?.SaveToken(next);
                // 新しいトークンは次につなぐときから使う (いまの接続はそのまま)
                log("[axis] トークンを翌月末までのものに替えました");
            }
            catch (Exception e)
            {
                if (stop.IsCancellationRequested) return;
                log($"[axis] トークンを替えられませんでした ({Message(e)})");
            }
        }

        /// <summary>
        /// 気象庁の電文 (jmx-*) を、気象庁のフィードと同じ源と鍵で入れる (先に着いたほうだけが入る)。原文は AXIS の JSON のまま残す。
        /// AXIS の源にも同じ鍵で、受けた時刻だけの行を残す (気象庁のフィードとどちらが先に着いたかを比べるため)。
        /// 読めなければ気象庁の源には入れず (気象庁のフィードが取得できるように)、AXIS の源の行に訳と原文を残す
        /// </summary>
        void Jmx(JmxMessage j, string text)
        {
            if (j.Type == "skip")
            {
                if (!j.Quiet) log($"[axis] {j.Why}");
                return;
            }
            var (source, key, code, xml) = (j.Source!, j.Key!, j.Code!, j.Xml!);
            // AXIS で前に受けた電文 (同じものが 2 回来た)
            if (ctx.Seen("axis", key)) return;
            // 気象庁のフィードが先に入れた電文。受けた時刻だけを残す
            if (ctx.Seen(source, key))
            {
                ctx.Emit(new Incoming { Source = "axis", Key = key, Code = code, Items = [] });
                return;
            }
            List<Normalized> items;
            try
            {
                items = source == "jma" ? JmaXml.ParseJmaXml(xml, code) : JmaWeather.ParseWeatherXml(xml, code, key);
            }
            catch (Exception e)
            {
                var why = $"{code} を読めませんでした: {e.Message}";
                log($"[axis] {why}");
                ctx.Emit(new Incoming { Source = "axis", Key = key, Code = code, Body = text, Items = [], Error = why });
                return;
            }
            status.Seen(true);
            ctx.Emit(new Incoming { Source = "axis", Key = key, Code = code, Items = [] });
            ctx.Emit(new Incoming { Source = source, Key = key, Code = code, Body = text, Items = items });
        }

        /// <summary>1 本の接続の間のもの</summary>
        sealed class Conn
        {
            /// <summary>hello を受けたか (受けるまで JSON を読まない)</summary>
            public bool Ready;
            public long? OpenedAt;
            public readonly CancellationTokenSource Life = new();
        }

        /// <summary>
        /// 1 つの接続先に張り続ける。60 秒続かなかった接続 (hello の前でも後でも) が MaxFailedConnects 回続けば戻る
        /// (接続先の一覧を取り直す。接続先が止まった・トークンが受け付けられなくなったときに、同じ所へ張り直し続けないため)
        /// </summary>
        async Task ConnectTo(string url, CancellationToken stop)
        {
            using var inner = CancellationTokenSource.CreateLinkedTokenSource(stop);
            // 60 秒続かなかった接続の数 (続いた接続で 0 に戻す)
            var failed = 0;
            Conn? conn = null;
            var time = o.Time ?? TimeProvider.System;
            void End(Conn c)
            {
                c.Ready = false;
                try
                {
                    c.Life.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // もう片付けた
                }
            }
            await SocketLoop.Run(new SocketLoopOptions
            {
                Url = url,
                Status = status,
                Connect = u =>
                {
                    if (++failed > o.MaxFailedConnects)
                    {
                        // 止めてから例外にすると、SocketLoop は張り直さずに戻る
                        inner.Cancel();
                        throw new InvalidOperationException($"{o.MaxFailedConnects} 回続けて接続が続かないので、接続先の一覧を取り直します");
                    }
                    if (conn is not null) End(conn);
                    conn = new Conn();
                    return (o.Connect ?? ((x, h) => new ClientSocket(x, h)))(u, Auth());
                },
                Backoff = o.Backoff ?? new Backoff(5_000, 10 * 60_000),
                IdleMs = null,
                StableMs = StableMs,
                // 止めずに戻るのは接続先の一覧を取り直すとき。そのまま「再接続中」に見せる
                KeepStateOnStop = true,
                Sleep = o.Sleep,
                Log = log,
                Time = o.Time,
                OnOpen = async ws =>
                {
                    var c = conn;
                    if (c is null || c.Life.IsCancellationRequested) return;
                    c.OpenedAt ??= Time.NowMs(time);
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(o.HeartbeatMs), time);
                    try
                    {
                        while (await timer.WaitForNextTickAsync(c.Life.Token))
                        {
                            try
                            {
                                await ws.SendAsync(AxisJson.Heartbeat, c.Life.Token);
                            }
                            catch (Exception e) when (e is not OperationCanceledException)
                            {
                                // 閉じかけの接続。close を受けたら張り直す
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // 切れた
                    }
                },
                OnClose = _ =>
                {
                    if (conn is not { } c) return;
                    if (c.OpenedAt is { } at && Time.NowMs(time) - at >= StableMs) failed = 0;
                    End(c);
                },
                OnMessage = (text, ws) =>
                {
                    if (conn is not { } c) return;
                    // OnOpen は別に走るので、つながった時刻は最初に受けたときにも埋める
                    c.OpenedAt ??= Time.NowMs(time);
                    status.Seen(false);
                    var m = AxisJson.Parse(text);
                    switch (m.Type)
                    {
                        case "hello":
                            c.Ready = true;
                            status.Recovered();
                            return;
                        case "error":
                            // 同時接続の上限 (ほかのソフトが同じアカウントでつないでいる) など。切って、間隔を空けて張り直す。
                            // 訳は張り直す間も残る (SocketLoop は訳を消さず、消すのは次の hello)
                            log($"[axis] サーバーから: {m.Text}");
                            status.Set("retrying", m.Text);
                            _ = ws.CloseAsync();
                            return;
                    }
                    if (!c.Ready || m.Type is "heartbeat" or "other") return;
                    if (m.Type == "jmx")
                    {
                        Jmx(m.Message!, text);
                        return;
                    }
                    if (m.Type == "unknown")
                    {
                        log($"[axis] {m.Why}");
                        var key = $"unknown-{AxisJson.HashKey(text)}";
                        if (ctx.Seen("axis", key)) return;
                        ctx.Emit(new Incoming { Source = "axis", Key = key, Code = "eew", Body = text, Items = [], Error = m.Why });
                        return;
                    }
                    if (ctx.Seen("axis", m.Key!)) return;
                    status.Seen(true);
                    ctx.Emit(new Incoming { Source = "axis", Key = m.Key!, Code = "eew", Body = text, Items = [new EewItem(m.Report!)] });
                },
            }, inner.Token);
            if (conn is not null) End(conn);
        }

        public async Task RunAsync(CancellationToken stop)
        {
            // トークンを替える時期かは、手元の時計で 6 時間ごとに確かめる (API を呼ぶのは時期が来て、1 日に 1 回まで)。
            // DB に書けないなどの失敗でも、受信は止めない
            var refreshing = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        await Refresh(stop);
                    }
                    catch (Exception e)
                    {
                        log($"[axis] トークンを替えるのに失敗しました ({e.Message})");
                    }
                    await wait(RefreshCheckMs, stop);
                }
            }, CancellationToken.None);
            var listBackoff = new Backoff(60_000, 60 * 60_000);
            while (!stop.IsCancellationRequested)
            {
                // 接続先を決める。取れなければ 1 分から倍々 (上限 1 時間)。トークンや契約の問題なら 6 時間待つ
                var s = await List(stop);
                if (stop.IsCancellationRequested) break;
                if (s.Url is null)
                {
                    log($"[axis] {s.Why}");
                    status.Set("retrying", s.Why);
                    await wait(s.Rejected ? RejectedWaitMs : Math.Max(60_000, listBackoff.Next()), stop);
                    continue;
                }
                listBackoff.Reset();
                await ConnectTo(s.Url, stop);
            }
            status.Set("stopped");
            await refreshing;
        }
    }
}
