using System.Net;
using System.Text;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Sonae.Model;
using Sonae.Sources;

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

    async Task<Server> Start(bool open = true, Voicevox? voice = null, TimeProvider? time = null, PushKit.FakeHttp? push = null)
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
            ("DELETE", "/api/push/away"), ("PUT", "/api/settings"), ("DELETE", "/api/settings"),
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
        foreach (var gone in new[] { "TREM-net", "J-SHIS", "合同会社プリオリス" }) Assert.DoesNotContain(gone, page, gone);
        Assert.Contains("Wolfx Project (SeisJS)</a>", page);
        Assert.Contains("有志の観測点の揺れ (非公式)", page);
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

    sealed class Later : TimeProvider
    {
        public TimeSpan Ahead = TimeSpan.FromMinutes(10);
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Ahead;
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
    public async Task 材料は新しいものを受けるまで使い回し終わった緊急地震速報は残さない()
    {
        var time = new Later { Ahead = TimeSpan.Zero };
        await using var s = await Start(time: time);
        var shared = s.App.Services.GetRequiredService<SharedPage>();
        var first = shared.Get();
        time.Ahead = TimeSpan.FromMinutes(1);
        Assert.AreSame(first, shared.Get());
        // 並べる期間の端のために、10 分で作り直す
        time.Ahead = TimeSpan.FromMinutes(11);
        Assert.AreNotSame(first, shared.Get());

        // 受けたらすぐ、出ている緊急地震速報を入れて作り直す
        time.Ahead = TimeSpan.Zero;
        var at = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        s.App.Services.GetRequiredService<Store>().Ingest(new()
        {
            Source = "wolfx",
            Key = "k1",
            Code = "jma_eew",
            Items = [new EewItem(new()
            {
                EventId = "20261222090000", Serial = 1, IssuedAt = at, Kind = "forecast", Final = true, Cancelled = false, Status = "normal",
                Assumed = false, OriginTime = at, Hypocenter = new() { Name = "相模湾", Lat = 35, Lon = 139, DepthKm = 10 }, Magnitude = 5,
                AreaInts = [], WarnAreas = [], Source = "wolfx",
            })],
        });
        var active = shared.Get();
        Assert.Contains("相模湾", active.Snapshot);
        time.Ahead = TimeSpan.FromSeconds(6);
        Assert.AreNotSame(active, shared.Get());
        // 新しいものが無くても、出てから 3 分で外す
        time.Ahead = TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(5);
        Assert.DoesNotContain("相模湾", shared.Get().Snapshot);
    }

    [TestMethod]
    public async Task 受けたら材料を裏で先に作る()
    {
        await using var s = await Start();
        var shared = s.App.Services.GetRequiredService<SharedPage>();
        async Task Kept(long seq)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            while (shared.Kept?.LastSeq != seq) await Task.Delay(20, limit.Token);
        }
        // 起動したとき
        await Kept(0);
        s.App.Services.GetRequiredService<Database>().Use(c => Sql.Run(c, "INSERT INTO events (at, type, key, data) VALUES ('2026-12-27T00:00:00Z', 'quake', 'q', '{}')"));
        s.App.Services.GetRequiredService<Broker>().Publish(new SonaeEvent(1, "quake", "{}"));
        await Kept(1);
    }

    [TestMethod]
    public async Task 音をGETで返しCDNに覚えさせる()
    {
        var v = new Voicevox(new FakeEngine(), () => PushKit.Now, shared: true);
        Assert.IsTrue(await v.Check());
        await using var s = await Start(voice: v);
        Assert.EndsWith($"\"rev\":\"{SpeechParts.KeyOf("1")}\"}}", await (await Send(s, "/api/speech")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        var wav = await Send(s, "/api/speech?rev=a1&text=" + Uri.EscapeDataString(Readout.Sample));
        Assert.AreEqual(HttpStatusCode.OK, wav.StatusCode);
        Assert.AreEqual("public, max-age=86400", CacheOf(wav));
        Assert.AreSequenceEqual(FakeEngine.Wav(Readout.Sample), await wav.Content.ReadAsByteArrayAsync(TestContext.CancellationToken));
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, "/api/speech?text=" + Uri.EscapeDataString("勝手な文です。"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, "/api/speech", "POST")).StatusCode);
    }

    [TestMethod]
    public async Task 緊急地震速報の文は待っている気象の文より先に合成する()
    {
        var e = new FakeEngine { HoldAt = Readout.FixedTexts[0] };
        var v = new Voicevox(e, () => PushKit.Now, shared: true);
        Assert.IsTrue(await v.Check());
        await e.Reached.Task;
        var weather = v.Audio("厚木市には、大雨警報が出ています。");
        v.Handle(PushKit.Eew(x => x with { Kind = "warning", Hypocenter = new Hypocenter { Name = "相模湾" }, WarnAreas = ["神奈川"] }));
        e.Release.SetResult();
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
    public void 緊急地震速報は画面に要る形だけを渡す()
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
        foreach (var path in new[] { "/api/push/test", "/api/webhooks", "/api/webhooks/test", "/api/settings", "/api/settings/push", "/auth/login", "/auth/logout" })
            foreach (var method in new[] { "GET", "POST", "PUT", "DELETE", "put" })
                foreach (var way in Ways(path))
                    // 308 は末尾の / を外した先へ送るだけ
                    Assert.Contains(await Raw(s, method, way), new[] { 400, 404, 308 }, $"{method} {way}");
    }

    static string Registration(Subscription s, string endpoint, string prefs = "{}") =>
        $$"""{"subscription":{"endpoint":"{{endpoint}}","keys":{"p256dh":"{{s.P256dh}}","auth":"{{s.Auth}}"} },"prefs":{{prefs}},"label":"Chrome"}""";

    async Task<(HttpStatusCode Status, string Body)> Push(Server s, string method, string json, string path = "/api/push")
    {
        using var r = new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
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
    public async Task お出かけ先は押した端末だけに効き市町村と期限だけを預かる()
    {
        const string mine = "https://fcm.googleapis.com/fcm/send/mine", other = "https://fcm.googleapis.com/fcm/send/other";
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var s = await Start(push: new PushKit.FakeHttp(url =>
        {
            sent.Enqueue(url);
            return HttpStatusCode.Created;
        }));
        var pusher = s.App.Services.GetRequiredService<Notifiers>().Pusher!;
        var db = s.App.Services.GetRequiredService<Database>();
        const string prefs = """{"home":{"code":"1310100","name":"東京都千代田区"},"eew":"nearby"}""";
        foreach (var ep in new[] { mine, other })
            Assert.AreEqual(HttpStatusCode.OK, (await Push(s, "PUT", Registration(PushKit.Subscription(ep), ep, prefs))).Status);
        sent.Clear();
        var until = Pusher.AwayUntil(Time.NowMs());
        Task<(HttpStatusCode Status, string Body)> Away(string ep, string place) =>
            Push(s, "PUT", $$"""{"endpoint":"{{ep}}","place":{{place}},"until":{{until}},"lat":43.8123,"lon":142.4567}""", "/api/push/away");
        const string here = """{"code":"0120400","name":"北海道旭川市","quake":{"code":"012","name":"上川地方北部"},"label":"実家","lat":43.8123,"lon":142.4567}""";

        // 登録していない宛先には付けない
        Assert.AreEqual(HttpStatusCode.NotFound, (await Away(mine + "x", here)).Status);
        Assert.AreEqual(HttpStatusCode.OK, (await Away(mine, here)).Status);
        // 緯度・経度と名前は、行のどこにも無い
        var row = db.Use(c => Sql.Text(c, "SELECT away || prefs || label || away_until FROM push_subscriptions WHERE endpoint = ?", mine))!;
        Assert.Contains("0120400", row);
        Assert.Contains(until.ToString(System.Globalization.CultureInfo.InvariantCulture), row);
        foreach (var no in new[] { "43.8", "142.4", "実家" }) Assert.DoesNotContain(no, row);
        Assert.IsNull(pusher.List().Single(x => x.Endpoint == other).Away);

        // 足した端末だけに届く
        async Task Warn(string id)
        {
            var e = PushKit.Eew(x => x with { EventId = id, Kind = "warning", WarnAreas = ["上川地方北部"], IssuedAt = DateTimeOffset.UtcNow.ToString("O") });
            await pusher.HandleAsync(e);
        }
        await Warn("20261225000001");
        Assert.AreSequenceEqual([mine], sent.ToArray());
        // 期限が過ぎたら、消す前でも届かない。消せば何も残らない
        db.Use(c => Sql.Run(c, "UPDATE push_subscriptions SET away_until = ? WHERE endpoint = ?", Time.NowMs() - 1, mine));
        await Warn("20261225000002");
        Assert.HasCount(1, sent);
        Assert.AreEqual(1, pusher.PruneAway());
        Assert.IsNull(db.Use(c => Sql.Text(c, "SELECT away FROM push_subscriptions WHERE endpoint = ?", mine)));
        // 自分で消す
        await Away(mine, here);
        Assert.AreEqual(HttpStatusCode.OK, (await Away(mine, "null")).Status);
        Assert.IsNull(pusher.List().Single(x => x.Endpoint == mine).Away);
    }

    [TestMethod]
    public async Task 断られ続けた購読だけを30日で消し配信サービスの障害では消さない()
    {
        const long day = 24 * 60 * 60_000;
        const string host = "https://fcm.googleapis.com/fcm/send/";
        var now = PushKit.Now;
        var bad = HttpStatusCode.Forbidden;
        var good = HttpStatusCode.Created;
        using var kit = new TempDb();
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

    /// <summary>公開モードの Web Push の形にした緊急地震速報。知らせないものは null</summary>
    static Notice? EewPush(Func<Eew, Eew> f) => Notify.NoticeOf(PushKit.Eew(f), PushKit.Now) is { } n ? PublicMode.ForPush(n) : null;

    [TestMethod]
    public void 緊急地震速報の通知は最大予測震度を気象庁の値のまま書き1分で捨てる()
    {
        const string unofficial = "公式の配信ではなく、遅れたり届かなかったりします。", note = " (気象庁の予測。±1 程度の誤差があります)。";
        var n = EewPush(e => e with { Kind = "warning", MaxInt = "6-", WarnAreas = ["茨城県南部", "千葉県北西部"] })!;
        Assert.AreEqual("緊急地震速報 (警報) 強い揺れに警戒", n.Title);
        Assert.AreEqual($"茨城県南部で地震。強い揺れに警戒してください。最大予測震度 6弱程度{note}{unofficial}\n対象: 茨城県南部・千葉県北西部", n.Body);
        Assert.AreEqual(n.At + 60_000, n.Expires);
        // 値が無ければ書かない
        Assert.AreEqual($"茨城県南部で地震。強い揺れに警戒してください。{unofficial}", EewPush(e => e with { Kind = "warning" })!.Body);
        var forecast = EewPush(e => e with { MaxInt = "4" })!;
        Assert.AreEqual("緊急地震速報 (予報)", forecast.Title);
        Assert.AreEqual($"茨城県南部で地震。最大予測震度 4程度{note}{unofficial}", forecast.Body);
        Assert.AreEqual(n.At + 60_000, forecast.Expires);
        Assert.IsTrue(EewPush(e => e with { Cancelled = true })!.Closing);
        foreach (var kind in new[] { "warning", "forecast" })
            foreach (var status in new[] { "training", "test" }) Assert.IsNull(EewPush(e => e with { Status = status, Kind = kind }));
    }

    [TestMethod]
    public void 予報は登録した地域に震度4以上の予測が出た人と小さい予報も選んだ人にだけ送る()
    {
        static Home At(string name) => PushKit.Tokyo with { Quake = new CodeName { Code = "0", Name = name } };
        var here = PushPrefs.Default with { Home = At("茨城県南部") };
        var who = new Dictionary<string, PushPrefs>
        {
            ["地域あり"] = here,
            ["地域だけ"] = here with { Eew = "nearby" },
            ["ほかの地域"] = PushPrefs.Default with { Home = At("宮城県北部"), Places = [At("茨城県南部") with { Code = "0820100" }] },
            ["地域なし"] = PushPrefs.Default,
            ["遠く"] = PushPrefs.Default with { Home = At("宮城県北部") },
            ["小さい予報も"] = PushPrefs.Default with { EewMinor = true },
            ["小さい予報も・地域だけ"] = here with { Eew = "nearby", EewMinor = true },
            ["知らせない"] = here with { Eew = "off", EewMinor = true },
        };
        using var kit = new TempDb();
        foreach (var k in who.Keys)
            kit.Db.Use(d => Sql.Run(d, "INSERT INTO push_subscriptions (endpoint, subject, p256dh, auth, prefs, label, created_at, updated_at) VALUES (?, ?, '', '', '{}', '', 0, 0)", k, k));
        var log = new SentLog("push_log");
        // 届く人。鳴らすものに ! を付ける
        string Plan(Func<Eew, Eew> f) => string.Join(' ', log.PlanSends(kit.Db, EewPush(f)!, who.Keys, k => who[k], k => k, PushKit.Now)
            .Select(j => j.Target + (j.Renotify ? "!" : "")).Order(StringComparer.Ordinal));
        static string Names(params string[] names) => string.Join(' ', names.Order(StringComparer.Ordinal));
        static Eew Near(Eew e, string upper, string? lower = null) => e with
        {
            MaxInt = upper,
            Areas = ["茨城県南部"],
            AreaInts = [new PredictedArea { Name = "茨城県南部", Upper = upper, Lower = lower }],
        };

        // 地域の付かない小さい予報と、地域に付いた震度 3 の予報
        Assert.AreEqual(Names("小さい予報も!", "小さい予報も・地域だけ!"), Plan(e => e with { MaxInt = "3" }));
        Assert.AreEqual("", Plan(e => Near(e, "3")));
        // 登録した地域に震度 4 (幅の上のほう)。前に送った人には送り直さない
        Assert.AreEqual(Names("地域あり!", "地域だけ!", "ほかの地域!"), Plan(e => Near(e, "4", "3")));
        // 予測震度が変わっただけの続報
        Assert.AreEqual("", Plan(e => Near(e, "5-", "4")));
        // 警報に上がったら鳴らし直す。予測震度が変わっただけでは送り直さない
        static Eew Warn(Eew e, string max) => Near(e, max) with { Kind = "warning", WarnAreas = ["茨城県南部"] };
        Assert.AreEqual(Names("地域あり!", "地域だけ!", "ほかの地域!", "地域なし!", "遠く!", "小さい予報も!", "小さい予報も・地域だけ!"), Plan(e => Warn(e, "5-")));
        Assert.AreEqual("", Plan(e => Warn(e, "6-")));

        // 予報だけで取り消されたら、予報を送った人にだけ、鳴らさずに送る
        static Eew Other(Eew e) => e with { EventId = "20261114000999" };
        Assert.AreEqual(Names("地域あり!", "地域だけ!", "ほかの地域!", "小さい予報も!", "小さい予報も・地域だけ!"), Plan(e => Other(Near(e, "4"))));
        Assert.AreEqual(Names("地域あり", "地域だけ", "ほかの地域", "小さい予報も", "小さい予報も・地域だけ"), Plan(e => Other(Near(e, "4")) with { Cancelled = true }));

        // 家族用は、選んだ範囲の予報を今までどおり全部知らせる
        var raw = Notify.NoticeOf(PushKit.Eew(e => e with { MaxInt = "3" }), PushKit.Now)!;
        Assert.AreEqual("茨城県南部 M4.8・最大予測震度 3程度", raw.Body);
        foreach (var (k, p) in who) Assert.AreEqual(p.Eew != "off", Notify.Matches(raw, p), k);
    }

    [TestMethod]
    public void 小さい予報も送る選択はほかの条件と一緒に預かる()
    {
        var p = PushPrefsJson.Normalize("""{"eewMinor":true}""");
        Assert.IsTrue(PushPrefsJson.Normalize(PushPrefsJson.ToJson(PublicMode.Keep(p))).EewMinor);
        Assert.IsFalse(PushPrefsJson.Normalize("""{"eewMinor":"x"}""").EewMinor);
        Assert.DoesNotContain("eewMinor", PushPrefsJson.ToJson(PushPrefs.Default));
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

    /// <summary>P2P の 556 (仕様書の例) を、指定の報数と発表の時刻にしたもの</summary>
    static string P2pEew(string id, string serial, DateTimeOffset at, bool cancelled = false, bool test = false)
    {
        var o = System.Text.Json.Nodes.JsonNode.Parse(Golden.Fixture("p2p/spec-556.json"))!.AsObject();
        o["id"] = id;
        o["cancelled"] = cancelled;
        o["test"] = test;
        o["issue"]!["serial"] = serial;
        o["issue"]!["time"] = at.ToOffset(TimeSpan.FromHours(9)).ToString("yyyy/MM/dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        return o.ToJsonString();
    }

    static Incoming P2pIncoming(string id, string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return new() { Source = "p2p", Key = id, Code = "556", Items = P2pJson.Parse(doc.RootElement) };
    }

    /// <summary>同じ地震の Wolfx の報</summary>
    static Incoming WolfxIncoming(int serial, string kind) => new()
    {
        Source = "wolfx",
        Key = $"w{serial}",
        Code = "jma_eew",
        Items =
        [
            new EewItem(new EewReport
            {
                Source = "wolfx",
                EventId = "20220811005302",
                Serial = serial,
                IssuedAt = DateTimeOffset.UtcNow.ToString("O"),
                Kind = kind,
                Final = false,
                Cancelled = false,
                Status = "normal",
                Assumed = false,
                Hypocenter = new Hypocenter { Name = "宗谷地方北部" },
                WarnAreas = kind == "warning" ? ["上川地方北部"] : [],
            }),
        ],
    };

    /// <summary>届いた通知の数を数えるサーバー</summary>
    async Task<(Server S, Func<int> Sent)> StartCounting()
    {
        const string to = "https://fcm.googleapis.com/fcm/send/a";
        var sent = 0;
        var s = await Start(push: new PushKit.FakeHttp(_ =>
        {
            Interlocked.Increment(ref sent);
            return HttpStatusCode.Created;
        }));
        s.App.Services.GetRequiredService<Notifiers>().Pusher!.Save(to, PushKit.Subscription(to), PushPrefs.Default with { Eew = "everywhere" }, "");
        s.App.Services.GetRequiredService<Receiver>().StartNotify();
        return (s, () => Volatile.Read(ref sent));
    }

    /// <summary>通知がその数になるまで待ち、少し待っても増えないことを見る</summary>
    async Task Settles(Func<int> sent, int want)
    {
        for (var i = 0; i < 100 && sent() < want; i++) await Task.Delay(50, TestContext.CancellationToken);
        await Task.Delay(200, TestContext.CancellationToken);
        Assert.AreEqual(want, sent());
    }

    [TestMethod]
    [DataRow("p")]
    [DataRow("p w4 p2")]
    [DataRow("w4 p p2")]
    [DataRow("f3 p w4")]
    public async Task P2Pの警報はWolfxとどちらが先でも1つの速報にまとまり通知は警報と取消の1回ずつ(string order)
    {
        var (s, sent) = await StartCounting();
        await using var server = s;
        var receiver = s.App.Services.GetRequiredService<Receiver>();
        var now = DateTimeOffset.UtcNow;
        foreach (var x in order.Split(' '))
        {
            receiver.Emit(x[0] == 'p' ? P2pIncoming(x, P2pEew(x, x == "p2" ? "2" : "1", now)) : WolfxIncoming(x[1] - '0', x[0] == 'f' ? "forecast" : "warning"));
            await Settles(sent, x[0] == 'f' ? 0 : 1);
        }
        var eew = s.App.Services.GetRequiredService<Store>().Eews().Single();
        Assert.AreEqual("warning", eew.Kind);
        Assert.AreSequenceEqual(["上川地方北部"], eew.WarnAreas);
        Assert.AreSequenceEqual(order == "p" ? ["p2p"] : ["p2p", "wolfx"], eew.Sources.Order());
        using var json = System.Text.Json.JsonDocument.Parse(
            await (await Send(s, "/api/page?view=1")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        var shown = json.RootElement.GetProperty("eewHistory")[0];
        Assert.AreEqual("warning", shown.GetProperty("kind").GetString());
        Assert.IsFalse(shown.TryGetProperty("areaInts", out var ints) && ints.ValueKind != System.Text.Json.JsonValueKind.Null);

        // 取消の報数は当てにしない
        receiver.Emit(P2pIncoming("c", P2pEew("c", "", now, cancelled: true)));
        await Settles(sent, 2);
        Assert.IsTrue(s.App.Services.GetRequiredService<Store>().Eews().Single().Cancelled);
    }

    [TestMethod]
    public async Task つなぎ直しで拾った古いP2Pの警報と試験は知らせない()
    {
        var (s, sent) = await StartCounting();
        await using var server = s;
        var now = DateTimeOffset.UtcNow;
        var history = $"[{P2pEew("test", "1", now, test: true)},{P2pEew("late", "2", now.AddSeconds(-90))},{P2pEew("old", "1", now.AddMinutes(-10))}]";
        var source = new P2pSource(s.App.Services.GetRequiredService<Receiver>(), new P2pOptions
        {
            Http = new HttpClient(new PushKit.FakeHttp(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(history) }))),
            Connect = _ => new AxisSourceTests.FakeSocket(),
            Log = _ => { },
        });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var run = source.RunAsync(stop.Token);
        var store = s.App.Services.GetRequiredService<Store>();
        for (var i = 0; i < 100 && store.Eews(20, true).Count < 2; i++) await Task.Delay(50, TestContext.CancellationToken);
        Assert.HasCount(2, store.Eews(20, true));
        await Settles(sent, 0);
        await stop.CancelAsync();
        await run;
    }

    [TestMethod]
    public void P2Pの警報の通知も同じ形で1分で捨てる()
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(PushKit.Now);
        var report = ((EewItem)P2pIncoming("a", P2pEew("a", "1", at)).Items.Single()).Report;
        var eew = Merge.Eew(null, report, Time.Iso(PushKit.Now))!;
        var n = PublicMode.ForPush(Notify.NoticeOf(new SonaeEvent(1, "eew", Json.Write(eew)), PushKit.Now)!);
        Assert.AreEqual("宗谷地方北部で地震。強い揺れに警戒してください。最大予測震度 5弱程度 (気象庁の予測。±1 程度の誤差があります)。公式の配信ではなく、遅れたり届かなかったりします。\n対象: 上川地方北部", n.Body);
        Assert.AreEqual(PushKit.Now + 60_000, n.Expires);
    }
}
