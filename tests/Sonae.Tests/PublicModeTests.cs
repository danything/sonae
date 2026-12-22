using System.Net;
using System.Text;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Sonae.Model;

namespace Sonae.Tests;

/// <summary>公開モード (SONAE_PUBLIC=on): 開ける道・出さないもの・集中への上限。本物の Kestrel を空いているポートで立てて叩く</summary>
[TestClass]
public sealed class PublicModeTests
{
    public TestContext TestContext { get; set; } = null!;

    sealed class Server : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }
        public required string Dir { get; init; }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
            SqliteConnection.ClearAllPools();
            await TempDir.DeleteAsync(Dir);
        }
    }

    async Task<Server> Start(PublicLimits? limits = null, bool open = true, Voicevox? voice = null, TimeProvider? time = null, string front = "")
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        var settings = new Settings
        {
            DataDir = dir,
            Urls = "http://127.0.0.1:0",
            ReceiveOff = true,
            Public = open,
            AuthDisabledRequested = !open,
            PublicLimits = limits ?? new(),
            FrontSecret = front,
            Trust = TrustConfig.From(k => k == "TRUSTED_PROXIES" ? "127.0.0.1, 173.245.48.0/20" : null),
        };
        var app = App.Build(settings, b =>
        {
            if (time is not null) b.Services.AddSingleton(time);
            if (voice is not null) b.Services.AddSingleton(new Speech(voice));
        });
        await app.StartAsync(TestContext.CancellationToken);
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        return new Server { App = app, Http = http, Dir = dir };
    }

    async Task<HttpResponseMessage> Send(Server s, string path, string method = "GET", string? forwarded = null, string? site = null)
    {
        var r = new HttpRequestMessage(new HttpMethod(method), path);
        if (forwarded is not null) r.Headers.TryAddWithoutValidation("x-forwarded-for", forwarded);
        if (site is not null) r.Headers.TryAddWithoutValidation("sec-fetch-site", site);
        if (method is not ("GET" or "HEAD")) r.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        return await s.Http.SendAsync(r, HttpCompletionOption.ResponseHeadersRead, TestContext.CancellationToken);
    }

    static string? CacheOf(HttpResponseMessage r) => r.Headers.NonValidated.TryGetValues("cache-control", out var v) ? v.ToString() : null;

    [TestMethod]
    public async Task ログイン無しで見られて書き込みとログインの道は無い()
    {
        await using var s = await Start();
        foreach (var path in new[] { "/", "/api/page", "/terms", "/privacy", "/health", "/api/livecams" })
            Assert.AreEqual(HttpStatusCode.OK, (await Send(s, path)).StatusCode, path);
        foreach (var (method, path) in new[]
        {
            ("GET", "/api/push"), ("POST", "/api/push"), ("DELETE", "/api/push"), ("GET", "/api/webhooks"), ("POST", "/api/webhooks"),
            ("PUT", "/api/push/away"), ("PUT", "/api/settings"), ("DELETE", "/api/settings"),
            ("PUT", "/api/speech"), ("POST", "/api/speech"), ("GET", "/auth/login"), ("POST", "/auth/logout"), ("GET", "/relay-status"),
        })
            Assert.IsTrue((await Send(s, path, method)).StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"{method} {path}");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await Send(s, "/api/page", site: "cross-site")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await Send(s, "/", site: "cross-site")).StatusCode);
    }

    [TestMethod]
    public async Task 登録した道は開けると決めたもののほか全部404()
    {
        await using var s = await Start();
        var routes = s.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.DisplayName != App.NotFound)
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(m => (Method: m, Path: "/" + e.RoutePattern.RawText!.TrimStart('/'))))
            .Where(r => !PublicMode.Opens(r.Method, r.Path) && !r.Path.Contains('{'));
        var seen = 0;
        foreach (var (method, path) in routes)
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, path, method)).StatusCode, $"{method} {path}");
            seen++;
        }
        Assert.IsGreaterThan(5, seen);
    }

    [TestMethod]
    public async Task 画面は断り書きを出し切ったものを出さない()
    {
        await using var s = await Start();
        var page = await (await Send(s, "/")).Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains("<html lang=\"ja\" data-public=\"\">", page);
        Assert.Contains("data-testid=\"public-note\"", page);
        Assert.Contains("緊急地震速報も、届かないことや遅れることがあります", page);
        Assert.Contains("data-dialog-open=\"kmoni\"", page);
        foreach (var gone in new[] { "TREM-net", "SeisJS", "J-SHIS", "合同会社プリオリス" }) Assert.DoesNotContain(gone, page, gone);
        Assert.AreEqual("public, max-age=0, s-maxage=5, no-transform", CacheOf(await Send(s, "/")));

        await using var home = await Start(open: false);
        var family = await (await Send(home, "/")).Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains("<html lang=\"ja\">", family);
        Assert.DoesNotContain("public-note\"", family);
        foreach (var kept in new[] { "TREM-net", "SeisJS", "J-SHIS", "合同会社プリオリス" }) Assert.Contains(kept, family, kept);
        Assert.DoesNotContain("s-maxage", CacheOf(await Send(home, "/")) ?? "");
    }

    [TestMethod]
    public async Task 誰が見ても同じ分は別のURLでCDNに覚えさせる()
    {
        await using var s = await Start();
        async Task<System.Text.Json.JsonElement> Read(string path) =>
            System.Text.Json.JsonDocument.Parse(await (await Send(s, path)).Content.ReadAsStringAsync(TestContext.CancellationToken)).RootElement;

        var page = (await Read("/api/page?view=1&home=1310100,130000,130010")).GetProperty("snapshot");
        Assert.AreSequenceEqual(["lastSeq", "statuses", "relay"], page.EnumerateObject().Select(p => p.Name));
        var seq = page.GetProperty("lastSeq").GetInt64();
        var common = await Read($"/api/snapshot?seq={seq}");
        Assert.AreEqual(seq, common.GetProperty("lastSeq").GetInt64());
        Assert.IsTrue(common.TryGetProperty("quakes", out _));
        Assert.AreEqual("public, max-age=60, no-transform", CacheOf(await Send(s, $"/api/snapshot?seq={seq}")));
        // まだ無い番号の答えは、どこにも覚えさせない
        foreach (var early in new[] { $"?seq={seq + 1}", "?seq=x", "" })
        {
            Assert.AreEqual("no-store", CacheOf(await Send(s, $"/api/snapshot{early}")), early);
            Assert.IsNull((await Send(s, $"/api/snapshot{early}")).Headers.Age, early);
        }
        Assert.IsNotNull((await Send(s, $"/api/snapshot?seq={seq}")).Headers.Age);

        await using var home = await Start(open: false);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(home, "/api/snapshot")).StatusCode);
        Assert.Contains("\"quakes\":", await (await Send(home, "/api/page")).Content.ReadAsStringAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    [DataRow(null, HttpStatusCode.Forbidden)]
    [DataRow("aiko", HttpStatusCode.Forbidden)]
    [DataRow("aikotoba", HttpStatusCode.OK)]
    public async Task 合言葉を決めたら前段を通ったものだけを受ける(string? sent, HttpStatusCode want)
    {
        await using var s = await Start(front: "aikotoba");
        if (sent is not null) s.Http.DefaultRequestHeaders.Add(PublicGate.FrontHeader, sent);
        foreach (var path in new[] { "/", "/api/page", "/terms" }) Assert.AreEqual(want, (await Send(s, path)).StatusCode, path);
        Assert.AreEqual(HttpStatusCode.OK, (await Send(s, "/health")).StatusCode);
    }

    sealed class Later : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddMinutes(10);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task 緊急地震速報は出ている間だけ画面に要る項目で渡し終わっても一覧には残す(bool ended)
    {
        await using var s = await Start(time: ended ? new Later() : null);
        var at = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        // 使い回している材料があっても、受けたらすぐ読み直す
        await Send(s, "/api/page");
        s.App.Services.GetRequiredService<Store>().Ingest(new()
        {
            Source = "wolfx",
            Key = "k1",
            Code = "jma_eew",
            Items = [new EewItem(new()
            {
                EventId = "20261222090000", Serial = 1, IssuedAt = at, Kind = "forecast", Final = true, Cancelled = false, Status = "normal",
                Assumed = false, OriginTime = at, Hypocenter = new() { Name = "相模湾", Lat = 35, Lon = 139, DepthKm = 10 }, Magnitude = 5,
                AreaInts = [new() { Name = "神奈川県西部", Upper = "4" }], WarnAreas = [], Source = "wolfx",
            })],
        });
        using var json = System.Text.Json.JsonDocument.Parse(
            await (await Send(s, "/api/page?view=1")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        var history = json.RootElement.GetProperty("eewHistory");
        Assert.AreEqual(ended ? 0 : 1, history.GetArrayLength());
        Assert.Contains("相模湾", json.RootElement.GetProperty("view").GetRawText());
        if (ended) return;
        Assert.IsTrue(history[0].TryGetProperty("originTime", out _));
        Assert.IsFalse(history[0].TryGetProperty("areaInts", out var ints) && ints.ValueKind != System.Text.Json.JsonValueKind.Null);
    }

    [TestMethod]
    public async Task IPごとの上限は書き足したXForwardedForで逃げられない()
    {
        await using var s = await Start(new() { Page = (2, 1) });
        // Cloudflare は、届いた値の右に本当の接続元を足す
        Task<HttpResponseMessage> From(string forged, string real) => Send(s, "/terms", forwarded: $"{forged}, {real}, 173.245.48.9");
        Assert.AreEqual(HttpStatusCode.OK, (await From("198.51.100.1", "203.0.113.5")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await From("198.51.100.2", "203.0.113.5")).StatusCode);
        var over = await From("198.51.100.3", "203.0.113.5");
        Assert.AreEqual(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.AreEqual("no-store", CacheOf(over));
        Assert.IsNotNull(over.Headers.RetryAfter);
        Assert.AreEqual(HttpStatusCode.OK, (await From("198.51.100.1", "203.0.113.6")).StatusCode);
        // 接続元が分からないときは、全員を 1 人に数えない
        for (var i = 0; i < 5; i++) Assert.AreEqual(HttpStatusCode.OK, (await Send(s, "/terms")).StatusCode);
    }

    [TestMethod]
    public async Task SSEが満員なら分かる形で閉じ空いたら入れる()
    {
        await using var s = await Start(new() { Streams = 1 });
        var first = await Send(s, "/api/stream");
        Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);
        var second = await Send(s, "/api/stream");
        Assert.AreEqual(HttpStatusCode.OK, second.StatusCode);
        Assert.Contains("event: full", await second.Content.ReadAsStringAsync(TestContext.CancellationToken));
        first.Dispose();
        for (var i = 0; ; i++)
        {
            using var again = await Send(s, "/api/stream");
            using var reader = new StreamReader(await again.Content.ReadAsStreamAsync(TestContext.CancellationToken));
            var head = "";
            for (var n = 0; n < 4 && await reader.ReadLineAsync(TestContext.CancellationToken) is { } line; n++) head += line + "\n";
            if (!head.Contains("event: full")) break;
            Assert.IsLessThan(100, i, "空いても入れない");
            await Task.Delay(50, TestContext.CancellationToken);
        }
    }

    [TestMethod]
    public async Task 音は既定の声だけをGETで返しCDNに覚えさせる()
    {
        var v = new Voicevox("http://vv:50021", new HttpClient(new FakeEngine()), now: () => PushKit.Now, shared: true);
        Assert.IsTrue(await v.Check());
        await using var s = await Start(voice: v);
        Assert.AreEqual("""{"available":true,"defaultSpeaker":21,"voice":21,"voices":[{"id":21,"name":"剣崎雌雄","style":"ノーマル"}],"rev":"REV"}""".Replace("REV", SpeechParts.KeyOf("0.26.1", 21), StringComparison.Ordinal),
            await (await Send(s, "/api/speech")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        var wav = await Send(s, "/api/speech?voice=52&text=" + Uri.EscapeDataString(Readout.Sample));
        Assert.AreEqual(HttpStatusCode.OK, wav.StatusCode);
        Assert.AreEqual("public, max-age=86400", CacheOf(wav));
        Assert.AreEqual($"21:{Readout.Sample}", await wav.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, "/api/speech?text=" + Uri.EscapeDataString("勝手な文です。"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, "/api/speech", "POST")).StatusCode);
    }

    /// <summary>合成を、合図が来るまで止める</summary>
    sealed class Held(HttpMessageHandler inner, Task go) : DelegatingHandler(inner)
    {
        public readonly TaskCompletionSource Started = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/synthesis")
            {
                Started.TrySetResult();
                await go;
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    [TestMethod]
    public async Task 緊急地震速報の文は待っている気象の文より先に合成する()
    {
        var go = new TaskCompletionSource();
        var e = new FakeEngine();
        var held = new Held(e, go.Task);
        var v = new Voicevox("http://vv:50021", new HttpClient(held), now: () => PushKit.Now, shared: true);
        Assert.IsTrue(await v.Check());
        await held.Started.Task;
        var weather = v.Audio(21, "厚木市には、大雨警報が出ています。");
        v.Handle(PushKit.Eew(x => x with { Kind = "warning", Hypocenter = new Hypocenter { Name = "相模湾" }, WarnAreas = ["神奈川"] }));
        go.SetResult();
        await weather;
        var made = e.Made.ToList();
        Assert.IsGreaterThan(made.FindIndex(x => x.Contains("相模湾")), made.FindIndex(x => x.Contains("厚木市")));
        Assert.IsTrue(made.Exists(x => x.Contains("相模湾")));
    }

    [TestMethod]
    public void 出さない源と渡さない項目()
    {
        Assert.IsFalse(PublicMode.Relays.ContainsKey("jshis"));
        Assert.HasCount(RelaySources.All.Count - 1, PublicMode.Relays);
        Assert.IsTrue(PublicMode.Relays["gsi-search"].Store);
        Assert.IsFalse(RelaySources.All["gsi-search"].Store);
        Assert.IsNull(RelaySources.All["gsi-search"].PerMinute);
    }

    [TestMethod]
    public void 緊急地震速報は画面に要る形だけを渡しP2Pの分は受けない()
    {
        var hypocenter = new Hypocenter { Name = "能登半島沖", Lat = 37.5, Lon = 137.2 };
        var eew = new Eew
        {
            EventId = "1",
            Serial = 1,
            IssuedAt = "2026-12-22T00:00:00Z",
            Kind = "warning",
            Final = false,
            Cancelled = false,
            Status = "normal",
            Assumed = false,
            OriginTime = "2026-12-22T00:00:00Z",
            Hypocenter = hypocenter,
            Magnitude = 6,
            MaxInt = "5-",
            AreaInts = [],
            WarnAreas = ["石川県"],
            Sources = ["wolfx"],
            UpdatedAt = "2026-12-22T00:00:00Z",
        };
        var slim = PublicMode.Slim(eew);
        // 揺れの広がりの円を描くのに要る
        Assert.AreEqual(eew.OriginTime, slim.OriginTime);
        Assert.IsNull(slim.AreaInts);
        Assert.AreEqual(eew.MaxInt, slim.MaxInt);
        Assert.AreEqual(hypocenter, slim.Hypocenter);
        static EewItem From(string source) => new(new()
        {
            EventId = "1",
            Serial = 1,
            IssuedAt = "2026-12-22T00:00:00Z",
            Kind = "warning",
            Final = false,
            Cancelled = false,
            Status = "normal",
            Assumed = false,
            WarnAreas = [],
            Source = source,
        });
        Assert.IsTrue(PublicMode.Accepts(From("wolfx")));
        Assert.IsFalse(PublicMode.Accepts(From("p2p")));
    }

    [TestMethod]
    [DataRow("203.0.113.5", "203.0.113.5")]
    [DataRow("2001:db8:1:2:3:4:5:6", "2001:db8:1:2:0:0:0:0")]
    public void IPv6は1軒の単位でまとめる(string ip, string want) => Assert.AreEqual(want, Address.Site(ip));
}
