using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>P2P地震情報と Wolfx の WebSocket のループ</summary>
[TestClass]
public sealed class P2pWolfxSourceTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>偽の WebSocket。Fire で 1 通届け、Close で相手から切る</summary>
    sealed class FakeSocket : ISocket
    {
        readonly Channel<string?> inbox = Channel.CreateUnbounded<string?>();
        readonly List<string> sent = [];
        public Func<string, Task>? OnSend;
        public bool Closed;

        public string[] Sent
        {
            get
            {
                lock (sent) return [.. sent];
            }
        }

        public Task ConnectAsync(CancellationToken stop) => Task.CompletedTask;

        public Task SendAsync(string text, CancellationToken stop)
        {
            if (OnSend is not null) return OnSend(text);
            lock (sent) sent.Add(text);
            return Task.CompletedTask;
        }

        public async Task<string?> ReceiveAsync(CancellationToken stop) => await inbox.Reader.ReadAsync(stop);

        public void Fire(string text) => inbox.Writer.TryWrite(text);

        public void Close() => inbox.Writer.TryWrite(null);

        public Task CloseAsync()
        {
            Closed = true;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    sealed class Context : ISourceContext
    {
        readonly HashSet<string> seen = [];
        readonly List<Incoming> got = [];

        public Incoming[] Got
        {
            get
            {
                lock (got) return [.. got];
            }
        }

        public void Emit(Incoming m)
        {
            lock (got)
            {
                got.Add(m);
                seen.Add($"{m.Source}:{m.Key}");
            }
        }

        public bool Seen(string source, string key)
        {
            lock (got) return seen.Contains($"{source}:{key}");
        }
    }

    sealed class History(string body) : HttpMessageHandler
    {
        public string? Url;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    /// <summary>条件が整うまで待つ (5 秒で諦める)</summary>
    async Task Until(Func<bool> ok, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!ok())
        {
            if (sw.ElapsedMilliseconds > 5_000) Assert.Fail($"待ちきれませんでした: {what}");
            await Task.Delay(5, TestContext.CancellationToken);
        }
    }

    Task Wait(int ms) => Task.Delay(ms, TestContext.CancellationToken);

    /// <summary>張り直しは止めるまで待つ (最初の接続だけを見る)</summary>
    static Task Never(double ms, CancellationToken stop) => Fetching.Sleep(1e9, stop);

    static string Fixture(string path) => Golden.Fixture(path);

    static string With(string path, Action<JsonObject> change)
    {
        var o = JsonNode.Parse(Fixture(path))!.AsObject();
        change(o);
        return o.ToJsonString();
    }

    [TestMethod]
    public async Task P2P_つながったらhistoryで埋め同じidは一度だけ渡す()
    {
        var ctx = new Context();
        var history = new JsonArray(
            JsonNode.Parse(With("p2p/spec-556.json", o =>
            {
                o["id"] = "b";
                o["time"] = "2022/08/11 00:53:25.000";
            })),
            JsonNode.Parse(With("p2p/spec-551.json", o => o["id"] = "a")),
            new JsonObject { ["id"] = "z", ["code"] = 555, ["areas"] = new JsonArray() });
        var handler = new History(history.ToJsonString());
        FakeSocket? socket = null;
        var src = new P2pSource(ctx, new P2pOptions
        {
            Url = "wss://example.invalid/ws",
            HistoryUrl = "https://example.invalid/history",
            Http = new HttpClient(handler),
            Log = _ => { },
            Sleep = Never,
            Connect = _ => socket = new FakeSocket(),
        });
        using var stop = new CancellationTokenSource();
        var run = src.RunAsync(stop.Token);
        await Until(() => ctx.Got.Length == 2, "history の 2 件");
        Assert.AreEqual("https://example.invalid/history?codes=551&codes=552&codes=556&limit=30", handler.Url);
        Assert.AreSequenceEqual(new[] { "a", "b" }, ctx.Got.Select(m => m.Key).ToArray());
        Assert.AreEqual("551", ctx.Got[0].Code);
        Assert.IsNotNull(ctx.Got[0].Body);
        Assert.Contains("\"id\":\"a\"", ctx.Got[0].Body!);
        socket!.Fire(history[0]!.ToJsonString());
        socket.Fire(With("p2p/spec-552.json", o => o["id"] = "c"));
        await Until(() => ctx.Got.Length >= 3, "c");
        await Wait(30);
        Assert.AreSequenceEqual(new[] { "a", "b", "c" }, ctx.Got.Select(m => m.Key).ToArray());
        Assert.IsNotNull(src.Status().Transport);
        Assert.AreEqual("websocket", src.Status().Transport!.Kind);
        await stop.CancelAsync();
        await run;
        Assert.AreEqual("stopped", src.Status().State);
    }

    [TestMethod]
    public async Task P2P_断られ続けたら短い間隔で繰り返さず間を延ばす()
    {
        var waits = new List<double>();
        using var stop = new CancellationTokenSource();
        var src = new P2pSource(new Context(), new P2pOptions
        {
            Log = _ => { },
            Connect = _ => throw new InvalidOperationException("429"),
            Backoff = new Backoff(max: 300_000, random: () => 0, spread: 0.5),
            Sleep = (ms, _) =>
            {
                waits.Add(ms);
                return waits.Count == 11 ? stop.CancelAsync() : Task.CompletedTask;
            },
        });
        await src.RunAsync(stop.Token);
        Assert.AreSequenceEqual(new double[] { 500, 1_000, 2_000, 4_000, 8_000, 16_000, 32_000, 64_000, 128_000, 150_000, 150_000 }, waits);
    }

    [TestMethod]
    public async Task Wolfx_heartbeatにはpingを返し原文は渡さない()
    {
        var ctx = new Context();
        FakeSocket? socket = null;
        var src = new WolfxSource(ctx, new WolfxOptions { Log = _ => { }, Sleep = Never, Connect = _ => socket = new FakeSocket() });
        using var stop = new CancellationTokenSource();
        var run = src.RunAsync(stop.Token);
        await Until(() => socket?.Sent.Length == 1, "最初の問い合わせ");
        socket!.Fire(Fixture("wolfx/made-heartbeat.json"));
        await Until(() => socket.Sent.Length == 2, "ping");
        // 続けて送ると最初の 1 つにしか答えないので、ほかの問い合わせはまだ (2 秒空ける)
        Assert.AreSequenceEqual(new[] { "query_jmaeqlist", "ping" }, socket.Sent);
        socket.Fire(Fixture("wolfx/made-warning.json"));
        socket.Fire(Fixture("wolfx/made-warning.json"));
        await Until(() => ctx.Got.Length >= 1, "速報");
        await Wait(30);
        Assert.HasCount(1, ctx.Got);
        Assert.IsNull(ctx.Got[0].Body);
        Assert.AreEqual("jma_eew", ctx.Got[0].Code);
        Assert.DoesNotContain("OriginalText", NormalizedJson.Of(ctx.Got[0].Items));
        Assert.IsNotNull(src.Status().LastMessageAt);
        await stop.CancelAsync();
        await run;
    }

    [TestMethod]
    public async Task Wolfx_同じ接続で地震情報の一覧を問い合わせ中身の変わった行だけを渡すほかの速報は捨てる()
    {
        var ctx = new Context();
        var sockets = new List<FakeSocket>();
        string? url = null;
        var src = new WolfxSource(ctx, new WolfxOptions
        {
            Log = _ => { },
            Sleep = Never,
            Now = () => "2008-06-14T08:55:00.000Z",
            Connect = u =>
            {
                url = u;
                var s = new FakeSocket();
                lock (sockets) sockets.Add(s);
                return s;
            },
        });
        using var stop = new CancellationTokenSource();
        var run = src.RunAsync(stop.Token);
        await Until(() => sockets.Count == 1 && sockets[0].Sent.Length == 1, "最初の問い合わせ");
        Assert.AreEqual("wss://ws-api.wolfx.jp/all_eew", url);
        Assert.AreSequenceEqual(new[] { "query_jmaeqlist" }, sockets[0].Sent);
        var list = Fixture("wolfx/made-eqlist.json");
        sockets[0].Fire(list);
        await Until(() => ctx.Got.Length == 2, "一覧の 2 件");
        Assert.AreSequenceEqual(new[] { "jma_eqlist", "jma_eqlist" }, ctx.Got.Select(m => m.Code).ToArray());
        Assert.IsTrue(ctx.Got.All(m => m.Body is null));
        // 一覧はまるごと来る。同じ中身の行は渡さない
        sockets[0].Fire(list);
        // 続報で 1 行だけ変わった
        sockets[0].Fire(With("wolfx/made-eqlist.json", o => o["No1"]!["magnitude"] = "7.2"));
        // all_eew にはほかの国の速報も流れる
        sockets[0].Fire("""{"type":"cenc_eew","ID":1}""");
        await Until(() => ctx.Got.Length >= 3, "続報");
        await Wait(30);
        Assert.HasCount(3, ctx.Got);
        var q = (QuakeItem)ctx.Got[2].Items[0];
        Assert.IsNotNull(q.Report.Magnitude);
        Assert.AreEqual(7.2, q.Report.Magnitude.Value.Value);
        await stop.CancelAsync();
        await run;
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task Wolfx_つながっている間は一覧を定期に問い合わせ受けたら数え直し切れたら止める()
    {
        var ctx = new Context();
        FakeSocket? socket = null;
        var src = new WolfxSource(ctx, new WolfxOptions
        {
            Log = _ => { },
            Sleep = Never,
            EqlistPollMs = 400,
            QueryGapMs = 0,
            Connect = _ => socket ??= new FakeSocket(),
        });
        using var stop = new CancellationTokenSource();
        var run = src.RunAsync(stop.Token);
        int Queries() => socket?.Sent.Count(x => x == "query_jmaeqlist") ?? 0;
        await Until(() => Queries() == 1, "1 回目");
        await Until(() => Queries() == 2, "2 回目 (400ms 後)");
        await Wait(200);
        // Wolfx が一覧を自分から送ってきたら、次の問い合わせはそこから数える (すぐには重ねない)
        var list = Fixture("wolfx/made-eqlist.json");
        socket!.Fire(list);
        await Until(() => ctx.Got.Length == 2, "一覧");
        await Wait(300);
        Assert.AreEqual(2, Queries());
        await Until(() => Queries() == 3, "3 回目");
        // 答えが前と同じ一覧なら何も渡さない
        socket.Fire(list);
        await Wait(30);
        Assert.HasCount(2, ctx.Got);
        // 切れている間は問い合わせない
        socket.Close();
        await Until(() => src.Status().State == "retrying", "切れた");
        var before = socket.Sent.Length;
        await Wait(600);
        Assert.HasCount(before, socket.Sent);
        await stop.CancelAsync();
        await run;
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task Wolfx_問い合わせは間を空けて送り南海トラフ地震臨時情報などはまだ受けていない報だけを渡す()
    {
        var ctx = new Context();
        FakeSocket? socket = null;
        var src = new WolfxSource(ctx, new WolfxOptions { Log = _ => { }, Sleep = Never, QueryGapMs = 300, Connect = _ => socket = new FakeSocket() });
        using var stop = new CancellationTokenSource();
        var run = src.RunAsync(stop.Token);
        await Until(() => socket?.Sent.Length == 1, "最初の問い合わせ");
        // 続けて送ると Wolfx は最初の 1 つにしか答えないので、2 つ目は間を空ける
        await Wait(100);
        Assert.AreSequenceEqual(new[] { "query_jmaeqlist" }, socket!.Sent);
        await Until(() => socket.Sent.Length == 2, "2 つ目");
        Assert.AreSequenceEqual(new[] { "query_jmaeqlist", "query_jmaspecialeq" }, socket.Sent);
        var special = Fixture("wolfx/made-special-eq.json");
        socket.Fire(special);
        // 同じ報がまた来ても渡さない
        socket.Fire(special);
        await Until(() => ctx.Got.Length >= 2, "お知らせ");
        await Wait(30);
        Assert.AreSequenceEqual(new[] { "jma_special_eq", "jma_special_eq" }, ctx.Got.Select(m => m.Code).ToArray());
        var a = (AdvisoryItem)ctx.Got[0].Items[0];
        Assert.AreEqual("VYSE50", a.Advisory.Code);
        Assert.AreEqual("wolfx", a.Advisory.Source);

        // 3 つ目の問い合わせは津波。Wolfx は信頼期限を延ばすたびに同じ報を送ってくるが、渡すのは 1 度だけ
        await Until(() => socket.Sent.Length == 3, "3 つ目");
        Assert.AreSequenceEqual(new[] { "query_jmaeqlist", "query_jmaspecialeq", "query_jmatsunami" }, socket.Sent);
        socket.Fire(Fixture("wolfx/made-tsunami.json"));
        socket.Fire(With("wolfx/made-tsunami.json", o =>
        {
            o["validUntil"] = "2011-03-11T05:52:29.000Z";
            o["md5"] = "next";
        }));
        await Until(() => ctx.Got.Length >= 3, "津波");
        await Wait(30);
        Assert.AreSequenceEqual(new[] { "jma_special_eq", "jma_special_eq", "jma_tsunami" }, ctx.Got.Select(m => m.Code).ToArray());
        await stop.CancelAsync();
        await run;
    }

    [TestMethod]
    public async Task Wolfx_閉じかけの接続で送信が例外を投げても止まらず次の問い合わせを続ける()
    {
        var ctx = new Context();
        var logs = new List<string>();
        var tries = 0;
        FakeSocket? socket = null;
        var src = new WolfxSource(ctx, new WolfxOptions
        {
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
            Sleep = Never,
            EqlistPollMs = 20,
            QueryGapMs = 0,
            Connect = _ => socket = new FakeSocket
            {
                OnSend = _ =>
                {
                    Interlocked.Increment(ref tries);
                    throw new InvalidOperationException("closing");
                },
            },
        });
        using var stop = new CancellationTokenSource();
        var run = src.RunAsync(stop.Token);
        await Until(() => Volatile.Read(ref tries) >= 2, "2 回送ろうとする");
        lock (logs) Assert.Contains(m => m.Contains("問い合わせられませんでした", StringComparison.Ordinal), logs);
        Assert.AreEqual("connected", src.Status().State);
        Assert.IsFalse(socket!.Closed);
        await stop.CancelAsync();
        await run;
    }
}
