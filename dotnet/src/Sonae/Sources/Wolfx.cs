using System.Text.Json;
using Sonae.Model;

namespace Sonae.Sources;

public sealed record WolfxOptions
{
    public string Url { get; init; } = "wss://ws-api.wolfx.jp/all_eew";
    public Func<string, ISocket>? Connect { get; init; }
    public Action<string>? Log { get; init; }
    /// <summary>地震情報の一覧の報の時刻 (受けた時刻)。テストで差し替える</summary>
    public Func<string>? Now { get; init; }
    /// <summary>
    /// 地震情報の一覧を問い合わせ直す間隔。Wolfx の文書に回数の目安は無い (同じ接続を使い続け、つなぎ直しを
    /// 繰り返さないことだけが書かれている) ので、heartbeat と同じ 1 分にする。一覧は約 12KB で、1 日 17MB ほど
    /// </summary>
    public double EqlistPollMs { get; init; } = 60_000;
    /// <summary>問い合わせの間を空ける長さ。続けて送ると、Wolfx は最初の 1 つにしか答えない (2026-11-28 に確かめた)</summary>
    public double QueryGapMs { get; init; } = 2_000;
    public Backoff? Backoff { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public TimeProvider? Time { get; init; }
}

/// <summary>
/// Wolfx Open API の WebSocket (wolfx.ts)。気象庁の緊急地震速報 (jma_eew) と、地震情報の一覧 (jma_eqlist、P2P地震情報の予備)、
/// 南海トラフ地震臨時情報など (jma_special_eq、気象庁 XML の予備)、津波の警報・注意報・予報 (jma_tsunami、P2P の 552 の予備) を
/// 1 つの接続で受ける。
///
/// - 接続は 1 本。all_eew は Wolfx のすべての JSON API の配信を流すので、type で使うものだけを採り、ほか (中国の速報など) は捨てる
/// - つながったら query_jmaeqlist・query_jmaspecialeq・query_jmatsunami を送り、いまのものを受ける (切れていた間の分を埋める)。
///   問い合わせは続けて送ると最初の 1 つにしか答えないので、間を 2 秒空ける
/// - つながっている間は、最後に一覧を受けてから 60 秒たつごとに問い合わせ直す (自分から送ってきたら、そこから数え直す)
/// - サーバーは約 1 分ごとに heartbeat を送る。応えて ping を送る (推奨されている)
/// - 原文 (OriginalText) は受けたら捨てる。raw_messages には鍵だけを残す
/// </summary>
public sealed class WolfxSource : ISource
{
    readonly ISourceContext ctx;
    readonly WolfxOptions o;
    readonly StatusTracker status;
    readonly Action<string> log;
    readonly TimeProvider time;
    readonly Func<string> now;

    // 問い合わせの状態。タイマーと受信が別のスレッドで触るので gate で守る
    readonly Lock gate = new();
    ITimer? poll;
    /// <summary>いまつながっている接続。切れたら外す (切れた接続には問い合わせない)</summary>
    ISocket? current;
    /// <summary>切れた接続 (遅れて走った onOpen が拾わないように)</summary>
    ISocket? closed;
    /// <summary>まだ送っていない問い合わせと、次を送れるようになるまでの待ち</summary>
    readonly List<string> queue = [];
    ITimer? wait;
    double lastAskAt = double.NegativeInfinity;

    public WolfxSource(ISourceContext ctx, WolfxOptions? options = null)
    {
        this.ctx = ctx;
        o = options ?? new WolfxOptions();
        time = o.Time ?? TimeProvider.System;
        status = new StatusTracker("wolfx", ctx.OnStatus, new SourceTransport { Kind = "websocket" }, time);
        log = o.Log ?? Console.WriteLine;
        now = o.Now ?? (() => Time.NowIso(time));
    }

    public string Id => "wolfx";
    public SourceStatus Status() => status.Get();

    ITimer After(double ms, Action action) =>
        time.CreateTimer(_ => action(), null, TimeSpan.FromMilliseconds(Math.Max(0, ms)), Timeout.InfiniteTimeSpan);

    /// <summary>送る。失敗はログに出すだけ (閉じかけの接続。close を受けたら止まり、つなぎ直したら onOpen から始め直す)</summary>
    async Task SendQuietly(ISocket ws, string text, string what)
    {
        try
        {
            await ws.SendAsync(text, CancellationToken.None);
        }
        catch (Exception e)
        {
            log($"[wolfx] {what}: {Fetching.Describe(e)}");
        }
    }

    /// <summary>問い合わせを並べ、前の問い合わせから gap 空けて送る。同じものが並んでいれば重ねない</summary>
    void Ask(ISocket ws, string command)
    {
        lock (gate)
        {
            if (ws != current) return;
            if (!queue.Contains(command)) queue.Add(command);
            Pump(ws);
        }
    }

    void Pump(ISocket ws)
    {
        lock (gate)
        {
            if (ws != current || wait is not null) return;
            var left = lastAskAt + o.QueryGapMs - Time.NowMs(time);
            if (left > 0)
            {
                wait = After(left, () =>
                {
                    lock (gate)
                    {
                        wait?.Dispose();
                        wait = null;
                        Pump(ws);
                    }
                });
                return;
            }
            if (queue.Count == 0) return;
            var command = queue[0];
            queue.RemoveAt(0);
            lastAskAt = Time.NowMs(time);
            _ = SendQuietly(ws, command, $"{command} を問い合わせられませんでした");
            if (queue.Count > 0) Pump(ws);
        }
    }

    /// <summary>次の一覧の問い合わせを pollMs 後に置き直す (問い合わせたときと、一覧を受けたとき)</summary>
    void Schedule(ISocket ws)
    {
        lock (gate)
        {
            if (ws != current) return;
            poll?.Dispose();
            poll = After(o.EqlistPollMs, () => Query(ws));
        }
    }

    void Query(ISocket ws)
    {
        lock (gate)
        {
            if (ws != current) return;
            Ask(ws, "query_jmaeqlist");
            Schedule(ws);
        }
    }

    /// <summary>読んだ報のうち、まだ受けていない鍵のものだけを渡す</summary>
    void EmitNew(string code, IEnumerable<WolfxKeyed> list)
    {
        lock (gate)
        {
            foreach (var (key, item) in list)
            {
                if (ctx.Seen("wolfx", key)) continue;
                status.Seen(true);
                ctx.Emit(new Incoming { Source = "wolfx", Key = key, Code = code, Items = [item] });
            }
        }
    }

    void OnOpen(ISocket ws)
    {
        lock (gate)
        {
            if (ws == closed) return;
            current = ws;
            queue.Clear();
            lastAskAt = double.NegativeInfinity;
            Query(ws);
            Ask(ws, "query_jmaspecialeq");
            Ask(ws, "query_jmatsunami");
        }
    }

    /// <summary>切れている間は問い合わせない。つなぎ直したら onOpen から始め直す</summary>
    void OnClose(ISocket ws)
    {
        lock (gate)
        {
            closed = ws;
            current = null;
            poll?.Dispose();
            poll = null;
            wait?.Dispose();
            wait = null;
            queue.Clear();
        }
    }

    void OnMessage(string text, ISocket ws)
    {
        status.Seen(false);
        // 原文 (OriginalText) は読まない (持たずに捨てる)
        using var doc = JsonDocument.Parse(text);
        var value = doc.RootElement;
        switch (JsJson.Text(JsJson.Get(value, "type")))
        {
            case "jma_eqlist":
                // 問い合わせの答えでも、Wolfx が自分から送ってきたものでも、次の問い合わせはここから数える
                Schedule(ws);
                // 一覧は毎回 50 件まるごと来る。中身の変わった行だけが新しい鍵になる
                EmitNew("jma_eqlist", WolfxJson.ParseEqlist(value, now()));
                return;
            case "jma_tsunami":
                // Wolfx は信頼期限を延ばすたびに (約 1 分ごと) 同じ報を送ってくる。報と予報区の中身が同じなら鍵も同じ
                EmitNew("jma_tsunami", WolfxJson.ParseTsunami(value));
                return;
            case "jma_special_eq":
                // 南海トラフ地震臨時情報など。電文の種別ごとの最新の報がまとめて来る
                EmitNew("jma_special_eq", WolfxJson.ParseSpecialEq(value));
                return;
        }
        var m = WolfxJson.Parse(value);
        if (m.Type == "heartbeat")
        {
            _ = SendQuietly(ws, "ping", "受けたものを扱えませんでした");
            return;
        }
        if (m is { Type: "eew", Report: { } report, Key: { } key })
            EmitNew("jma_eew", [new WolfxKeyed(key, new EewItem(report))]);
    }

    public Task RunAsync(CancellationToken stop) => SocketLoop.Run(new SocketLoopOptions
    {
        Url = o.Url,
        Status = status,
        Connect = o.Connect,
        Backoff = o.Backoff,
        Sleep = o.Sleep,
        Log = log,
        Time = o.Time,
        OnOpen = ws =>
        {
            OnOpen(ws);
            return Task.CompletedTask;
        },
        OnClose = OnClose,
        OnMessage = OnMessage,
    }, stop);
}
