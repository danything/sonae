using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Sonae.Tests;

/// <summary>中継。配信元は HttpMessageHandler のまねで、時刻は手で進める</summary>
[TestClass]
public sealed class RelayTests
{
    public TestContext TestContext { get; set; } = null!;

    sealed record Call(string Url, Dictionary<string, string> Headers);

    /// <summary>配信元のまね。reply が返すものを答え、呼ばれた URL とヘッダーを覚える</summary>
    sealed class Upstream(Func<Call, int, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public List<Call> Calls { get; } = [];
        readonly Lock gate = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.NonValidated.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(", ", h.Value));
            var call = new Call(request.RequestUri!.OriginalString, headers);
            int n;
            lock (gate)
            {
                Calls.Add(call);
                n = Calls.Count;
            }
            return reply(call, n);
        }

        public int Count
        {
            get
            {
                lock (gate) return Calls.Count;
            }
        }
    }

    static Upstream Up(Func<Call, int, HttpResponseMessage> f) => new((c, n) => Task.FromResult(f(c, n)));

    static HttpResponseMessage Res(int status, byte[] body, params (string, string)[] headers)
    {
        var m = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(body) };
        foreach (var (k, v) in headers)
            if (!m.Headers.TryAddWithoutValidation(k, v)) m.Content.Headers.TryAddWithoutValidation(k, v);
        return m;
    }

    static HttpResponseMessage Res(int status, string body, params (string, string)[] headers) => Res(status, Encoding.UTF8.GetBytes(body), headers);

    static HttpResponseMessage Png(string body = "img", params (string, string)[] headers) =>
        Res(200, body, [("content-type", "image/png"), .. headers]);

    sealed class Clock(long t = 1_000_000)
    {
        public long T = t;
        public long Now() => Interlocked.Read(ref T);
        public void Add(long ms) => Interlocked.Add(ref T, ms);
    }

    static readonly RelaySource T = new()
    {
        Upstream = "https://example.test/data/",
        Path = new Regex(@"^[a-z]+/[0-9]+\.png\z"),
        Ttl = 60,
        StaleFor = 86_400,
        Priority = _ => 0,
    };

    static readonly RelaySource Q = new()
    {
        Upstream = "https://example.test/search/",
        Path = new Regex(@"^find\z"),
        Query = (q, _) => q.Count == 1 && q[0].Key == "q" && q[0].Value.Length > 0 ? $"q={WebUrl.EncodeUriComponent(q[0].Value)}" : null,
        Ttl = 0,
        Store = false,
        StaleFor = 0,
        Priority = _ => 0,
    };

    static readonly RelaySource R = new()
    {
        Upstream = "https://example.test/file/",
        Path = new Regex(@"^a\.pmtiles\z"),
        Ttl = 3600,
        Range = RangeMode.Allowed,
        StaleFor = 86_400,
        Priority = _ => 0,
    };

    static Dictionary<string, RelaySource> Src(RelaySource? t = null) => new() { ["t"] = t ?? T, ["q"] = Q, ["r"] = R };

    static Relay Make(Upstream up, IReadOnlyDictionary<string, RelaySource>? sources = null, Clock? clock = null, long maxBytes = 64L * 1024 * 1024, double maxTtl = 86_400, IRelayStore? store = null) =>
        new(sources ?? Src(), new HttpClient(up), NullLogger.Instance, clock is null ? null : clock.Now, maxBytes, maxTtl, store);

    static readonly List<KeyValuePair<string, string>> None = [];

    static Func<string, string?> H(params (string, string)[] h) => name => h.FirstOrDefault(x => x.Item1 == name).Item2;

    static string Text(RelayResponse r) => Encoding.UTF8.GetString(r.Body ?? []);

    static string Iso(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    static RelayStatus Stat(Relay r, string id) => r.Statuses().First(s => s.Id == id);

    /// <summary>本体 10 バイトのものを 1 つ覚えたときに数える大きさ</summary>
    static async Task<long> OneSize(IReadOnlyDictionary<string, RelaySource> sources, string id, string path)
    {
        var r = Make(Up((_, _) => Png("0123456789")), sources);
        await r.Handle(id, path, None, H());
        return (await r.StatsAsync()).Bytes;
    }

    [TestMethod]
    public async Task 同じタイルは何台が読んでも配信元へは1回だけ取得する()
    {
        var up = Up((_, _) => Png("x", ("cache-control", "max-age=120")));
        var r = Make(up, clock: new Clock());
        var a = await r.Handle("t", "a/1.png", None, H());
        var b = await r.Handle("t", "a/1.png", None, H());
        Assert.AreEqual("x", Text(a));
        Assert.AreEqual("x", Text(b));
        Assert.AreEqual("miss", a.Header("x-relay"));
        Assert.AreEqual("hit", b.Header("x-relay"));
        Assert.AreEqual("private, max-age=120", b.Header("cache-control"));
        Assert.AreEqual("nosniff", b.Header("x-content-type-options"));
        Assert.AreEqual("default-src 'none'; sandbox", b.Header("content-security-policy"));
        Assert.HasCount(1, up.Calls);
        Assert.AreEqual("https://example.test/data/a/1.png", up.Calls[0].Url);
        Assert.Contains("sonae", up.Calls[0].Headers["user-agent"]);
        Assert.IsFalse(up.Calls[0].Headers.ContainsKey("cookie"));
        Assert.IsFalse(up.Calls[0].Headers.ContainsKey("referer"));
    }

    [TestMethod]
    public async Task 同時に来た同じ要求は1つにまとめる()
    {
        var release = new TaskCompletionSource();
        var up = new Upstream(async (_, _) =>
        {
            await release.Task;
            return Png("y");
        });
        var r = Make(up);
        var all = Enumerable.Range(0, 3).Select(_ => r.Handle("t", "a/2.png", None, H())).ToList();
        await Task.Delay(50, TestContext.CancellationToken);
        release.SetResult();
        foreach (var x in await Task.WhenAll(all)) Assert.AreEqual("y", Text(x));
        Assert.HasCount(1, up.Calls);
    }

    [TestMethod]
    public async Task 期限が切れたらETagを付けて取り直し304なら覚えたものを返す()
    {
        var up = Up((_, n) => n == 1 ? Png("z", ("cache-control", "max-age=60"), ("etag", "\"v1\"")) : Res(304, ""));
        var c = new Clock();
        var r = Make(up, clock: c);
        await r.Handle("t", "a/3.png", None, H());
        c.Add(61_000);
        var b = await r.Handle("t", "a/3.png", None, H());
        Assert.AreEqual("z", Text(b));
        Assert.HasCount(2, up.Calls);
        Assert.AreEqual("\"v1\"", up.Calls[1].Headers["if-none-match"]);
        var c304 = await r.Handle("t", "a/3.png", None, H(("if-none-match", "\"v1\"")));
        Assert.AreEqual(304, c304.Status);
        Assert.HasCount(2, up.Calls);
    }

    [TestMethod]
    public async Task CDNが覚えていた分は期限から引き下限より短くはしない()
    {
        var up = Up((_, _) => Png("a", ("cache-control", "max-age=60"), ("age", "50")));
        var r = Make(up, Src(T with { MinTtl = 30 }), new Clock());
        Assert.AreEqual("private, max-age=30", (await r.Handle("t", "a/4.png", None, H())).Header("cache-control"));
    }

    [TestMethod]
    public async Task 期限は上限より長くしない()
    {
        var r = Make(Up((_, _) => Png("a", ("cache-control", "max-age=259200"))), clock: new Clock(), maxTtl: 86_400);
        Assert.AreEqual("private, max-age=86400", (await r.Handle("t", "a/5.png", None, H())).Header("cache-control"));
    }

    [TestMethod]
    public async Task 断られたらRetryAfterの間は取得せず覚えた古いものを返す()
    {
        var up = Up((_, n) => n == 1 ? Png("old", ("cache-control", "max-age=60")) : Res(429, "busy", ("retry-after", "120")));
        var c = new Clock();
        var r = Make(up, clock: c);
        await r.Handle("t", "a/6.png", None, H());
        c.Add(61_000);
        var b = await r.Handle("t", "a/6.png", None, H());
        Assert.AreEqual("stale", b.Header("x-relay"));
        Assert.AreEqual("no-store", b.Header("cache-control"));
        Assert.AreEqual("old", Text(b));
        var d = await r.Handle("t", "b/1.png", None, H());
        Assert.AreEqual(503, d.Status);
        Assert.IsGreaterThan(0, int.Parse(d.Header("retry-after")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.HasCount(2, up.Calls);
        c.Add(121_000);
        await r.Handle("t", "b/1.png", None, H());
        Assert.HasCount(3, up.Calls);
    }

    [TestMethod]
    public async Task 配信元が落ちていて覚えたものも無ければ502()
    {
        var r = Make(new Upstream((_, _) => throw new HttpRequestException("fetch failed")));
        var a = await r.Handle("t", "a/7.png", None, H());
        Assert.AreEqual(502, a.Status);
        Assert.AreEqual("no-store", a.Header("cache-control"));
        Assert.AreEqual(0, (await r.StatsAsync()).Entries);
    }

    [TestMethod]
    public async Task Not_foundは短く覚え500は覚えないが15秒は取り直さない()
    {
        var up = Up((c, _) => c.Url.EndsWith("/1.png", StringComparison.Ordinal) ? Res(404, "no") : Res(500, "err"));
        var c = new Clock();
        var r = Make(up, clock: c);
        Assert.AreEqual(404, (await r.Handle("t", "c/1.png", None, H())).Status);
        Assert.AreEqual(404, (await r.Handle("t", "c/1.png", None, H())).Status);
        Assert.HasCount(1, up.Calls);
        Assert.AreEqual(502, (await r.Handle("t", "c/2.png", None, H())).Status);
        var again = await r.Handle("t", "c/2.png", None, H());
        Assert.AreEqual(502, again.Status);
        Assert.AreEqual("15", again.Header("retry-after"));
        Assert.HasCount(2, up.Calls);
        c.Add(16_000);
        await r.Handle("t", "c/2.png", None, H());
        Assert.HasCount(3, up.Calls);
        Assert.AreEqual(1, (await r.StatsAsync()).Entries);
    }

    [TestMethod]
    public async Task 壊れたgzipはgzipを受けない要求に502で返す()
    {
        var r = Make(Up((_, _) => Res(200, "not gzip", ("content-type", "application/json"), ("content-encoding", "gzip"))),
            Src(T with { Path = new Regex(@"^x\.json\z") }));
        Assert.AreEqual(502, (await r.Handle("t", "x.json", None, H())).Status);
    }

    [TestMethod]
    public async Task 弱いETagも同じものとみなす()
    {
        var r = Make(Up((_, _) => Png("w", ("etag", "W/\"abc\""), ("cache-control", "max-age=60"))));
        await r.Handle("t", "a/9.png", None, H());
        Assert.AreEqual(304, (await r.Handle("t", "a/9.png", None, H(("if-none-match", "\"abc\"")))).Status);
    }

    [TestMethod]
    public async Task 同時に取得する数は源ごとに上限を超えない()
    {
        var running = 0;
        var peak = 0;
        var up = new Upstream(async (_, _) =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, now);
            await Task.Delay(20, CancellationToken.None);
            Interlocked.Decrement(ref running);
            return Png();
        });
        var r = Make(up, Src(T with { Concurrency = 2 }));
        await Task.WhenAll(Enumerable.Range(0, 9).Select(i => r.Handle("t", $"a/{i}.png", None, H())));
        Assert.AreEqual(2, peak);
        Assert.HasCount(9, up.Calls);
    }

    static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
    }

    [TestMethod]
    public async Task 表に無い源パス問い合わせは断り配信元へは行かない()
    {
        var up = Up((_, _) => Png());
        var r = Make(up);
        Assert.AreEqual(404, (await r.Handle("x", "a/1.png", None, H())).Status);
        Assert.AreEqual(404, (await r.Handle("toString", "a/1.png", None, H())).Status);
        Assert.AreEqual(400, (await r.Handle("t", "../1.png", None, H())).Status);
        Assert.AreEqual(400, (await r.Handle("t", "a/1.jpg", None, H())).Status);
        Assert.AreEqual(400, (await r.Handle("t", "a//1.png", None, H())).Status);
        Assert.AreEqual(400, (await r.Handle("t", "a/1.png\n", None, H())).Status);
        Assert.AreEqual(400, (await r.Handle("t", "a/1.png", WebUrl.ParseQuery("x=1"), H())).Status);
        Assert.AreEqual(400, (await r.Handle("q", "find", WebUrl.ParseQuery("q=a&b=1"), H())).Status);
        Assert.AreEqual(416, (await r.Handle("t", "a/1.png", None, H(("range", "bytes=0-1")))).Status);
        Assert.IsEmpty(up.Calls);
    }

    [TestMethod]
    public async Task 覚えない源は覚えずブラウザにも覚えさせない()
    {
        var up = Up((_, _) => Res(200, "[]", ("content-type", "application/json")));
        var r = Make(up);
        var q = WebUrl.ParseQuery("q=厚木");
        var a = await r.Handle("q", "find", q, H());
        await r.Handle("q", "find", q, H());
        Assert.AreEqual("no-store", a.Header("cache-control"));
        Assert.HasCount(2, up.Calls);
        Assert.AreEqual("https://example.test/search/find?q=%E5%8E%9A%E6%9C%A8", up.Calls[0].Url);
        Assert.AreEqual(0, (await r.StatsAsync()).Entries);
    }

    [TestMethod]
    public async Task Rangeは範囲ごとに覚えファイルのETagが変わったら前の範囲を捨てる()
    {
        var etag = "\"e1\"";
        var up = Up((c, _) => Res(206, $"part {c.Headers["range"]} {etag}", ("content-range", "bytes 0-9/100"), ("etag", etag)));
        var r = Make(up);
        var a = await r.Handle("r", "a.pmtiles", None, H(("range", "bytes=0-9")));
        Assert.AreEqual(206, a.Status);
        Assert.AreEqual("bytes 0-9/100", a.Header("content-range"));
        Assert.AreEqual("bytes=0-9", up.Calls[0].Headers["range"]);
        await r.Handle("r", "a.pmtiles", None, H(("range", "bytes=10-19")));
        await r.Handle("r", "a.pmtiles", None, H(("range", "bytes=0-9")));
        Assert.HasCount(2, up.Calls);
        etag = "\"e2\"";
        await r.Handle("r", "a.pmtiles", None, H(("range", "bytes=20-29")));
        var b = await r.Handle("r", "a.pmtiles", None, H(("range", "bytes=0-9")));
        Assert.Contains("\"e2\"", Text(b));
        Assert.HasCount(4, up.Calls);
        Assert.AreEqual(416, (await r.Handle("r", "a.pmtiles", None, H(("range", "bytes=0-99999999")))).Status);
        Assert.AreEqual(416, (await r.Handle("r", "a.pmtiles", None, H(("range", $"bytes={new string('9', 400)}-{new string('9', 400)}")))).Status);
    }

    static byte[] Gzip(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest)) gz.Write(data);
        return ms.ToArray();
    }

    [TestMethod]
    public async Task Gzipのまま覚えgzipを受けない要求には開いて返す()
    {
        var gz = Gzip(Encoding.UTF8.GetBytes("{\"a\":1}"));
        var r = Make(Up((_, _) => Res(200, gz, ("content-type", "application/json"), ("content-encoding", "gzip"))),
            Src(T with { Path = new Regex(@"^x\.json\z") }));
        var a = await r.Handle("t", "x.json", None, H(("accept-encoding", "gzip, br")));
        Assert.AreEqual("gzip", a.Header("content-encoding"));
        Assert.AreSequenceEqual(gz, a.Body);
        var b = await r.Handle("t", "x.json", None, H());
        Assert.IsNull(b.Header("content-encoding"));
        Assert.AreEqual("{\"a\":1}", Text(b));
    }

    [TestMethod]
    public async Task 開いた後の大きさも4MBまで()
    {
        var bomb = Gzip(new byte[5 * 1024 * 1024]);
        var r = Make(Up((_, _) => Res(200, bomb, ("content-type", "image/png"), ("content-encoding", "gzip"))));
        Assert.AreEqual(502, (await r.Handle("t", "gz/1.png", None, H())).Status);
        Assert.AreEqual(200, (await r.Handle("t", "gz/1.png", None, H(("accept-encoding", "gzip")))).Status);
    }

    [TestMethod]
    public async Task 読む上限を超える応答は502()
    {
        var r = Make(Up((_, _) => Res(200, new byte[4 * 1024 * 1024 + 1])));
        Assert.AreEqual(502, (await r.Handle("t", "big/1.png", None, H())).Status);
    }

    [TestMethod]
    public async Task 上限を超えたら長く使っていないものから捨てる()
    {
        var up = Up((_, _) => Png("0123456789"));
        var c = new Clock();
        var r = Make(up, clock: c, maxBytes: (long)(2.5 * await OneSize(Src(), "t", "a/1.png")));
        await r.Handle("t", "a/1.png", None, H());
        await r.Handle("t", "a/2.png", None, H());
        await r.Handle("t", "a/1.png", None, H());
        await r.Handle("t", "a/3.png", None, H());
        Assert.AreEqual(2, (await r.StatsAsync()).Entries);
        await r.Handle("t", "a/1.png", None, H());
        Assert.HasCount(3, up.Calls);
        await r.Handle("t", "a/2.png", None, H());
        Assert.HasCount(4, up.Calls);
    }

    [TestMethod]
    public async Task 段の猶予を足して古いものから捨てる()
    {
        var up = Up((_, _) => Png("0123456789"));
        var c = new Clock();
        var sources = new Dictionary<string, RelaySource>
        {
            ["low"] = T with { Upstream = "https://low.test/", Priority = _ => 0 },
            ["high"] = T with { Upstream = "https://high.test/", Priority = _ => 2 },
        };
        var r = Make(up, sources, c, (long)(2.5 * await OneSize(sources, "high", "a/1.png")));
        await r.Handle("high", "a/1.png", None, H());
        c.Add(1000);
        await r.Handle("low", "a/1.png", None, H());
        c.Add(1000);
        await r.Handle("low", "a/2.png", None, H());
        Assert.AreEqual(2, (await r.StatsAsync()).Entries);
        await r.Handle("high", "a/1.png", None, H());
        Assert.HasCount(3, up.Calls);
        c.Add(3 * 3600_000);
        await r.Handle("low", "a/3.png", None, H());
        c.Add(1000);
        await r.Handle("low", "a/4.png", None, H());
        await r.Handle("high", "a/1.png", None, H());
        Assert.AreEqual(2, up.Calls.Count(x => x.Url == "https://high.test/a/1.png"));
    }

    [TestMethod]
    public async Task 返せなくなったものから先に捨て上限の内でも1分に1回掃く()
    {
        var up = Up((_, _) => Res(404, "no"));
        var c = new Clock();
        var r = Make(up, clock: c);
        for (var i = 0; i < 50; i++) await r.Handle("t", $"z/{i}.png", None, H());
        Assert.AreEqual(50, (await r.StatsAsync()).Entries);
        c.Add(6 * 60_000);
        await r.Handle("t", "z/99.png", None, H());
        Assert.AreEqual(1, (await r.StatsAsync()).Entries);
        Assert.IsGreaterThan(10 + 256, await OneSize(Src(), "t", "a/1.png"));
    }

    [TestMethod]
    public void ヘッダーの読み方()
    {
        Assert.AreEqual(259200d, Relay.MaxAgeOf("public, max-age=259200"));
        Assert.AreEqual(0d, Relay.MaxAgeOf("no-store"));
        Assert.IsNull(Relay.MaxAgeOf(null));
        Assert.AreEqual(30, Relay.RetryAfterSeconds("30", 0));
        Assert.AreEqual(60, Relay.RetryAfterSeconds(null, 0));
        Assert.AreEqual(600, Relay.RetryAfterSeconds("99999", 0));
        Assert.AreEqual(90, Relay.RetryAfterSeconds("Thu, 01 Jan 1970 00:01:30 GMT", 0));
    }

    [TestMethod]
    public void 源の表のパス()
    {
        bool Ok(string s, string p) => RelaySources.All[s].Path.IsMatch(p);
        Assert.IsTrue(Ok("gsi", "seamlessphoto/14/14540/6451.jpg"));
        Assert.IsTrue(Ok("gsi", "afm/14/14540/6451.png"));
        Assert.IsTrue(Ok("gsi", "skhb04/10/908/403.geojson"));
        Assert.IsTrue(Ok("gsi", "sfh/10/908/403.geojson"));
        Assert.IsFalse(Ok("gsi", "std/10/908/403.png"));
        Assert.IsFalse(Ok("gsi", "optimal_bvmap-v1/optimal_bvmap-v1.pmtiles"));
        Assert.IsTrue(Ok("gsi-vector", "optimal_bvmap-v1/optimal_bvmap-v1.pmtiles"));
        Assert.IsTrue(Ok("disaportal", "01_flood_l2_shinsuishin_data/10/908/403.png"));
        Assert.IsTrue(Ok("disaportal-legend", "shinsui_legend3.png"));
        Assert.IsTrue(Ok("gibs", "5/12/28.jpeg"));
        Assert.IsTrue(Ok("jmatile", "nowc/targetTimes_N1.json"));
        Assert.IsTrue(Ok("jmatile", "nowc/20261120141500/none/20261120141500/surf/hrpns/10/908/403.png"));
        Assert.IsTrue(Ok("jmatile", "risk/20261128042000/immed0/20261128042000/surf/flood/8/1/2.pbf"));
        Assert.IsTrue(Ok("jmatile", "map/none/none/none/surf/designated_river/data.geojson"));
        Assert.IsTrue(Ok("jmatile", "snow/targetTimes.json"));
        Assert.IsFalse(Ok("jmatile", "other/x.png"));
        Assert.IsFalse(Ok("jmatile", "nowc/x.html"));
        // .NET の \d と $ は JS と違う (全角の数字・末尾の改行) ので、表はそれを通さない
        Assert.IsFalse(Ok("gibs", "５/12/28.jpeg"));
        Assert.IsFalse(Ok("disaportal-legend", "a.png\n"));
        var s = RelaySources.All;
        Assert.IsLessThan(s["gsi"].StaleFor, s["jmatile"].StaleFor);
        Assert.IsGreaterThan(s["gsi"].StaleFor, s["gibs"].StaleFor);
        Assert.AreEqual(2, s["jmatile"].Priority("x"));
        Assert.AreEqual(1, s["gsi"].Priority("skhb04/10/908/403.geojson"));
        Assert.AreEqual(0, s["gsi"].Priority("seamlessphoto/14/14540/6451.jpg"));
    }

    /// <summary>
    /// 画面が組む中継の URL (Golden/relay-urls.json。画面の試験 tests/relay-urls.test.ts が同じ表と比べる) が、
    /// どれも許可の表に通ること。表とずれると、画面では 400 になって層が出ない (docs/design.md の 2.14)
    /// </summary>
    [TestMethod]
    public async Task 画面が組む中継のURLはどれも許可の表に通る()
    {
        var file = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.Root, "tests", "Sonae.Tests", "Golden", "relay-urls.json")))!;
        var urls = file["screen"]!.AsArray().Select(u => (string)u!).ToList();
        Assert.IsGreaterThan(30, urls.Count);
        // J-SHIS は PNG のほかを断るので、型は PNG にする
        var r = Make(Up((_, _) => Png()), RelaySources.All);
        var refused = new List<string>();
        foreach (var raw in urls)
        {
            // MapLibre が埋める {z}/{x}/{y} に例の数を入れる
            var u = new Uri(new Uri("https://s.example"), raw.Replace("{z}", "8", StringComparison.Ordinal)
                .Replace("{x}", "227", StringComparison.Ordinal).Replace("{y}", "100", StringComparison.Ordinal)
                .Replace("{bbox-epsg-3857}", "15028131.257091936,4383204.9499851465,15654303.392804097,5009377.085697311", StringComparison.Ordinal));
            var parts = u.AbsolutePath.Split('/');
            var source = parts[2];
            var path = Uri.UnescapeDataString(string.Join('/', parts[3..]));
            var res = await r.Handle(source, path, WebUrl.ParseQuery(u.Query.TrimStart('?')), source == "gsi-vector" ? H(("range", "bytes=0-16383")) : H());
            if (res.Status >= 400) refused.Add($"{res.Status} {raw}");
        }
        Assert.IsEmpty(refused, string.Join("\n", refused));
    }

    [TestMethod]
    public async Task 火山カメラはページと撮った時刻の名前の画像だけを通す()
    {
        var up = Up((_, _) => Png());
        var r = Make(up, RelaySources.All);
        async Task<int> Ok(string p, string s = "") => (await r.Handle("volcam", p, WebUrl.ParseQuery(s), H())).Status;
        Assert.AreEqual(200, await Ok("volcam/volcam.php", "VC=31501"));
        Assert.AreEqual(200, await Ok("camera/315_820081B0/20261128121001.jpg"));
        Assert.AreSequenceEqual(new[]
        {
            "https://www.data.jma.go.jp/vois/data/obs/volcam/volcam.php?VC=31501",
            "https://www.data.jma.go.jp/vois/data/obs/camera/315_820081B0/20261128121001.jpg",
        }, up.Calls.Select(c => c.Url).ToArray());
        Assert.AreEqual(400, await Ok("volcam/volcam.php"));
        Assert.AreEqual(400, await Ok("volcam/volcam.php", "VC=315"));
        Assert.AreEqual(400, await Ok("volcam/volcam.php", "VC=31501&x=1"));
        Assert.AreEqual(400, await Ok("volcam/volcam.php", "VC=31501&VC=31501"));
        Assert.AreEqual(400, await Ok("camera/315_820081B0/20261128121001.jpg", "a=1"));
        Assert.AreEqual(400, await Ok("camera/../volcam.php"));
        Assert.AreEqual(400, await Ok("other.php", "VC=31501"));
        Assert.HasCount(2, up.Calls);
    }

    [TestMethod]
    public async Task 地名検索はqだけを通し覚えない()
    {
        var up = Up((_, _) => Res(200, "[]", ("content-type", "application/json")));
        var r = Make(up, RelaySources.All);
        var a = await r.Handle("gsi-search", "AddressSearch", WebUrl.ParseQuery("q=厚木市"), H());
        Assert.AreEqual(200, a.Status);
        Assert.AreEqual("no-store", a.Header("cache-control"));
        Assert.AreEqual("https://msearch.gsi.go.jp/address-search/AddressSearch?q=%E5%8E%9A%E6%9C%A8%E5%B8%82", up.Calls[0].Url);
        Assert.AreEqual(0, (await r.StatsAsync()).Entries);
        foreach (var s in new[] { "", "q=", "q=a&x=1", $"q={new string('あ', 101)}" })
            Assert.AreEqual(400, (await r.Handle("gsi-search", "AddressSearch", WebUrl.ParseQuery(s), H())).Status);
        Assert.HasCount(1, up.Calls);
        // encodeURIComponent と同じく ! ' ( ) * ~ は逃がさない
        await r.Handle("gsi-search", "AddressSearch", WebUrl.ParseQuery("q=a!'()*~ b%2B"), H());
        // fetch は new URL を通すので、' は %27 で配信元へ出る
        Assert.AreEqual("https://msearch.gsi.go.jp/address-search/AddressSearch?q=a!%27()*~%20b%2B", up.Calls[1].Url);
    }

    [TestMethod]
    public async Task PMTilesはRangeの無い要求を断る()
    {
        var up = Up((_, _) => Png());
        var r = Make(up, RelaySources.All);
        Assert.AreEqual(416, (await r.Handle("gsi-vector", "optimal_bvmap-v1/optimal_bvmap-v1.pmtiles", None, H())).Status);
        Assert.IsEmpty(up.Calls);
    }

    /// <summary>1 回目は取れ、Down の後は fail で失敗する配信元</summary>
    sealed class Flaky
    {
        public volatile bool Down;
        public Upstream Up { get; }
        public Flaky(Func<HttpResponseMessage> fail) =>
            Up = new Upstream((_, _) => Task.FromResult(Down ? fail() : Png("old", ("cache-control", "max-age=60"))));
    }

    [TestMethod]
    public async Task 配信元が5xxを返す間は古いものに取った時刻を付けて返し様子を取れないにする()
    {
        var f = new Flaky(() => Res(500, "err"));
        var c = new Clock();
        var r = Make(f.Up, clock: c);
        await r.Handle("t", "a/1.png", None, H());
        var fetchedAt = Iso(c.Now());
        Assert.AreEqual("ok", Stat(r, "t").State);
        f.Down = true;
        c.Add(61_000);
        var a = await r.Handle("t", "a/1.png", None, H());
        Assert.AreEqual(200, a.Status);
        Assert.AreEqual("stale", a.Header("x-relay"));
        Assert.AreEqual(fetchedAt, a.Header("x-relay-fetched-at"));
        Assert.AreEqual("no-store", a.Header("cache-control"));
        Assert.AreEqual("old", Text(a));
        var s = Stat(r, "t");
        Assert.AreEqual("failing", s.State);
        Assert.AreEqual(Iso(c.Now()), s.Since);
        Assert.AreEqual(fetchedAt, s.LastOkAt);
        Assert.IsNotNull(s.StaleAt);
        f.Down = false;
        c.Add(16_000);
        var b = await r.Handle("t", "a/1.png", None, H());
        Assert.AreEqual("miss", b.Header("x-relay"));
        var back = Stat(r, "t");
        Assert.AreEqual("ok", back.State);
        Assert.IsNull(back.StaleAt);
        Assert.IsNull(back.Since);
    }

    [TestMethod]
    public async Task 時間切れも落ちたのと同じに古いものを返す()
    {
        var f = new Flaky(() => throw new TaskCanceledException("timed out"));
        var c = new Clock();
        var r = Make(f.Up, clock: c);
        await r.Handle("t", "a/2.png", None, H());
        f.Down = true;
        c.Add(61_000);
        Assert.AreEqual("stale", (await r.Handle("t", "a/2.png", None, H())).Header("x-relay"));
        Assert.AreEqual("failing", Stat(r, "t").State);
        Assert.AreEqual(502, (await r.Handle("t", "b/2.png", None, H())).Status);
    }

    [TestMethod]
    public async Task 転送は追わずつながらないのと同じに数える()
    {
        var up = Up((_, _) => Res(302, "", ("location", "https://elsewhere.test/")));
        var r = Make(up);
        Assert.AreEqual(502, (await r.Handle("t", "a/2.png", None, H())).Status);
        Assert.AreEqual("failing", Stat(r, "t").State);
    }

    [TestMethod]
    public async Task 古いものを返すのは源ごとに決めた長さまで()
    {
        var f = new Flaky(() => Res(502, "err"));
        var c = new Clock();
        var r = Make(f.Up, Src(T with { StaleFor = 600 }), c);
        await r.Handle("t", "a/3.png", None, H());
        f.Down = true;
        c.Add(60_000 + 599_000);
        Assert.AreEqual(200, (await r.Handle("t", "a/3.png", None, H())).Status);
        c.Add(16_000);
        Assert.AreEqual(502, (await r.Handle("t", "a/3.png", None, H())).Status);
    }

    [TestMethod]
    public async Task 続けて3回取れなければしばらく取得しない待つ長さは倍々()
    {
        var up = Up((_, _) => Res(504, "err"));
        var c = new Clock();
        var r = Make(up, clock: c);
        foreach (var p in new[] { "c/1.png", "c/2.png", "c/3.png" })
            Assert.AreEqual(502, (await r.Handle("t", p, None, H())).Status);
        Assert.HasCount(3, up.Calls);
        var d = await r.Handle("t", "c/4.png", None, H());
        Assert.AreEqual(503, d.Status);
        Assert.AreEqual("15", d.Header("retry-after"));
        Assert.AreEqual("busy", d.Header("x-relay"));
        Assert.HasCount(3, up.Calls);
        var s = Stat(r, "t");
        Assert.AreEqual("blocked", s.State);
        Assert.AreEqual(Iso(c.Now() + 15_000), s.RetryAt);
        c.Add(15_001);
        Assert.AreEqual(502, (await r.Handle("t", "c/5.png", None, H())).Status);
        Assert.HasCount(4, up.Calls);
        Assert.AreEqual("30", (await r.Handle("t", "c/6.png", None, H())).Header("retry-after"));
        Assert.HasCount(4, up.Calls);
        Assert.AreEqual("idle", Stat(r, "r").State);
    }

    [TestMethod]
    public async Task 断られている間は様子を控えているにし次に取得する時刻を出す()
    {
        var c = new Clock();
        var r = Make(Up((_, _) => Res(429, "busy", ("retry-after", "90"))), clock: c);
        Assert.AreEqual(503, (await r.Handle("t", "a/9.png", None, H())).Status);
        var s = Stat(r, "t");
        Assert.AreEqual("blocked", s.State);
        Assert.AreEqual(Iso(c.Now() + 90_000), s.RetryAt);
        Assert.AreEqual(Iso(c.Now()), s.Since);
    }

    [TestMethod]
    public async Task 源の様子が変わったときだけ知らせる()
    {
        var f = new Flaky(() => Res(500, "err"));
        var c = new Clock();
        var r = Make(f.Up, clock: c);
        var n = 0;
        r.OnChange(() => n++);
        await r.Handle("t", "a/1.png", None, H());
        c.Add(61_000);
        await r.Handle("t", "a/1.png", None, H());
        Assert.AreEqual(1, n);
        Assert.AreEqual(1, r.Rev);
        f.Down = true;
        c.Add(61_000);
        await r.Handle("t", "a/1.png", None, H());
        Assert.AreEqual(3, n);
        await r.Handle("t", "a/1.png", None, H());
        Assert.AreEqual(3, n);
    }

    sealed class MapStore : IRelayStore
    {
        public readonly Dictionary<string, RelayEntry> Map = [];
        public async ValueTask<RelayEntry?> GetAsync(string key)
        {
            await Task.Yield();
            return Map.GetValueOrDefault(key);
        }
        public async ValueTask SetAsync(string key, RelayEntry entry, int priority)
        {
            await Task.Yield();
            Map[key] = entry;
        }
        public ValueTask DeleteAsync(string key) => ValueTask.FromResult(Map.Remove(key)).AsUntyped();
        public ValueTask DeletePrefixAsync(string prefix)
        {
            foreach (var k in Map.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList()) Map.Remove(k);
            return ValueTask.CompletedTask;
        }
        public ValueTask<(long Bytes, int Entries)> StatsAsync() => ValueTask.FromResult((0L, Map.Count));
    }

    [TestMethod]
    public async Task 置き場は差し替えられる()
    {
        var store = new MapStore();
        var up = Up((_, _) => Png("x", ("cache-control", "max-age=60")));
        var r = Make(up, store: store);
        await r.Handle("t", "a/1.png", None, H());
        Assert.AreEqual("hit", (await r.Handle("t", "a/1.png", None, H())).Header("x-relay"));
        Assert.HasCount(1, store.Map);
        Assert.HasCount(1, up.Calls);
    }

    [TestMethod]
    public async Task 回路を開いた後は1本だけ試し試している間はほかの要求は取得しない()
    {
        var down = true;
        var release = new TaskCompletionSource();
        var up = new Upstream(async (_, n) =>
        {
            if (Volatile.Read(ref down)) return Res(500, "err");
            if (n == 4) await release.Task;
            return Png("new", ("cache-control", "max-age=60"));
        });
        var c = new Clock();
        var r = Make(up, clock: c);
        foreach (var p in new[] { "d/1.png", "d/2.png", "d/3.png" }) await r.Handle("t", p, None, H());
        Assert.HasCount(3, up.Calls);
        Volatile.Write(ref down, false);
        c.Add(15_001);
        var probe = r.Handle("t", "d/4.png", None, H());
        while (up.Count < 4) await Task.Delay(5, TestContext.CancellationToken);
        var other = await r.Handle("t", "d/5.png", None, H());
        Assert.AreEqual(503, other.Status);
        Assert.AreEqual(4, up.Count);
        release.SetResult();
        Assert.AreEqual(200, (await probe).Status);
        Assert.AreEqual("ok", Stat(r, "t").State);
        Assert.AreEqual(200, (await r.Handle("t", "d/5.png", None, H())).Status);
        Assert.AreEqual(5, up.Count);
    }

    [TestMethod]
    public async Task 同時に取得中だったものが一度に落ちても回路を開くのは1回に数える()
    {
        var gate = new TaskCompletionSource();
        var up = new Upstream(async (_, _) =>
        {
            await gate.Task;
            return Res(500, "err");
        });
        var c = new Clock();
        var r = Make(up, clock: c);
        var all = Enumerable.Range(1, 6).Select(i => r.Handle("t", $"e/{i}.png", None, H())).ToList();
        while (up.Count < 6) await Task.Delay(5, TestContext.CancellationToken);
        gate.SetResult();
        await Task.WhenAll(all);
        Assert.AreEqual(Iso(c.Now() + 15_000), Stat(r, "t").RetryAt);
    }

    sealed class BrokenContent : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            await stream.WriteAsync("ha"u8.ToArray());
            throw new IOException("timed out");
        }
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Failing());

        sealed class Failing : MemoryStream
        {
            int calls;
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (calls++ == 0)
                {
                    "ha"u8.CopyTo(buffer.Span);
                    return ValueTask.FromResult(2);
                }
                throw new IOException("timed out");
            }
        }
    }

    [TestMethod]
    public async Task 本体の途中で切れたものも落ちたのと同じに数えて古いものを返す()
    {
        var broken = false;
        var up = Up((_, _) => Volatile.Read(ref broken)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenContent() }
            : Png("old", ("cache-control", "max-age=60")));
        var c = new Clock();
        var r = Make(up, clock: c);
        await r.Handle("t", "f/1.png", None, H());
        Volatile.Write(ref broken, true);
        c.Add(61_000);
        var a = await r.Handle("t", "f/1.png", None, H());
        Assert.AreEqual("stale", a.Header("x-relay"));
        Assert.AreEqual("old", Text(a));
        Assert.AreEqual("failing", Stat(r, "t").State);
    }

    [TestMethod]
    public async Task 枠を待っていた要求はその間に断られたなら配信元へ行かない()
    {
        var first = new TaskCompletionSource();
        var up = new Upstream(async (_, n) =>
        {
            if (n == 1)
            {
                await first.Task;
                return Res(429, "busy", ("retry-after", "600"));
            }
            return Png();
        });
        var r = Make(up, Src(T with { Concurrency = 1 }));
        var all = Enumerable.Range(0, 10).Select(i => r.Handle("t", $"w/{i}.png", None, H())).ToList();
        while (up.Count < 1) await Task.Delay(5, TestContext.CancellationToken);
        first.SetResult();
        foreach (var x in await Task.WhenAll(all))
        {
            Assert.AreEqual(503, x.Status);
            Assert.AreEqual("busy", x.Header("x-relay"));
        }
        Assert.HasCount(1, up.Calls);
    }

    [TestMethod]
    public async Task 枠を待っていた要求はその間に回路が開いたなら配信元へ行かない()
    {
        var gate = new TaskCompletionSource();
        var up = new Upstream(async (_, _) =>
        {
            await gate.Task;
            return Res(500, "err");
        });
        var r = Make(up, Src(T with { Concurrency = 3 }));
        var all = Enumerable.Range(0, 12).Select(i => r.Handle("t", $"x/{i}.png", None, H())).ToList();
        while (up.Count < 3) await Task.Delay(5, TestContext.CancellationToken);
        gate.SetResult();
        await Task.WhenAll(all);
        // 要求は並んで動くので、落ちた 3 本の後始末より先に、枠を受けた 1〜2 本が回路の開く前に出ることがある
        Assert.IsLessThanOrEqualTo(5, up.Count);
    }

    [TestMethod]
    public async Task 断られた403は不調に数え覚えた古いものを消さずに返す()
    {
        var refuse = false;
        var up = Up((_, _) => Volatile.Read(ref refuse) ? Res(403, "<html>denied</html>", ("content-type", "text/html")) : Png("old", ("cache-control", "max-age=60")));
        var c = new Clock();
        var r = Make(up, clock: c);
        await r.Handle("t", "y/1.png", None, H());
        Volatile.Write(ref refuse, true);
        c.Add(61_000);
        var a = await r.Handle("t", "y/1.png", None, H());
        Assert.AreEqual(200, a.Status);
        Assert.AreEqual("stale", a.Header("x-relay"));
        Assert.AreEqual("failing", Stat(r, "t").State);
        await r.Handle("t", "y/1.png", None, H());
        Assert.HasCount(2, up.Calls);
        c.Add(16_000);
        Assert.AreEqual("old", Text(await r.Handle("t", "y/1.png", None, H())));
        Assert.AreEqual(1, (await r.StatsAsync()).Entries);
        var d = await r.Handle("t", "y/2.png", None, H());
        Assert.AreEqual(502, d.Status);
        Assert.Contains("text/plain", d.Header("content-type")!);
    }

    [TestMethod]
    public async Task 断るときの応答にもnosniffとCSPを付ける()
    {
        var r = Make(Up((_, _) => Png()));
        foreach (var res in new[] { await r.Handle("nope", "a/1.png", None, H()), await r.Handle("t", "../x", None, H()) })
        {
            Assert.AreEqual("nosniff", res.Header("x-content-type-options"));
            Assert.AreEqual("default-src 'none'; sandbox", res.Header("content-security-policy"));
        }
    }

    [TestMethod]
    public async Task 同じホストの源は断られたら一緒に控え様子にも始まりを出す()
    {
        var up = Up((_, _) => Res(429, "busy", ("retry-after", "120")));
        var c = new Clock();
        var sources = new Dictionary<string, RelaySource>
        {
            ["a"] = T with { Upstream = "https://same.test/a/" },
            ["b"] = T with { Upstream = "https://same.test/b/" },
            ["c"] = T with { Upstream = "https://other.test/" },
        };
        var r = Make(up, sources, c);
        Assert.AreEqual(503, (await r.Handle("a", "x/1.png", None, H())).Status);
        var b = Stat(r, "b");
        Assert.AreEqual("blocked", b.State);
        Assert.AreEqual(Iso(c.Now()), b.Since);
        Assert.AreEqual("busy", (await r.Handle("b", "x/1.png", None, H())).Header("x-relay"));
        await r.Handle("c", "x/1.png", None, H());
        Assert.AreSequenceEqual(new[] { "same.test", "other.test" }, up.Calls.Select(x => new Uri(x.Url).Host).ToArray());
    }

    [TestMethod]
    public async Task 同じホストの枠はそのホストの源のうち小さいほうの数になる()
    {
        var running = 0;
        var peak = 0;
        var up = new Upstream(async (_, _) =>
        {
            InterlockedMax(ref peak, Interlocked.Increment(ref running));
            await Task.Delay(20, CancellationToken.None);
            Interlocked.Decrement(ref running);
            return Png();
        });
        var sources = new Dictionary<string, RelaySource>
        {
            ["a"] = T with { Upstream = "https://same.test/a/", Concurrency = 5 },
            ["b"] = T with { Upstream = "https://same.test/b/", Concurrency = 2 },
        };
        var r = Make(up, sources);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => r.Handle("a", $"x/{i}.png", None, H())));
        Assert.AreEqual(2, peak);
    }

    [TestMethod]
    public async Task 控えは同じホストのほかの源が受けた短いRetryAfterで縮めない()
    {
        var a1 = new TaskCompletionSource();
        var b1 = new TaskCompletionSource();
        var up = new Upstream(async (call, _) =>
        {
            var isA = call.Url.Contains("/a/", StringComparison.Ordinal);
            await (isA ? a1 : b1).Task;
            return Res(429, "busy", ("retry-after", isA ? "120" : "5"));
        });
        var c = new Clock();
        var sources = new Dictionary<string, RelaySource>
        {
            ["a"] = T with { Upstream = "https://same.test/a/" },
            ["b"] = T with { Upstream = "https://same.test/b/" },
        };
        var r = Make(up, sources, c);
        var pa = r.Handle("a", "x/1.png", None, H());
        var pb = r.Handle("b", "x/1.png", None, H());
        while (up.Count < 2) await Task.Delay(5, TestContext.CancellationToken);
        a1.SetResult();
        await pa;
        b1.SetResult();
        await pb;
        c.Add(10_000);
        Assert.AreEqual("busy", (await r.Handle("b", "x/2.png", None, H())).Header("x-relay"));
        Assert.HasCount(2, up.Calls);
    }

    [TestMethod]
    public async Task RangeのETagが行き来しても置き換えられたバージョンは覚えず戻したら3回目で替える()
    {
        var etag = "\"A\"";
        var up = Up((c, _) => Res(206, $"part {c.Headers["range"]} {etag}", ("content-range", "bytes 0-9/100"), ("etag", etag)));
        var r = Make(up);
        Task<RelayResponse> Get(string range) => r.Handle("r", "a.pmtiles", None, H(("range", range)));
        await Get("bytes=0-9");
        etag = "\"B\"";
        await Get("bytes=10-19");
        etag = "\"A\"";
        var old = await Get("bytes=20-29");
        Assert.Contains("\"A\"", Text(old));
        Assert.AreEqual("no-store", old.Header("cache-control"));
        Assert.AreEqual(1, (await r.StatsAsync()).Entries);
        await Get("bytes=30-39");
        Assert.AreEqual(1, (await r.StatsAsync()).Entries);
        // 3 回目で A をいまのバージョンにし、B の範囲を捨てる
        await Get("bytes=40-49");
        Assert.AreEqual(1, (await r.StatsAsync()).Entries);
        await Get("bytes=50-59");
        Assert.AreEqual(2, (await r.StatsAsync()).Entries);
    }

    /// <summary>枠を 1 本にし、1 本目 (hold/0.png) を離すまで返さない配信元</summary>
    (Relay R, Upstream Up, Task<RelayResponse> First, TaskCompletionSource Release) HoldSetup()
    {
        var release = new TaskCompletionSource();
        var up = new Upstream(async (c, _) =>
        {
            if (c.Url.Contains("/hold/", StringComparison.Ordinal)) await release.Task;
            return Png("ok", ("cache-control", "max-age=60"));
        });
        var r = Make(up, Src(T with { Concurrency = 1 }));
        var first = r.Handle("t", "hold/0.png", None, H());
        return (r, up, first, release);
    }

    [TestMethod]
    public async Task 一人が取り消しても同じものを待つほかの人は取れる()
    {
        var (r, up, first, release) = HoldSetup();
        using var ac = new CancellationTokenSource();
        var a = r.HandleAsync("t", "w/1.png", None, H(), ac.Token);
        var b = r.HandleAsync("t", "w/1.png", None, H(), CancellationToken.None);
        await ac.CancelAsync();
        release.SetResult();
        await first;
        Assert.AreEqual(200, (await b).Status);
        await a;
        Assert.AreSequenceEqual(new[] { "/data/hold/0.png", "/data/w/1.png" }, up.Calls.Select(x => new Uri(x.Url).AbsolutePath).ToArray());
    }

    [TestMethod]
    public async Task 待っていた人が全員取り消したら枠を待っている取得はやめ回路にも数えない()
    {
        var (r, up, first, release) = HoldSetup();
        using var ac = new CancellationTokenSource();
        var a = r.HandleAsync("t", "w/2.png", None, H(), ac.Token);
        await ac.CancelAsync();
        release.SetResult();
        await first;
        Assert.AreEqual(503, (await a).Status);
        Assert.HasCount(1, up.Calls);
        Assert.AreEqual("ok", Stat(r, "t").State);
        Assert.AreEqual(200, (await r.Handle("t", "w/2.png", None, H())).Status);
    }

    [TestMethod]
    public async Task 取得し始めた後に取り消しても止めずに覚える()
    {
        var (r, _, first, release) = HoldSetup();
        using var ac = new CancellationTokenSource();
        var a = r.HandleAsync("t", "hold/0.png", None, H(), ac.Token);
        await ac.CancelAsync();
        release.SetResult();
        await first;
        await a;
        Assert.AreEqual(1, (await r.StatsAsync()).Entries);
    }

    [TestMethod]
    public async Task 取得の間にpurgeしたら取れたものは覚えない()
    {
        var release = new TaskCompletionSource();
        var up = new Upstream(async (_, _) =>
        {
            await release.Task;
            return Png();
        });
        var r = Make(up);
        var p = r.Handle("t", "a/9.png", None, H());
        while (up.Count < 1) await Task.Delay(5, TestContext.CancellationToken);
        await r.PurgeAsync("t");
        release.SetResult();
        var res = await p;
        Assert.AreEqual(200, res.Status);
        Assert.AreEqual("no-store", res.Header("cache-control"));
        Assert.AreEqual(0, (await r.StatsAsync()).Entries);
    }

    const string Bbox = "15028131.257091936,4383204.9499851465,15654303.392804097,5009377.085697311";
    const string GetMap = $"SERVICE=WMS&VERSION=1.3.0&REQUEST=GetMap&BBOX={Bbox}&CRS=EPSG:3857&WIDTH=512&HEIGHT=512&LAYERS=P-Y2024-MAP-AVR-TTL_MTTL-T30_I55_PD&STYLES=&FORMAT=image/png&TRANSPARENT=TRUE";
    const string Legend = "SERVICE=WMS&VERSION=1.3.0&REQUEST=GetLegendGraphic&SLD_VERSION=1.1.0&LAYER=Z-V4-JAPAN-AMP-VS400_M250-IDARV2&FORMAT=image/png&STYLE=default";

    [TestMethod]
    public void JSHISは画面が組むGetMapと凡例だけを決まった順で通す()
    {
        Assert.AreEqual(GetMap, RelaySources.JshisQuery(WebUrl.ParseQuery(GetMap)));
        Assert.AreEqual(Legend, RelaySources.JshisQuery(WebUrl.ParseQuery(Legend)));
        var shuffled = WebUrl.ParseQuery(GetMap).OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
        Assert.AreEqual(GetMap, RelaySources.JshisQuery(shuffled));
        string? Bad(string k, string v) =>
            RelaySources.JshisQuery([.. WebUrl.ParseQuery(GetMap).Select(x => x.Key == k ? new KeyValuePair<string, string>(k, v) : x)]);
        Assert.IsNull(Bad("WIDTH", "4096"));
        Assert.IsNull(Bad("REQUEST", "GetCapabilities"));
        Assert.IsNull(Bad("BBOX", "1,2,3"));
        Assert.IsNull(Bad("LAYERS", "a&b=c"));
        Assert.IsNull(RelaySources.JshisQuery(WebUrl.ParseQuery($"{GetMap}&EXTRA=1")));
        var path = RelaySources.All["jshis"].Path;
        Assert.IsTrue(path.IsMatch("pshm/Y2024"));
        Assert.IsTrue(path.IsMatch("sstrct/V4"));
        Assert.IsFalse(path.IsMatch("pshm/Y2024/x"));
    }

    [TestMethod]
    public async Task JSHISは全体の上限より長く覚えブラウザには全体の上限まで()
    {
        var up = Up((_, _) => Png());
        var c = new Clock();
        var r = Make(up, RelaySources.All, c, maxTtl: 86_400);
        Task<RelayResponse> Get() => r.Handle("jshis", "pshm/Y2024", WebUrl.ParseQuery(GetMap), H());
        Assert.AreEqual("private, max-age=86400", (await Get()).Header("cache-control"));
        Assert.AreEqual($"https://www.j-shis.bosai.go.jp/map/wms/pshm/Y2024?{GetMap}", up.Calls[0].Url);
        c.Add(10 * 86_400_000L);
        Assert.AreEqual("hit", (await Get()).Header("x-relay"));
        Assert.HasCount(1, up.Calls);
        await r.PurgeAsync("jshis");
        Assert.AreEqual(0, (await r.StatsAsync()).Entries);
        await Get();
        Assert.HasCount(2, up.Calls);
    }

    [TestMethod]
    public async Task JSHISの画像でないものは覚えず落ちたのと同じに数える()
    {
        var r = Make(Up((_, _) => Res(200, "<html>", ("content-type", "text/html; charset=UTF-8"))), RelaySources.All);
        Assert.AreEqual(502, (await r.Handle("jshis", "pshm/Y2024", WebUrl.ParseQuery(GetMap), H())).Status);
        Assert.AreEqual(0, (await r.StatsAsync()).Entries);
        Assert.AreEqual("failing", Stat(r, "jshis").State);
    }
}

static class ValueTaskExtensions
{
    public static ValueTask AsUntyped(this ValueTask<bool> t) => t.IsCompletedSuccessfully ? ValueTask.CompletedTask : new ValueTask(t.AsTask());
}

static class RelayTestExtensions
{
    /// <summary>見る人が取り消さない要求</summary>
    public static Task<RelayResponse> Handle(this Relay r, string source, string path, IReadOnlyList<KeyValuePair<string, string>> query, Func<string, string?> header) =>
        r.HandleAsync(source, path, query, header, CancellationToken.None);
}
