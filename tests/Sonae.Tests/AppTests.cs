using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Sonae.Tests;

/// <summary>道の外側 (ログインの関所・末尾の /・前の URL・X-Frame-Options)。本物の Kestrel を空いているポートで立てて叩く</summary>
[TestClass]
public sealed class AppTests
{
    public TestContext TestContext { get; set; } = null!;

    sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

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
            Directory.Delete(Dir, recursive: true);
        }
    }

    async Task<Server> Start(Func<Settings, Settings>? tweak = null, TimeProvider? time = null)
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        var settings = new Settings
        {
            DataDir = dir,
            Urls = "http://127.0.0.1:0",
            Production = true,
            OidcIssuer = "https://login.example/tenant/v2.0",
            OidcClientId = "test-client",
            OidcClientSecret = "shhh",
            // 試験では外の配信元につながない
            ReceiveOff = true,
        };
        settings = tweak?.Invoke(settings) ?? settings;
        var app = App.Build(settings, b =>
        {
            if (time is not null) b.Services.AddSingleton(time);
        });
        await app.StartAsync(TestContext.CancellationToken);
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        return new Server { App = app, Http = http, Dir = dir };
    }

    /// <summary>json: 本文を JSON にする (フォームの型でない書き込みは CSRF の検査を通る)</summary>
    static HttpRequestMessage Req(string path, string method = "GET", string? accept = null, string? cookie = null, string? host = null, bool json = false)
    {
        var r = new HttpRequestMessage(new HttpMethod(method), path);
        if (accept is not null) r.Headers.TryAddWithoutValidation("accept", accept);
        if (cookie is not null) r.Headers.TryAddWithoutValidation("cookie", cookie);
        if (host is not null) r.Headers.Host = host;
        if (json) r.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        return r;
    }

    static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues(name, out var v) || res.Content.Headers.TryGetValues(name, out v) ? string.Join(", ", v) : null;

    [TestMethod]
    public async Task ログイン無しで開けるところは通し似たパスは通さない()
    {
        await using var s = await Start();
        var health = await s.Http.SendAsync(Req("/health"), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, health.StatusCode);
        Assert.AreEqual("ok", await health.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual("DENY", Header(health, "x-frame-options"));
        var privacy = await s.Http.SendAsync(Req("/privacy"), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, privacy.StatusCode);
        Assert.AreEqual("public, max-age=3600", Header(privacy, "cache-control"));
        Assert.Contains("https://policies.google.com/privacy", await privacy.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await s.Http.SendAsync(Req("/healthz"), TestContext.CancellationToken)).StatusCode);
    }

    [TestMethod]
    public async Task 画面の読み込みはログインへ送りfetchは401()
    {
        await using var s = await Start();
        var page = await s.Http.SendAsync(Req("/x?a=1&b=厚", accept: "text/html"), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Found, page.StatusCode);
        // 戻り先は % を開かずに逃がす
        Assert.AreEqual("/auth/login?to=%2Fx%3Fa%3D1%26b%3D%25E5%258E%259A", Header(page, "location"));
        Assert.IsNull(Header(page, "x-frame-options"));
        var api = await s.Http.SendAsync(Req("/relay/gsi/x", accept: "*/*"), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Unauthorized, api.StatusCode);
        Assert.AreEqual("login required", await api.Content.ReadAsStringAsync(TestContext.CancellationToken));
        // 文字の答えは長さを付け、HEAD では型も長さも付けない
        static string? Raw(HttpResponseMessage res, string name) =>
            res.Content.Headers.NonValidated.TryGetValues(name, out var v) ? string.Join(", ", v) : null;
        Assert.AreEqual("14", Raw(api, "content-length"));
        Assert.StartsWith("text/plain;", Raw(api, "content-type") ?? "");
        var head = await s.Http.SendAsync(Req("/relay/gsi/x", "HEAD"), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Unauthorized, head.StatusCode);
        Assert.IsNull(Raw(head, "content-length"));
        Assert.IsNull(Raw(head, "content-type"));
        Assert.AreEqual("DENY", Header(api, "x-frame-options"));
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await s.Http.SendAsync(Req("/x", "POST", "text/html", json: true), TestContext.CancellationToken)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Found, (await s.Http.SendAsync(Req("/x", accept: "text/html", cookie: "__Host-sonae_session=nope"), TestContext.CancellationToken)).StatusCode);
    }

    [TestMethod]
    public async Task 控えがあれば通し古くなった控えは延ばして前のURLは301で送る()
    {
        var time = new FixedTime(DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000));
        await using var s = await Start(time: time);
        var session = s.App.Services.GetRequiredService<Sessions>().Create("sub", "名前");
        // Host は 127.0.0.1 で、ORIGIN が無いので https とみなす → __Host- の名前
        var cookie = $"__Host-sonae_session={session.Id}";
        var fresh = await s.Http.SendAsync(Req("/relay/nope/x", cookie: cookie), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.NotFound, fresh.StatusCode);
        Assert.AreEqual("中継しない源です", await fresh.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.IsNull(Header(fresh, "set-cookie"));
        Assert.AreEqual("DENY", Header(fresh, "x-frame-options"));

        time.Now = time.Now.AddDays(2);
        var moved = await s.Http.SendAsync(Req("/quakes/abc", accept: "text/html", cookie: cookie), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.MovedPermanently, moved.StatusCode);
        Assert.AreEqual("/?q=abc", Header(moved, "location"));
        Assert.IsNull(Header(moved, "x-frame-options"));
        Assert.AreEqual($"__Host-sonae_session={session.Id}; Max-Age=15552000; Path=/; HttpOnly; Secure; SameSite=Lax", Header(moved, "set-cookie"));

        // 切れた控えは無いのと同じ
        time.Now = time.Now.AddDays(200);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await s.Http.SendAsync(Req("/x", cookie: cookie), TestContext.CancellationToken)).StatusCode);
    }

    [TestMethod]
    public async Task OIDCの設定が無いとき()
    {
        static Settings NoOidc(Settings x) => new()
        {
            DataDir = x.DataDir,
            Urls = x.Urls,
            Production = x.Production,
            AuthDisabledRequested = true,
        };
        await using (var prod = await Start(NoOidc))
        {
            var r = await prod.Http.SendAsync(Req("/x"), TestContext.CancellationToken);
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            Assert.AreEqual("ログインの設定 (OIDC) がまだです", await r.Content.ReadAsStringAsync(TestContext.CancellationToken));
            Assert.AreEqual(HttpStatusCode.OK, (await prod.Http.SendAsync(Req("/health"), TestContext.CancellationToken)).StatusCode);
        }
        await using var dev = await Start(x => new Settings { DataDir = x.DataDir, Urls = x.Urls, AuthDisabledRequested = true });
        Assert.AreEqual(HttpStatusCode.BadRequest, (await dev.Http.SendAsync(Req("/relay/gsi/x"), TestContext.CancellationToken)).StatusCode);
    }

    [TestMethod]
    public async Task 信頼するネットワークの中はログインなしで開ける()
    {
        static Settings Lan(Settings x) => new()
        {
            DataDir = x.DataDir,
            Urls = x.Urls,
            Production = true,
            Trust = TrustConfig.From(k => k == "TRUSTED_NETWORKS" ? "127.0.0.0/8,::1/128" : null),
        };
        await using var s = await Start(Lan);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await s.Http.SendAsync(Req("/relay/gsi/x", host: "localhost:3030"), TestContext.CancellationToken)).StatusCode);
        var foreign = await s.Http.SendAsync(Req("/relay/gsi/x", host: "evil.example.com"), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Contains("ALLOWED_HOSTS", await foreign.Content.ReadAsStringAsync(TestContext.CancellationToken));
        var cross = Req("/relay/gsi/x", "POST", host: "localhost:3030", json: true);
        cross.Headers.TryAddWithoutValidation("sec-fetch-site", "cross-site");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await s.Http.SendAsync(cross, TestContext.CancellationToken)).StatusCode);
        var post = await s.Http.SendAsync(Req("/relay/gsi/x", "POST", host: "localhost:3030", json: true), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, post.StatusCode);
        Assert.AreEqual("GET, HEAD", Header(post, "allow"));
    }

    [TestMethod]
    public async Task フォームの型の書き込みはオリジンが違えばログインより前に403()
    {
        await using var s = await Start();
        var form = await s.Http.SendAsync(Req("/health", "POST"), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Forbidden, form.StatusCode);
        Assert.AreEqual("Cross-site POST form submissions are forbidden", await form.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.IsNull(Header(form, "x-frame-options"));
        var json = await s.Http.SendAsync(Req("/health", "DELETE", accept: "application/json"), TestContext.CancellationToken);
        Assert.AreEqual("""{"message":"Cross-site DELETE form submissions are forbidden"}""", await json.Content.ReadAsStringAsync(TestContext.CancellationToken));
        var self = Req("/health", "POST");
        self.Headers.TryAddWithoutValidation("origin", $"https://{s.Http.BaseAddress!.Authority}");
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await s.Http.SendAsync(self, TestContext.CancellationToken)).StatusCode);
    }

    [TestMethod]
    [DataRow("/health/", HttpStatusCode.PermanentRedirect, "../health")]
    [DataRow("/health/?x=1", HttpStatusCode.PermanentRedirect, "../health?x=1")]
    [DataRow("/relay/gsi/a/1.png/", HttpStatusCode.PermanentRedirect, "../1.png")]
    [DataRow("/health", HttpStatusCode.OK, null)]
    public async Task 末尾のスラッシュはログインより前に相対の308で外す(string path, HttpStatusCode status, string? location)
    {
        await using var s = await Start();
        var res = await s.Http.SendAsync(Req(path), TestContext.CancellationToken);
        Assert.AreEqual(status, res.StatusCode);
        Assert.AreEqual(location, Header(res, "location"));
    }

    [TestMethod]
    public void 閉じたDBは使われても開き直さない()
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        try
        {
            var db = new Database(new Settings { DataDir = dir });
            db.Use(c => Db.Scalar(c, "SELECT 1"));
            db.Dispose();
            SqliteConnection.ClearAllPools();
            foreach (var f in Directory.GetFiles(dir)) File.Delete(f);
            Assert.ThrowsExactly<ObjectDisposedException>(() => db.Use(c => Db.Scalar(c, "SELECT 1")));
            Assert.IsEmpty(Directory.GetFiles(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void DBのスキーマは最新まで上がり開き直しても上げ直さない()
    {
        var dir = Directory.CreateTempSubdirectory("sonae-db-").FullName;
        try
        {
            using (var c = Db.Open(Path.Combine(dir, "sonae.db")))
            {
                Assert.AreEqual(15L, Db.Scalar(c, "PRAGMA user_version"));
                Assert.AreEqual("wal", Db.Scalar(c, "PRAGMA journal_mode"));
                Assert.AreEqual(1L, Db.Scalar(c, "SELECT count(*) FROM sqlite_master WHERE name = 'volcano_ash'"));
            }
            // 開き直しても上げ直さない
            using (var c = Db.Open(Path.Combine(dir, "sonae.db"))) Assert.AreEqual(15L, Db.Scalar(c, "PRAGMA user_version"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void VAPIDの鍵はP256のJWK()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(Vapid.NewPrivateJwk());
        var r = doc.RootElement;
        Assert.AreEqual("EC", r.GetProperty("kty").GetString());
        Assert.AreEqual("P-256", r.GetProperty("crv").GetString());
        Assert.AreEqual(43, r.GetProperty("d").GetString()!.Length);
        Assert.AreEqual("sign", r.GetProperty("key_ops")[0].GetString());
        // 欄は名前の順
        Assert.AreSequenceEqual(new[] { "crv", "d", "ext", "key_ops", "kty", "x", "y" }, r.EnumerateObject().Select(p => p.Name).ToArray());
    }
}
