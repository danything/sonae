using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>TREM-RTS・SeisJS と観測点のいまの揺れ (tests/trem.test.ts・tests/seisjs.test.ts の意図)</summary>
[TestClass]
public sealed class RtsTests
{
    public TestContext TestContext { get; set; } = null!;

    // 文書 (https://exptech.dev/docs/api/stream/station/) の項目の並びで作った観測点の表
    const string Csv = """
        loc_code,id,lat,lon,floor,code,net,time,work
        1,125313C,23.3188,121.4564,2,962,3,2026-02-16,1
        2,1255670,24.1000,120.6000,1,401,3,2026-02-16,1
        ,11DFDBC,22.6000,120.3000,1,800,4,2026-02-16,0
        3,BAD,x,121,1,1,3,2026-02-16,1
        """;

    /// <summary>文書の例と同じ形式のスナップショットを、配信と同じ base64(gzip(JSON)) にする</summary>
    static string Snapshot(string stations)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(Encoding.UTF8.GetBytes($$"""{"source":"core-tnn1","ts":1790619680000,"stations":{{stations}},"eq":[]}"""));
        return Convert.ToBase64String(ms.ToArray());
    }

    static string Gz(string text)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true)) gz.Write(Encoding.UTF8.GetBytes(text));
        return Convert.ToBase64String(ms.ToArray());
    }

    async Task Until(Func<bool> ok, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!ok())
        {
            if (sw.ElapsedMilliseconds > 5_000) Assert.Fail($"待ちきれませんでした: {what}");
            await Task.Delay(5, TestContext.CancellationToken);
        }
    }

    static string Points(RtsFrame? f) => f is null ? "null" : JsonSerializer.Serialize(f.Points);

    static string Stations(RtsBoard b) => JsonSerializer.Serialize(b.Stations().Stations);

    [TestMethod]
    public void 観測点の表は使っている観測点の位置だけ()
    {
        var m = TremSource.ParseStations(Csv);
        Assert.AreSequenceEqual(new[] { "125313C", "1255670" }, m.Keys.ToArray());
        Assert.AreEqual(new RtsStation(121.4564, 23.3188), m["125313C"]);
        Assert.ThrowsExactly<FormatException>(() => TremSource.ParseStations("a,b\n1,2"));
    }

    [TestMethod]
    public void スナップショットはbase64のgzipのJSONから計測震度を読む()
    {
        var r = TremSource.DecodeRts(Snapshot("""{"125313C":{"i":3.3,"pga":4.05,"alert":1},"X":{"i":-3}}"""));
        Assert.AreEqual(3.3, r.Single(p => p.Key == "125313C").Value);
        Assert.AreEqual(-3, r.Single(p => p.Key == "X").Value);
        Assert.ThrowsExactly<FormatException>(() => TremSource.DecodeRts(Gz("{}")));
    }

    [TestMethod]
    public void SSEは途中で切れた行もつなぎコメントは数えない()
    {
        var p = new SseParser();
        Assert.AreSequenceEqual(new[] { new SseMessage("info", """{"location":"lb-tpe1"}""") },
            p.Push("retry: 3000\n\nevent: info\ndata: {\"location\":\"lb-tpe1\"}\n\n: ping 1\n\nda"));
        Assert.AreSequenceEqual(new[] { new SseMessage("message", "AAA") }, p.Push("ta: AAA\r\n\r\n"));
    }

    [TestMethod]
    public void 張り直しは3秒から倍々で上限60秒で429は60秒より短くしない()
    {
        static double Zero() => 0;
        Assert.AreSequenceEqual(new double[] { 3_000, 6_000, 12_000, 24_000, 48_000, 60_000, 60_000 },
            new[] { 0, 1, 2, 3, 4, 5, 9 }.Select(n => TremSource.Delay(n, false, Zero)).ToArray());
        Assert.AreEqual(4_000, TremSource.Delay(0, false, () => 1));
        Assert.AreEqual(60_000, TremSource.Delay(0, true, Zero));
    }

    [TestMethod]
    public void いまの揺れは位置の分かる観測点だけを送り古くなったら無し()
    {
        long now = 1_000_000;
        var board = new RtsBoard(() => now);
        var got = new List<string>();
        var stop = board.Subscribe((ev, _) => got.Add(ev));
        board.SetStations(TremSource.ParseStations(Csv));
        var f = board.Put([new("125313C", 3.26), new("NOPE", 5)]);
        Assert.AreEqual("[[121.4564,23.3188,3.3]]", Points(f));
        Assert.AreSame(f, board.Current());
        now += (long)RtsBoard.StaleMs;
        Assert.IsNull(board.Current());
        Assert.AreSequenceEqual(new[] { "rts-stations", "rts" }, got.ToArray());
        stop();
        board.Put([]);
        Assert.HasCount(2, got);
    }

    [TestMethod]
    public void 震度の階級は気象庁の階級の境で引く()
    {
        Assert.AreSequenceEqual(new string?[] { null, "1", "2", "3", "4", "5-", "5+", "6-", "6+", "7" },
            new[] { 0.4, 0.5, 1.5, 2.5, 3.5, 4.5, 5.0, 5.5, 6.0, 6.5 }.Select(RtsBoard.Class).ToArray());
    }

    [TestMethod]
    public void 配る中身はframeとstationsのJSON()
    {
        var board = new RtsBoard(() => 0);
        var got = new List<string>();
        board.Subscribe((ev, data) => got.Add($"{ev} {data}"));
        board.SetStations(new Dictionary<string, RtsStation> { ["a"] = new(120.3, 23) });
        board.Put([new("a", 1.26)]);
        Assert.AreSequenceEqual(new[]
        {
            """rts-stations {"stations":[[120.3,23]]}""",
            """rts {"at":"1970-01-01T00:00:00.000Z","points":[[120.3,23,1.3]]}""",
        }, got.ToArray());
    }

    /// <summary>決まった字を流して閉じる応答と、観測点の表を返す HTTP</summary>
    sealed class TremHttp(Func<string, HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public readonly List<string> Seen = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var u = request.RequestUri!.OriginalString;
            lock (Seen) Seen.Add(u);
            return Task.FromResult(respond(u, request));
        }
    }

    static HttpResponseMessage Stream(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/event-stream") };

    [TestMethod]
    public async Task 受信は観測点の表を取りSSEのスナップショットを入れ切れたら張り直す()
    {
        var board = new RtsBoard();
        var statuses = new List<string>();
        using var cts = new CancellationTokenSource();
        var waits = new List<double>();
        var handler = new TremHttp((u, req) =>
        {
            if (u == "https://st.example/a")
            {
                if (req.Headers.TryGetValues("if-none-match", out var tag) && tag.First() == "W/\"1\"") return new HttpResponseMessage(HttpStatusCode.NotModified);
                var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Csv) };
                res.Headers.TryAddWithoutValidation("etag", "W/\"1\"");
                return res;
            }
            return Stream($"retry: 3000\n\nevent: info\ndata: {{\"location\":\"lb-tpe1\"}}\n\n: ping 1\n\ndata: {Snapshot("""{"125313C":{"i":2.1,"alert":1}}""")}\n\n");
        });
        using var http = new HttpClient(handler);
        var src = new TremSource(board, new TremOptions
        {
            Url = "https://rts.example/sse",
            StationUrls = ["https://st.example/a"],
            Http = http,
            Random = () => 0,
            OnStatus = s =>
            {
                lock (statuses) statuses.Add(s.State);
            },
            Log = _ => { },
            Sleep = async (ms, stop) =>
            {
                lock (waits)
                {
                    waits.Add(ms);
                    // 張り直しの 2 回目で止める (観測点の表の待ちは 10 分より長いので数えない)
                    if (ms <= 61_000 && waits.Count(w => w <= 61_000) >= 2) cts.Cancel();
                }
                await Task.Yield();
            },
        });
        await src.RunAsync(cts.Token);
        await Until(() => board.Stations().Stations.Count == 2, "観測点の表");
        lock (handler.Seen) Assert.AreEqual(2, handler.Seen.Count(u => u == "https://rts.example/sse"));
        // 切れた後の張り直しは 3 秒・6 秒
        lock (waits) Assert.AreSequenceEqual(new double[] { 3_000, 6_000 }, waits.Where(w => w <= 61_000).ToArray());
        lock (statuses) Assert.Contains("connected", statuses);
        Assert.AreEqual("stopped", src.Status().State);
        Assert.IsNotNull(src.Status().LastMessageAt);
    }

    [TestMethod]
    public async Task 受信は429なら60秒より短く張り直さない()
    {
        using var cts = new CancellationTokenSource();
        var waits = new List<double>();
        using var http = new HttpClient(new TremHttp((_, _) => new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("slow down") }));
        var src = new TremSource(new RtsBoard(), new TremOptions
        {
            Url = "https://rts.example/sse",
            StationUrls = [],
            Http = http,
            Random = () => 0,
            Log = _ => { },
            Sleep = async (ms, _) =>
            {
                lock (waits)
                {
                    waits.Add(ms);
                    if (ms <= 61_000) cts.Cancel();
                }
                await Task.Yield();
            },
        });
        await src.RunAsync(cts.Token);
        lock (waits) Assert.AreSequenceEqual(new double[] { 60_000 }, waits.Where(w => w <= 61_000).ToArray());
    }

    [TestMethod]
    public async Task 読めないスナップショットが続く間は知らせ直さない()
    {
        using var cts = new CancellationTokenSource();
        var told = new List<string>();
        var good = $"data: {Snapshot("""{"125313C":{"i":2.1,"alert":1}}""")}\n\n";
        const string bad = "data: !!\n\n";
        using var http = new HttpClient(new TremHttp((_, _) => Stream(good + bad + bad + bad + good + good + bad + bad)));
        var src = new TremSource(new RtsBoard(), new TremOptions
        {
            Url = "https://rts.example/sse",
            StationUrls = [],
            Http = http,
            Random = () => 0,
            OnStatus = s =>
            {
                lock (told)
                    told.Add(s.State == "connected" ? (s.LastError?.StartsWith("読めないスナップショット", StringComparison.Ordinal) == true ? "bad" : "ok") : s.State);
            },
            Log = _ => { },
            Sleep = async (ms, _) =>
            {
                if (ms <= 61_000) cts.Cancel();
                await Task.Yield();
            },
        });
        await src.RunAsync(cts.Token);
        lock (told) Assert.AreSequenceEqual(new[] { "ok", "bad", "ok", "bad", "retrying", "stopped" }, told.ToArray());
    }

    // SeisJS

    // 2026-11-17 に受けた一覧と観測の形式 (値は短くした)
    const string List = """
        {
          "a615e761-d26c-482c-9bba-c83e2c4f07cd": { "enable": true, "name": "a615e761-d26c-482c-9bba-c83e2c4f07cd", "location": "臺灣臺南市", "latitude": 23.0, "longitude": 120.3, "high_precision": true },
          "6d39bc1c-b539-4d0b-9d92-ec0acb6a45ea": { "enable": false, "latitude": 25.0, "longitude": 103.0 },
          "broken": { "enable": true, "latitude": "x", "longitude": 1 }
        }
        """;

    static string Reading(Action<JsonObject>? change = null)
    {
        var o = new JsonObject
        {
            ["type"] = "a615e761-d26c-482c-9bba-c83e2c4f07cd",
            ["PGA"] = 0.025,
            ["CalcShindo"] = -1.2,
            ["Shindo"] = "0",
            ["latitude"] = 23.0,
            ["longitude"] = 120.3,
            ["private"] = false,
            ["region"] = "臺灣臺南市",
        };
        change?.Invoke(o);
        return o.ToJsonString();
    }

    static JsonElement Doc(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [TestMethod]
    public void 観測点の一覧は使えるものだけ()
    {
        var m = SeisSource.ParseList(Doc(List));
        Assert.AreSequenceEqual(new[] { "a615e761-d26c-482c-9bba-c83e2c4f07cd" }, m.Keys.ToArray());
        Assert.AreEqual(new RtsStation(120.3, 23.0), m.Values.Single());
    }

    [TestMethod]
    public void 観測はCalcShindoを読みheartbeatと位置を隠した観測点の位置は読まない()
    {
        Assert.AreEqual(new SeisReading("a615e761-d26c-482c-9bba-c83e2c4f07cd", -1.2, new RtsStation(120.3, 23.0), false), SeisSource.Parse(Doc(Reading())));
        Assert.IsNull(SeisSource.Parse(Doc("""{"type":"heartbeat","ver":12,"timestamp":1}""")));
        Assert.IsNull(SeisSource.Parse(Doc(Reading(o => o["CalcShindo"] = "x"))));
        var hidden = SeisSource.Parse(Doc(Reading(o => o["private"] = true)));
        Assert.IsNotNull(hidden);
        Assert.IsNull(hidden.At);
    }

    [TestMethod]
    public void 見た目が同じなら決めた間はまとめて配らない()
    {
        long now = 1_000_000;
        var board = new RtsBoard(() => now, new RtsEvents("seis-stations", "seis"), 5_000);
        var got = new List<string>();
        board.Subscribe((ev, _) => got.Add(ev));
        board.SetStations(new Dictionary<string, RtsStation> { ["a"] = new(120.3, 23.0) });
        board.Put([new("a", -1)]);
        now += 1_000;
        board.Put([new("a", 0.2)]); // まだ灰色のまま
        now += 1_000;
        board.Put([new("a", 1.6)]); // 震度 2 の色になった
        now += 1_000;
        board.Put([new("a", 1.7)]);
        now += 5_000;
        board.Put([new("a", 1.8)]); // 間が空いたので配り直す
        Assert.AreSequenceEqual(new[] { "seis-stations", "seis", "seis", "seis" }, got.ToArray());
        // 配らなかった値も、いまの値としては持っている
        Assert.AreEqual("[[120.3,23,1.8]]", Points(board.Current()));
        now += (long)RtsBoard.StaleMs;
        Assert.IsNull(board.Current());
    }

    /// <summary>偽の WebSocket。Fire で 1 通届ける</summary>
    sealed class FakeSocket : ISocket
    {
        readonly Channel<string?> inbox = Channel.CreateUnbounded<string?>();
        public Task ConnectAsync(CancellationToken stop) => Task.CompletedTask;
        public Task SendAsync(string text, CancellationToken stop) => Task.CompletedTask;
        public async Task<string?> ReceiveAsync(CancellationToken stop) => await inbox.Reader.ReadAsync(stop);
        public void Fire(string text) => inbox.Writer.TryWrite(text);
        public Task CloseAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [TestMethod]
    public async Task 情報源は一覧を取り値をまとめて入れ位置を隠した観測点は一覧を取り直しても外す()
    {
        var board = new RtsBoard();
        var sockets = new List<FakeSocket>();
        using var cts = new CancellationTokenSource();
        using var http = new HttpClient(new TremHttp((_, _) =>
        {
            var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(List) };
            res.Headers.TryAddWithoutValidation("etag", "W/\"1\"");
            return res;
        }));
        var src = new SeisSource(board, new SeisOptions
        {
            Http = http,
            FlushMs = 10,
            ListEveryMs = 20,
            Log = _ => { },
            Connect = _ =>
            {
                var s = new FakeSocket();
                lock (sockets) sockets.Add(s);
                return s;
            },
        });
        var done = src.RunAsync(cts.Token);
        await Until(() => Stations(board) == "[[120.3,23]]" && src.Status().State == "connected", "一覧とつながること");
        FakeSocket ws;
        lock (sockets) ws = sockets[0];
        ws.Fire("""{"type":"heartbeat"}""");
        ws.Fire(Reading(o => o["CalcShindo"] = 2.04));
        // 一覧に無くても、位置が付いていれば足す
        ws.Fire(Reading(o =>
        {
            o["type"] = "new";
            o["latitude"] = 35;
            o["longitude"] = 139;
            o["CalcShindo"] = 0.1;
        }));
        await Until(() => Points(board.Current()) == "[[120.3,23,2],[139,35,0.1]]", "まとめた値");
        Assert.HasCount(2, board.Stations().Stations);

        ws.Fire(Reading(o => o["private"] = true));
        await Until(() => Stations(board) == "[[139,35]]", "隠した観測点を外すこと");
        await Until(() => Points(board.Current()) == "[[139,35,0.1]]", "隠した観測点の値を外すこと");
        // 一覧を取り直しても (ListEveryMs) 隠したまま
        await Task.Delay(60, TestContext.CancellationToken);
        Assert.AreEqual("[[139,35]]", Stations(board));

        await cts.CancelAsync();
        await done;
        Assert.AreEqual("stopped", src.Status().State);
    }
}
