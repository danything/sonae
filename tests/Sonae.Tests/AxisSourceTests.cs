using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>AXIS の情報源 (トークン・接続・気象庁のフィードと同じ電文)</summary>
[TestClass]
public sealed class AxisSourceTests
{
    public TestContext TestContext { get; set; } = null!;

    internal sealed class FakeSocket : ISocket
    {
        readonly Channel<string?> inbox = Channel.CreateUnbounded<string?>();
        readonly List<string> sent = [];
        public volatile bool Closed;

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
            lock (sent) sent.Add(text);
            return Task.CompletedTask;
        }

        public async Task<string?> ReceiveAsync(CancellationToken stop) => await inbox.Reader.ReadAsync(stop);

        public void Fire(string text) => inbox.Writer.TryWrite(text);

        /// <summary>まだ読まれていない数</summary>
        public int Pending => inbox.Reader.Count;

        public Task CloseAsync()
        {
            Closed = true;
            inbox.Writer.TryWrite(null);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    internal sealed class Context(Store? store = null) : ISourceContext
    {
        readonly HashSet<string> seen = [];
        readonly List<Incoming> got = [];
        public List<SonaeEvent> Events { get; } = [];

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
                if (store is not null) Events.AddRange(store.Ingest(m));
                else seen.Add($"{m.Source}\n{m.Key}");
            }
        }

        public bool Seen(string source, string key)
        {
            lock (got) return store?.Seen(source, key) ?? seen.Contains($"{source}\n{key}");
        }
    }

    internal sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        readonly List<(string Url, string? Auth)> calls = [];

        public (string Url, string? Auth)[] Calls
        {
            get
            {
                lock (calls) return [.. calls];
            }
        }

        public void Clear()
        {
            lock (calls) calls.Clear();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var auth = request.Headers.NonValidated.TryGetValues("authorization", out var a) ? string.Join(",", a) : null;
            lock (calls) calls.Add((request.RequestUri!.ToString(), auth));
            return Task.FromResult(respond(request));
        }
    }

    static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    static HttpResponseMessage Status(int code) => new((HttpStatusCode)code) { Content = new StringContent("") };
    const string OneServer = """{"status":"return available servers list","servers":["wss://ws.example.jp"]}""";

    /// <summary>有効期限 (秒) を持つ作り物の JWT。署名は確かめないので中身は何でもよい</summary>
    static string Jwt(double expSec, string name = "someone")
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{B64("""{"alg":"HS256","typ":"JWT"}""")}.{B64($$"""{"exp":{{expSec.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}},"user":"{{name}}"}""")}.c2ln";
    }

    static double NowSec => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    static double Ms(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    /// <summary>止めるまで待つ sleep (張り直しと、トークンを替えるかを次に確かめるまでの待ちを、試験の間は進めない)</summary>
    static Task UntilStop(double ms, CancellationToken stop) => Fetching.Sleep(1e9, stop);

    async Task Until(Func<bool> ok, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!ok())
        {
            if (sw.ElapsedMilliseconds > 5_000) Assert.Fail($"待ちきれませんでした: {what}");
            await Task.Delay(5, TestContext.CancellationToken);
        }
    }

    sealed class MemoryTokens : IAxisTokenStore
    {
        public string? Saved;
        public double? At;
        public Action<double>? OnMark;
        public string? Token() => Saved;
        public void SaveToken(string token) => Saved = token;
        public double? RefreshedAt() => At;

        public void MarkRefresh(double at)
        {
            if (OnMark is not null) OnMark(at);
            else At = at;
        }
    }

    [TestMethod]
    public void トークンの有効期限_替える時期_使うほう_接続先はgoldenと同じ()
    {
        var tokens = Golden.Expected("axis", "token/expiry")!["in"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        static JsonNode? Num(double? v) => v is { } x ? JsonValue.Create(x) : null;
        Assert.IsNull(Golden.Diff(Golden.Expected("axis", "token/expiry")!["out"], new JsonArray([.. tokens.Select(t => Num(Axis.TokenExpiry(t)))]), "$"));
        var nows = Golden.Expected("axis", "token/due")!["in"]!["nows"]!.AsArray().Select(n => n!.GetValue<double>()).ToList();
        var due = new JsonArray([.. tokens.Select(t => (JsonNode)new JsonArray([.. nows.Select(n => (JsonNode)JsonValue.Create(Axis.RefreshDue(t, n)))]))]);
        Assert.IsNull(Golden.Diff(Golden.Expected("axis", "token/due")!["out"], due, "$"));
        var pick = new JsonArray([.. tokens.Select(a => (JsonNode)new JsonArray([.. tokens.Select(b => (JsonNode)JsonValue.Create(Axis.PickToken(a, b))), JsonValue.Create(Axis.PickToken(a, null))]))]);
        Assert.IsNull(Golden.Diff(Golden.Expected("axis", "token/pick")!["out"], pick, "$"));
        var servers = Golden.Expected("axis", "socket-url")!["in"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.IsNull(Golden.Diff(Golden.Expected("axis", "socket-url")!["out"], new JsonArray([.. servers.Select(s => (JsonNode?)JsonValue.Create(Axis.SocketUrl(s)))]), "$"));
    }

    [TestMethod]
    public void 替えに行くのは有効期限まで7日を切ってから_期限が読めなければ日本時間の月末で決める()
    {
        var now = Ms("2026-11-20T00:00:00Z");
        Assert.AreEqual(1_800_000_000_000d, Axis.TokenExpiry(Jwt(1_800_000_000)));
        Assert.IsNull(Axis.TokenExpiry("abc"));
        Assert.IsNull(Axis.TokenExpiry("a.!!!.c"));
        Assert.IsFalse(Axis.RefreshDue(Jwt((now + 10 * 86_400_000) / 1000), now));
        Assert.IsTrue(Axis.RefreshDue(Jwt((now + 6 * 86_400_000) / 1000), now));
        // 11/20 は月末まで 10 日。11/25 10:00 (日本時間) は 7 日を切っている。日本時間の 12/1 0:30 は、もう 12 月
        Assert.IsFalse(Axis.RefreshDue("x", now));
        Assert.IsTrue(Axis.RefreshDue("x", Ms("2026-11-25T01:00:00Z")));
        Assert.IsFalse(Axis.RefreshDue("x", Ms("2026-11-30T15:30:00Z")));
        var old = Jwt(1_700_000_000);
        var late = Jwt(1_800_000_000);
        Assert.AreEqual(late, Axis.PickToken(old, late));
        Assert.AreEqual(late, Axis.PickToken(late, old));
        Assert.AreEqual(late, Axis.PickToken("unreadable", late));
        Assert.AreEqual(late, Axis.PickToken(late, "unreadable"));
        Assert.IsNull(Axis.TokenFrom(" \u3000"));
        Assert.AreEqual("t", Axis.TokenFrom(" t\n"));
    }

    [TestMethod]
    public void トークンが空なら作らない()
    {
        var called = 0;
        var h = new Handler(_ =>
        {
            called++;
            return Json("{}");
        });
        Assert.IsNull(Axis.Source(new Context(), "", null, new AxisOptions { Http = new HttpClient(h) }));
        Assert.IsNull(Axis.Source(new Context(), null));
        Assert.AreEqual(0, called);
    }

    [TestMethod]
    public async Task 接続先の一覧を取りヘッダーでトークンを送ってつなぐ_helloの後から読みhbを送る_トークンはログに出さない()
    {
        var ctx = new Context();
        var token = Jwt(NowSec + 20 * 86_400);
        var logs = new List<string>();
        var h = new Handler(r => r.RequestUri!.ToString() == Axis.ServerList ? Json(OneServer) : Status(500));
        FakeSocket? socket = null;
        (string Url, IReadOnlyDictionary<string, string> Headers)? opened = null;
        using var cts = new CancellationTokenSource();
        var src = Axis.Source(ctx, token, new MemoryTokens(), new AxisOptions
        {
            Http = new HttpClient(h),
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
            Sleep = UntilStop,
            HeartbeatMs = 10,
            Connect = (url, headers) =>
            {
                opened = (url, headers);
                return socket = new FakeSocket();
            },
        });
        Assert.IsNotNull(src);
        var run = src.RunAsync(cts.Token);
        await Until(() => socket is not null, "つなぐ");
        Assert.AreEqual((Axis.ServerList, $"Bearer {token}"), h.Calls[0]);
        // 有効期限が先なので、トークンを替えに行かない
        Assert.DoesNotContain(Axis.TokenRefresh, h.Calls.Select(c => c.Url).ToList());
        Assert.AreEqual("wss://ws.example.jp/socket", opened!.Value.Url);
        Assert.AreEqual($"Bearer {token}", opened.Value.Headers["authorization"]);
        // hello の前の JSON は読まない
        var forecast = Golden.Fixture("axis/made-forecast.json");
        socket!.Fire(forecast);
        socket.Fire("hello");
        socket.Fire(forecast);
        socket.Fire(forecast);
        socket.Fire("""{"channel":"jmx-seismology","message":{}}""");
        socket.Fire("""{"channel":"eew","message":{"Title":"緊急地震速報（予報）"}}""");
        await Until(() => ctx.Got.Length >= 2, "受ける");
        var got = ctx.Got;
        Assert.AreEqual("axis", got[0].Source);
        Assert.AreEqual("20261130100010-forecast-4", got[0].Key);
        Assert.AreEqual("eew", got[0].Code);
        Assert.Contains("千葉県北西部", got[0].Body!);
        Assert.IsNotNull(src.Status().LastMessageAt);
        // 形の違う速報は、訳を付けて原文を残す
        Assert.IsEmpty(got[1].Items);
        Assert.Contains("形が違います", got[1].Error!);
        Assert.StartsWith("unknown-", got[1].Key);
        await Until(() => socket.Sent.Length > 0, "hb を送る");
        Assert.AreSequenceEqual(["hb"], socket.Sent.Distinct().ToList());
        await cts.CancelAsync();
        await run;
        Assert.HasCount(2, ctx.Got);
        lock (logs) Assert.DoesNotContain(token, string.Join("\n", logs));
        Assert.DoesNotContain(token, global::Sonae.Model.Json.Write(src.Status()));
        Assert.AreEqual("stopped", src.Status().State);
    }

    [TestMethod]
    public async Task 同時接続の上限を超えたメッセージを受けたら切って状態に出す()
    {
        var sockets = new List<FakeSocket>();
        using var cts = new CancellationTokenSource();
        var src = Axis.Source(new Context(), Jwt(NowSec + 20 * 86_400), null, new AxisOptions
        {
            Http = new HttpClient(new Handler(_ => Json(OneServer))),
            Log = _ => { },
            Sleep = UntilStop,
            Connect = (_, _) =>
            {
                var s = new FakeSocket();
                lock (sockets) sockets.Add(s);
                return s;
            },
        });
        Assert.IsNotNull(src);
        var run = src.RunAsync(cts.Token);
        await Until(() => sockets.Count == 1, "つなぐ");
        sockets[0].Fire("error: Connection limit exceeded. max=2");
        await Until(() => sockets[0].Closed && src.Status().State == "retrying", "切る");
        Assert.Contains("Connection limit exceeded", src.Status().LastError!);
        // 張り直しは待ちの後 (試験の sleep は止めるまで進まない)
        await Task.Delay(50, TestContext.CancellationToken);
        Assert.HasCount(1, sockets);
        await cts.CancelAsync();
        await run;
    }

    [TestMethod]
    public async Task 続かない接続が続いたら接続先の一覧を取り直す_その間は停止にしない()
    {
        var lists = 0;
        var h = new Handler(r =>
        {
            if (r.RequestUri!.ToString() != Axis.ServerList) return Status(500);
            // 2 回目はトークンが受け付けられない (期限切れなど)
            return Interlocked.Increment(ref lists) == 1 ? Json("""{"servers":["wss://ws.example.jp"]}""") : Status(401);
        });
        var sockets = 0;
        var states = new List<string>();
        using var cts = new CancellationTokenSource();
        var src = Axis.Source(new Context(), Jwt(NowSec + 20 * 86_400), null, new AxisOptions
        {
            Http = new HttpClient(h),
            Log = _ => { },
            OnStatus = s =>
            {
                lock (states) states.Add(s.State);
            },
            // 張り直しの短い待ちはすぐ進め、長い待ち (一覧を取り直すまでと、トークンを替えるかを次に確かめるまで) は止めるまで待つ
            Sleep = (ms, stop) => ms < 60_000 ? Task.CompletedTask : UntilStop(ms, stop),
            Backoff = new Backoff(1, 1),
            MaxFailedConnects = 2,
            Connect = (_, _) =>
            {
                var n = Interlocked.Increment(ref sockets);
                var s = new FakeSocket();
                // つながってすぐ切れる (1 本目は hello の後、2 本目は hello の前に)
                if (n == 1) s.Fire("hello");
                _ = s.CloseAsync();
                return s;
            },
        });
        Assert.IsNotNull(src);
        var run = src.RunAsync(cts.Token);
        await Until(() => Volatile.Read(ref lists) == 2 && src.Status().LastError?.Contains("トークンが受け付けられません", StringComparison.Ordinal) == true, "一覧を取り直す");
        Assert.AreEqual(2, Volatile.Read(ref sockets));
        lock (states) Assert.DoesNotContain("stopped", states);
        await cts.CancelAsync();
        await run;
    }

    [TestMethod]
    public async Task 続かない接続の間隔は_接続先の一覧を取り直しても延び続ける()
    {
        var most = 0.0;
        using var cts = new CancellationTokenSource();
        var h = new Handler(_ => Json(OneServer));
        var src = Axis.Source(new Context(), Jwt(NowSec + 20 * 86_400), null, new AxisOptions
        {
            Http = new HttpClient(h),
            Log = _ => { },
            // トークンを替えるかを確かめる 6 時間のほかは、すぐ進める
            Sleep = (ms, stop) =>
            {
                if (ms > 10 * 60_000) return UntilStop(ms, stop);
                if (ms > most) most = ms;
                if (ms > 80_000) cts.Cancel();
                return Task.Delay(1, CancellationToken.None);
            },
            Connect = (_, _) =>
            {
                var s = new FakeSocket();
                _ = s.CloseAsync();
                return s;
            },
        });
        _ = src!.RunAsync(cts.Token);
        // 5 回ごとに 5 秒へ戻ると、80 秒を超えない
        await Until(() => Volatile.Read(ref most) > 80_000, "間隔が延びる");
    }

    [TestMethod]
    public async Task こちらから閉じたら_相手が閉じなくても受けるのをやめる()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.UseWebSockets();
        app.Run(async http =>
        {
            using var ws = await http.WebSockets.AcceptWebSocketAsync();
            await Task.Delay(Timeout.Infinite, http.RequestAborted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        });
        await app.StartAsync(TestContext.CancellationToken);
        await using var s = new ClientSocket(app.Urls.First().Replace("http", "ws", StringComparison.Ordinal));
        await s.ConnectAsync(TestContext.CancellationToken);
        var receive = s.ReceiveAsync(TestContext.CancellationToken);
        await s.CloseAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => receive.WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task トークンを替える所でDBに書けなくても受信は止めない()
    {
        var store = new MemoryTokens { OnMark = _ => throw new InvalidOperationException("database is locked") };
        var logs = new List<string>();
        var sockets = 0;
        using var cts = new CancellationTokenSource();
        var src = Axis.Source(new Context(), Jwt(Ms("2026-11-30T15:00:00Z") / 1000), store, new AxisOptions
        {
            Http = new HttpClient(new Handler(_ => Json(OneServer))),
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
            Now = () => Ms("2026-11-27T00:00:00Z"),
            Sleep = UntilStop,
            Connect = (_, _) =>
            {
                Interlocked.Increment(ref sockets);
                return new FakeSocket();
            },
        });
        Assert.IsNotNull(src);
        var run = src.RunAsync(cts.Token);
        await Until(() => Volatile.Read(ref sockets) == 1, "つなぐ");
        await Until(() =>
        {
            lock (logs) return string.Join("\n", logs).Contains("database is locked", StringComparison.Ordinal);
        }, "ログ");
        await cts.CancelAsync();
        await run;
    }

    [TestMethod]
    public async Task トークンが受け付けられなければつながずに6時間待つ()
    {
        var waits = new List<double>();
        var connected = 0;
        using var cts = new CancellationTokenSource();
        var src = Axis.Source(new Context(), Jwt(NowSec + 20 * 86_400), null, new AxisOptions
        {
            Http = new HttpClient(new Handler(_ => Status(401))),
            Log = _ => { },
            Sleep = (ms, stop) =>
            {
                lock (waits) waits.Add(ms);
                return UntilStop(ms, stop);
            },
            Connect = (_, _) =>
            {
                connected++;
                return new FakeSocket();
            },
        });
        Assert.IsNotNull(src);
        var run = src.RunAsync(cts.Token);
        await Until(() =>
        {
            lock (waits) return waits.Contains(6 * 60 * 60_000) && src.Status().State == "retrying";
        }, "6 時間待つ");
        Assert.AreEqual(0, connected);
        Assert.Contains("トークンが受け付けられません", src.Status().LastError!);
        await cts.CancelAsync();
        await run;
    }

    [TestMethod]
    public async Task 月末が近ければトークンを替えて覚え_起こし直した後も使う_替えに行くのは1日に1回まで()
    {
        var now = Ms("2026-11-27T00:00:00Z");
        var old = Jwt(Ms("2026-11-30T15:00:00Z") / 1000, "old");
        var fresh = Jwt(Ms("2026-12-31T15:00:00Z") / 1000, "new");
        var h = new Handler(r => r.RequestUri!.ToString() == Axis.TokenRefresh
            ? Json($$"""{"status":"generate a new token","token":"{{fresh}}"}""")
            : Status(503));
        var store = new MemoryTokens();
        var logs = new List<string>();

        async Task Once(double at, Func<bool> done)
        {
            using var cts = new CancellationTokenSource();
            var src = Axis.Source(new Context(), old, store, new AxisOptions
            {
                Http = new HttpClient(h),
                Log = m =>
                {
                    lock (logs) logs.Add(m);
                },
                Now = () => at,
                Sleep = UntilStop,
                Connect = (_, _) => new FakeSocket(),
            });
            Assert.IsNotNull(src);
            var run = src.RunAsync(cts.Token);
            await Until(done, "取る");
            await Task.Delay(30, TestContext.CancellationToken);
            await cts.CancelAsync();
            await run;
        }

        await Once(now, () => store.Saved is not null && h.Calls.Any(c => c.Url == Axis.ServerList));
        Assert.AreSequenceEqual([(Axis.TokenRefresh, (string?)$"Bearer {old}")], h.Calls.Where(c => c.Url == Axis.TokenRefresh).ToList());
        Assert.AreEqual(fresh, store.Saved);
        Assert.AreEqual(now, store.At);
        lock (logs) Assert.DoesNotContain(fresh, string.Join("\n", logs));

        // 起こし直しても、覚えた新しいトークン (期限は翌月末) を使い、替えに行かない
        h.Clear();
        await Once(now + 60_000, () => h.Calls.Length > 0);
        Assert.DoesNotContain(Axis.TokenRefresh, h.Calls.Select(c => c.Url).ToList());
        Assert.AreEqual($"Bearer {fresh}", h.Calls[0].Auth);

        // 古いトークンのままでも、前に替えに行ってから 1 日たつまでは呼ばない
        h.Clear();
        store.Saved = null;
        await Once(now + 60 * 60_000, () => h.Calls.Length > 0);
        Assert.DoesNotContain(Axis.TokenRefresh, h.Calls.Select(c => c.Url).ToList());
    }

    [TestMethod]
    public void 覚えたトークンはDBのsettingsに置く()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sonae-axis-{Guid.NewGuid():N}");
        try
        {
            using var db = new Database(new Settings { DataDir = dir });
            var s = new DbAxisTokenStore(db);
            Assert.IsNull(s.Token());
            Assert.IsNull(s.RefreshedAt());
            s.SaveToken("a\"b");
            s.MarkRefresh(1_800_000_000_000);
            Assert.AreEqual("a\"b", s.Token());
            Assert.AreEqual(1_800_000_000_000d, s.RefreshedAt());
            Assert.AreEqual("axis", db.Use(c => Sql.Text(c, "SELECT updated_by FROM settings WHERE key = 'axis-token'")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
