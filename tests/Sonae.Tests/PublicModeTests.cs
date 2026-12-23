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

    async Task<Server> Start(bool open = true, Voicevox? voice = null, TimeProvider? time = null, string front = "", PushKit.FakeHttp? push = null)
    {
        var jwk = Vapid.NewPrivateJwk();
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        var settings = new Settings
        {
            DataDir = dir,
            Urls = "http://127.0.0.1:0",
            ReceiveOff = true,
            Public = open,
            AuthDisabledRequested = !open,
            FrontSecret = front,
            Env = name => push is null ? null : name switch { "VAPID_PRIVATE_JWK" => jwk, "PUBLIC_URL" => "https://s.example", _ => null },
        };
        var app = App.Build(settings, b =>
        {
            if (time is not null) b.Services.AddSingleton(time);
            if (voice is not null) b.Services.AddSingleton(new Speech(voice));
            if (push is not null) b.Services.AddSingleton(sp => new Notifiers(sp.GetRequiredService<Database>(), settings, new HttpClient(push)));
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
            ("POST", "/api/push"), ("PATCH", "/api/push"), ("POST", "/api/push/test"), ("GET", "/api/webhooks"), ("POST", "/api/webhooks"),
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
        Assert.Contains("緊急地震速報も通知も、届かないことや遅れることがあります", page);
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

    /// <summary>同じ道の、いろいろな書き方。大文字・末尾や途中の /・% の符号化・.. ・絶対の URL</summary>
    internal static IEnumerable<string> Ways(string p)
    {
        var (head, tail) = (p[..p.LastIndexOf('/')], p[(p.LastIndexOf('/') + 1)..]);
        var coded = $"%{(int)tail[0]:x2}{tail[1..]}";
        return
        [
            p, $"{p}/", $"{p}//", $"/{p}", $"{head}//{tail}", p.ToUpperInvariant(), $"{p.ToUpperInvariant()}/", $"{head}/{coded}", $"{head}/{coded}/",
            $"{head}%2F{tail}", $"{head}\\{tail}", $"{head}/./{tail}", $"/x/..{p}", $"/%2e%2e{p}", $"{p}/x/..", $"{p};a=1", $"{p}%00", $"{p}?a=1",
            $"http://127.0.0.1{p}", $"http://127.0.0.1/{p}",
        ];
    }

    /// <summary>書いたとおりのパスで送る (HttpClient はパスを直してしまう)。答えの番号を返す</summary>
    async Task<int> Raw(Server s, string method, string target)
    {
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(s.Http.BaseAddress!.Host, s.Http.BaseAddress.Port, TestContext.CancellationToken);
        var stream = tcp.GetStream();
        var body = method is "GET" or "HEAD" ? "" : "content-type: application/json\r\ncontent-length: 2\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"{method} {target} HTTP/1.1\r\nhost: 127.0.0.1\r\nconnection: close\r\n{body}\r\n{(body.Length > 0 ? "{}" : "")}"), TestContext.CancellationToken);
        using var reader = new StreamReader(stream);
        return int.Parse((await reader.ReadLineAsync(TestContext.CancellationToken))!.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public async Task 閉じた道はどう書いても開かない()
    {
        await using var s = await Start();
        foreach (var path in new[] { "/api/push/away", "/api/push/test", "/api/webhooks", "/api/webhooks/test", "/api/settings", "/api/settings/push", "/auth/login", "/auth/logout" })
            foreach (var method in new[] { "GET", "POST", "PUT", "DELETE", "put" })
                foreach (var way in Ways(path))
                    // 308 は末尾の / を外した先へ送るだけ
                    Assert.Contains(await Raw(s, method, way), new[] { 400, 404, 308 }, $"{method} {way}");
    }

    static string Registration(Subscription s, string endpoint, string prefs = "{}") =>
        $$"""{"subscription":{"endpoint":"{{endpoint}}","keys":{"p256dh":"{{s.P256dh}}","auth":"{{s.Auth}}"} },"prefs":{{prefs}},"label":"Chrome"}""";

    async Task<(HttpStatusCode Status, string Body)> Push(Server s, string method, string json)
    {
        using var r = new HttpRequestMessage(new HttpMethod(method), "/api/push") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        r.Headers.TryAddWithoutValidation("accept", "application/json");
        using var res = await s.Http.SendAsync(r, TestContext.CancellationToken);
        return (res.StatusCode, await res.Content.ReadAsStringAsync(TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task 通知は届く宛先だけを名前なしで預かりほかの人には見せない()
    {
        const string mine = "https://fcm.googleapis.com/fcm/send/mine", other = "https://fcm.googleapis.com/fcm/send/other";
        var http = new PushKit.FakeHttp(url => url.EndsWith("/fake", StringComparison.Ordinal) ? HttpStatusCode.NotFound : HttpStatusCode.Created);
        await using var s = await Start(push: http);
        var sub = PushKit.Subscription(mine);
        var pusher = s.App.Services.GetRequiredService<Notifiers>().Pusher!;

        // 作り物の宛先と、配信サービスでない宛先
        Assert.AreEqual(HttpStatusCode.BadRequest, (await Push(s, "PUT", Registration(sub, "https://fcm.googleapis.com/fcm/send/fake"))).Status);
        foreach (var bad in new[] { "https://evil.example/x", "http://fcm.googleapis.com/x", "https://fcm.googleapis.com:8443/x", "https://fcm.googleapis.com.evil.example/x", "https://127.0.0.1/x" })
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Push(s, "PUT", Registration(sub, bad))).Status, bad);
        Assert.HasCount(1, http.Calls);
        Assert.IsEmpty(pusher.List());

        const string prefs = """{"home":{"code":"1310100","name":"東京都千代田区"},"places":[{"code":"1020100","name":"群馬県前橋市","label":"実家"}]}""";
        Assert.AreEqual(HttpStatusCode.OK, (await Push(s, "PUT", Registration(sub, mine, prefs))).Status);
        Assert.AreEqual(HttpStatusCode.OK, (await Push(s, "PUT", Registration(PushKit.Subscription(other), other))).Status);
        // 条件を替えたときは、試しの通知を送らない
        Assert.AreEqual(HttpStatusCode.OK, (await Push(s, "PUT", Registration(sub, mine, prefs))).Status);
        Assert.HasCount(3, http.Calls);
        var kept = pusher.List().Single(x => x.Endpoint == mine);
        Assert.AreEqual("", kept.Label);
        Assert.IsNull(kept.Prefs.Places.Single().Label);

        // 一覧は誰にも出さない
        var got = await (await Send(s, "/api/push")).Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains("\"subscriptions\":[]", got);
        Assert.DoesNotContain("fcm", got);
        // 消せるのは endpoint を知っているものだけ
        Assert.AreEqual("""{"ok":false}""", (await Push(s, "DELETE", """{"endpoint":"https://fcm.googleapis.com/fcm/send/min"}""")).Body);
        Assert.AreEqual("""{"ok":true}""", (await Push(s, "DELETE", $$"""{"endpoint":"{{mine}}"}""")).Body);
        Assert.AreEqual(other, pusher.List().Single().Endpoint);
        // 大きすぎる本文は読まない
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, (await Push(s, "PUT", new string(' ', PublicMode.BodyMax) + "{}")).Status);
        foreach (var way in Ways("/api/push").Skip(1).Where(w => !w.EndsWith("?a=1", StringComparison.Ordinal)))
            Assert.Contains(await Raw(s, "POST", way), new[] { 400, 404, 308 }, way);
    }

    [TestMethod]
    public async Task 断られ続けた購読だけを30日で消し配信サービスの障害では消さない()
    {
        const long day = 24 * 60 * 60_000;
        const string host = "https://fcm.googleapis.com/fcm/send/";
        var now = PushKit.Now;
        var bad = HttpStatusCode.Forbidden;
        var good = HttpStatusCode.Created;
        using var kit = new NotifyKit.TempDb();
        var http = new HttpClient(new PushKit.FakeHttp(url => url.EndsWith("/good", StringComparison.Ordinal) ? good : bad));
        Pusher New(Func<Notice, Notice?>? shape) => new(kit.Db, PushKit.Vapid(), http, () => now, shape);
        var pusher = New(PublicMode.ForPush);
        void Add(string name) => pusher.Save(host + name, PushKit.Subscription(host + name), PushPrefs.Default, "");
        List<string> Left() => [.. pusher.List().Select(s => s.Endpoint[host.Length..]).Order()];
        async Task Send(params string[] names)
        {
            foreach (var s in pusher.List().Where(s => names.Contains(s.Endpoint[host.Length..])))
                await pusher.SendAsync(s, new PushPayload("t", "b", "g", "/", false, false, now), 60, "normal");
        }
        foreach (var n in new[] { "good", "bad", "idle", "back" }) Add(n);

        await Send("bad", "back", "good");
        now += 29 * day;
        await Send("bad", "back", "good");
        // 預かっていない宛先は覚えない
        await pusher.SendAsync(PushKit.Subscription(host + "stranger"), new PushPayload("t", "b", "g", "/", false, false, now), 60, "normal");
        Assert.AreEqual(2, pusher.RefusedCount);
        // 起動し直しても、断られ始めた時刻は残る。1 度届いたら数え直す
        pusher = New(PublicMode.ForPush);
        bad = HttpStatusCode.Created;
        await Send("back");
        bad = HttpStatusCode.Forbidden;
        now += 2 * day;

        // 配信サービスの障害 (どれも失敗) と、鍵の間違い (どれも断られる)
        foreach (var down in new[] { HttpStatusCode.ServiceUnavailable, HttpStatusCode.TooManyRequests, HttpStatusCode.Unauthorized })
        {
            (good, bad) = (down, down);
            await Send("good", "bad", "back", "idle");
            Assert.AreSequenceEqual(["back", "bad", "good", "idle"], Left(), down.ToString());
        }
        // ほかの人に届いているのに断られ続けているものだけを消す
        (good, bad) = (HttpStatusCode.Created, HttpStatusCode.ServiceUnavailable);
        await Send("good", "bad");
        Assert.AreSequenceEqual(["back", "bad", "good", "idle"], Left());
        bad = HttpStatusCode.Forbidden;
        await Send("good", "bad", "back");
        Assert.AreSequenceEqual(["back", "good", "idle"], Left());
        // 送っていなければ、いつまでも消えない
        now += 400 * day;
        await Send("good");
        Assert.AreSequenceEqual(["back", "good", "idle"], Left());

        // 家族用は消さない
        pusher = New(null);
        for (var i = 0; i < 5; i++, now += 20 * day) await Send("good", "back");
        Assert.AreSequenceEqual(["back", "good", "idle"], Left());
    }

    [TestMethod]
    public void 緊急地震速報の通知は警報と取消だけで予測震度を書かず1分で捨てる()
    {
        static Notice? Of(Func<Eew, Eew> f) => PublicMode.ForPush(Notify.NoticeOf(PushKit.Eew(f), PushKit.Now)!);
        Assert.IsNull(Of(e => e));
        var n = Of(e => e with { Kind = "warning", MaxInt = "6-", WarnAreas = ["茨城県南部", "千葉県北西部"] })!;
        Assert.AreEqual("緊急地震速報 (警報) 強い揺れに警戒", n.Title);
        Assert.AreEqual("茨城県南部で地震。強い揺れに警戒してください。公式の配信ではなく、遅れたり届かなかったりします。\n対象: 茨城県南部・千葉県北西部", n.Body);
        Assert.AreEqual(n.At + 60_000, n.Expires);
        Assert.IsTrue(Of(e => e with { Cancelled = true })!.Closing);
        foreach (var status in new[] { "training", "test" }) Assert.IsNull(Notify.NoticeOf(PushKit.Eew(e => e with { Status = status, Kind = "warning" }), PushKit.Now));
    }

    [TestMethod]
    public async Task 受けた緊急地震速報の警報が登録した端末に届く()
    {
        const string to = "https://fcm.googleapis.com/fcm/send/a";
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var s = await Start(push: new PushKit.FakeHttp(url =>
        {
            sent.Enqueue(url);
            return HttpStatusCode.Created;
        }));
        s.App.Services.GetRequiredService<Notifiers>().Pusher!.Save(to, PushKit.Subscription(to), PushPrefs.Default with { Eew = "everywhere" }, "");
        var receiver = s.App.Services.GetRequiredService<Receiver>();
        receiver.StartNotify();
        void Emit(string id, string kind) => receiver.Emit(new Incoming
        {
            Source = "wolfx",
            Key = id,
            Code = "jma_eew",
            Items =
            [
                new EewItem(new EewReport
                {
                    Source = "wolfx",
                    EventId = id,
                    Serial = 1,
                    IssuedAt = DateTimeOffset.UtcNow.ToString("O"),
                    Kind = kind,
                    Final = false,
                    Cancelled = false,
                    Status = "normal",
                    Assumed = false,
                    Hypocenter = new Hypocenter { Name = "茨城県南部" },
                    Magnitude = 6.5,
                    WarnAreas = kind == "warning" ? ["茨城県南部"] : [],
                }),
            ],
        });
        Emit("20261114090800", "forecast");
        Emit("20261114090900", "warning");
        for (var i = 0; i < 100 && sent.IsEmpty; i++) await Task.Delay(50, TestContext.CancellationToken);
        await Task.Delay(200, TestContext.CancellationToken);
        Assert.AreSequenceEqual([to], sent.ToArray());
    }

    [TestMethod]
    public async Task 前段の合言葉はパスをどう書いても要る()
    {
        await using var s = await Start(front: "aikotoba");
        foreach (var path in new[] { "/api/page", "/api/stream", "/relay/gsi", "/terms", "/service-worker.js" })
            foreach (var way in Ways(path)) Assert.Contains(await Raw(s, "GET", way), new[] { 400, 403 }, way);
        Assert.AreEqual(200, await Raw(s, "GET", "/health"));
        Assert.AreEqual(403, await Raw(s, "GET", "/HEALTH"));
    }
}
