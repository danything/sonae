using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Sonae.Tests;

/// <summary>偽の IdP (discovery・jwks・token)。token は渡された nonce と claims で id_token を作って返す</summary>
sealed class FakeIdp : HttpMessageHandler
{
    public const string Issuer = "https://login.example/tenant/v2.0";
    public const string ClientId = "test-client";
    public const string Kid = "test-key";
    public readonly RSA Key = RSA.Create(2048);
    public readonly List<string> Calls = [];
    public readonly List<string> TokenForms = [];
    public readonly List<string?> TokenTypes = [];
    /// <summary>token が返す id_token の中身 (nonce は Nonce で足す)</summary>
    public JsonObject Claims = [];
    public string? Nonce;
    public bool DiscoveryDown;

    static string B64(byte[] b) => Base64Url.EncodeToString(b);

    public static string Encode(JsonNode v) => B64(Encoding.UTF8.GetBytes(v.ToJsonString()));

    public string IdToken(JsonObject claims, JsonObject? header = null, RSA? key = null)
    {
        var head = new JsonObject { ["alg"] = "RS256", ["kid"] = Kid, ["typ"] = "JWT" };
        foreach (var (k, v) in header ?? []) head[k] = v?.DeepClone();
        var signing = $"{Encode(head)}.{Encode(claims)}";
        var sig = (key ?? Key).SignData(Encoding.ASCII.GetBytes(signing), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{signing}.{B64(sig)}";
    }

    static HttpResponseMessage Json(JsonNode v, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(v.ToJsonString(), Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        lock (Calls) Calls.Add(url);
        if (url.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
        {
            if (DiscoveryDown) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            return Json(new JsonObject
            {
                ["issuer"] = Issuer,
                ["authorization_endpoint"] = $"{Issuer}/authorize",
                ["token_endpoint"] = $"{Issuer}/token",
                ["jwks_uri"] = $"{Issuer}/keys",
            });
        }
        if (url.EndsWith("/keys", StringComparison.Ordinal))
        {
            var p = Key.ExportParameters(false);
            return Json(new JsonObject
            {
                ["keys"] = new JsonArray(
                    new JsonObject { ["kty"] = "EC", ["kid"] = "ec" },
                    new JsonObject { ["kty"] = "RSA", ["kid"] = Kid, ["n"] = B64(p.Modulus!), ["e"] = B64(p.Exponent!) }),
            });
        }
        if (url == $"{Issuer}/token")
        {
            TokenForms.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            TokenTypes.Add(request.Content.Headers.ContentType?.ToString());
            var claims = (JsonObject)Claims.DeepClone();
            if (Nonce is not null) claims["nonce"] = Nonce;
            return Json(new JsonObject { ["id_token"] = IdToken(claims) });
        }
        throw new InvalidOperationException($"呼ばれるはずのないエンドポイント: {url}");
    }
}

/// <summary>OIDC とログインの道 (/auth)</summary>
[TestClass]
public sealed class OidcTests
{
    public TestContext TestContext { get; set; } = null!;

    static readonly long Now = DateTimeOffset.Parse("2026-09-12T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    static JsonObject Base() => new()
    {
        ["iss"] = FakeIdp.Issuer,
        ["aud"] = FakeIdp.ClientId,
        ["sub"] = "user-1",
        ["name"] = "テスト 太郎",
        ["nonce"] = "n1",
        ["exp"] = Now / 1000 + 3600,
    };

    static JsonObject With(JsonObject o, params (string Key, JsonNode? Value)[] set)
    {
        var c = (JsonObject)o.DeepClone();
        foreach (var (k, v) in set)
            if (v is null) c.Remove(k);
            else c[k] = v;
        return c;
    }

    static Settings OidcSettings(Dictionary<string, string> env, string dir = "./data") => new()
    {
        DataDir = dir,
        Urls = "http://127.0.0.1:0",
        OidcIssuer = $"{FakeIdp.Issuer}/",
        OidcClientId = FakeIdp.ClientId,
        OidcClientSecret = "shhh",
        PublicUrl = "https://s.example",
        ReceiveOff = true,
        Env = name => env.GetValueOrDefault(name),
    };

    static async Task<string> Fails(Func<Task> f)
    {
        try
        {
            await f();
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
        Assert.Fail("断りませんでした");
        return "";
    }

    [TestMethod]
    public async Task 正しいid_tokenは通り中身が読める()
    {
        var idp = new FakeIdp();
        var oidc = new Oidc(OidcSettings([]), new HttpClient(idp));
        var claims = await oidc.Verify(idp.IdToken(With(Base(), ("roles", new JsonArray("admin")))), "n1", Now);
        Assert.AreEqual("user-1", claims.Sub);
        Assert.AreSequenceEqual(new[] { "admin" }, claims.Roles!.ToArray());
        // 発行元の末尾の / は外して discovery を読む
        Assert.AreEqual($"{FakeIdp.Issuer}/.well-known/openid-configuration", idp.Calls[0]);
    }

    [TestMethod]
    public async Task 設定を先に読めばログインでは読まず_読めなければログインでまた読む()
    {
        var idp = new FakeIdp { DiscoveryDown = true };
        var oidc = new Oidc(OidcSettings([]), new HttpClient(idp));
        Assert.Contains("500", await Fails(oidc.Prefetch));
        idp.DiscoveryDown = false;
        await oidc.Start("https://s.example/auth/callback", "/");
        Assert.HasCount(2, idp.Calls);
        oidc = new Oidc(OidcSettings([]), new HttpClient(idp));
        await oidc.Prefetch();
        await oidc.Start("https://s.example/auth/callback", "/");
        Assert.HasCount(3, idp.Calls);
    }

    [TestMethod]
    public async Task 署名_発行元_宛先_期限_nonce_algのどれが違っても断る()
    {
        var idp = new FakeIdp();
        var oidc = new Oidc(OidcSettings([]), new HttpClient(idp));
        using var other = RSA.Create(2048);
        var b = Base();
        Assert.Contains("署名", await Fails(() => oidc.Verify(idp.IdToken(b, key: other), "n1", Now)));
        Assert.Contains("発行元", await Fails(() => oidc.Verify(idp.IdToken(With(b, ("iss", "https://evil"))), "n1", Now)));
        Assert.Contains("宛先", await Fails(() => oidc.Verify(idp.IdToken(With(b, ("aud", "someone-else"))), "n1", Now)));
        Assert.Contains("期限", await Fails(() => oidc.Verify(idp.IdToken(With(b, ("exp", Now / 1000 - 3600))), "n1", Now)));
        Assert.Contains("まだ有効ではありません", await Fails(() => oidc.Verify(idp.IdToken(With(b, ("nbf", Now / 1000 + 3600))), "n1", Now)));
        Assert.Contains("nonce", await Fails(() => oidc.Verify(idp.IdToken(b), "other", Now)));
        Assert.AreEqual("受けられない署名方式です (none)", await Fails(() => oidc.Verify(idp.IdToken(b, new JsonObject { ["alg"] = "none" }), "n1", Now)));
        Assert.AreEqual("受けられない署名方式です (HS256)", await Fails(() => oidc.Verify(idp.IdToken(b, new JsonObject { ["alg"] = "HS256" }), "n1", Now)));
        Assert.AreEqual("受けられない署名方式です (無し)", await Fails(() => oidc.Verify(idp.IdToken(b, new JsonObject { ["alg"] = null }), "n1", Now)));
        Assert.AreEqual("ID トークンの鍵 (k2) が見つかりません", await Fails(() => oidc.Verify(idp.IdToken(b, new JsonObject { ["kid"] = "k2" }), "n1", Now)));
        Assert.AreEqual("ID トークンの形式が違います", await Fails(() => oidc.Verify("a.b", "n1", Now)));
        Assert.AreEqual("ID トークンの形式が違います", await Fails(() => oidc.Verify(idp.IdToken(With(b, ("sub", null))), "n1", Now)));
        Assert.AreEqual("ID トークンに aud がありません", await Fails(() => oidc.Verify(idp.IdToken(With(b, ("aud", 1))), "n1", Now)));
        // aud は配列でもよい
        Assert.AreEqual("user-1", (await oidc.Verify(idp.IdToken(With(b, ("aud", new JsonArray("x", FakeIdp.ClientId)))), "n1", Now)).Sub);
    }

    [TestMethod]
    public async Task ロールを持つ人だけ通す_groupsでもよい_ロールの名前はOIDC_ROLEで替えられる()
    {
        var env = new Dictionary<string, string>();
        var idp = new FakeIdp();
        var oidc = new Oidc(OidcSettings(env), new HttpClient(idp));
        async Task<Claims> C(params (string, JsonNode?)[] set) => await oidc.Verify(idp.IdToken(With(Base(), set)), "n1", Now);
        Assert.IsNull(oidc.Refusal(await C(("roles", new JsonArray("admin")))));
        Assert.IsNull(oidc.Refusal(await C(("groups", new JsonArray("admin")))));
        Assert.AreEqual("ロール admin を持っていません", oidc.Refusal(await C(("roles", new JsonArray("staff")))));
        Assert.AreEqual("ID トークンにロールがありません。IdP でこのユーザーに admin のロールを割り当て、ロールが ID トークンに載るようにしてください (roles / groups)", oidc.Refusal(await C()));
        Assert.Contains("多すぎ", oidc.Refusal(await C(("_claim_names", new JsonObject { ["groups"] = "src1" }))) ?? "");
        // 家族と共有するときは family 用のロールに替える
        env["OIDC_ROLE"] = "family";
        Assert.AreEqual("ロール family を持っていません", oidc.Refusal(await C(("roles", new JsonArray("admin")))));
        Assert.IsNull(oidc.Refusal(await C(("roles", new JsonArray("family")))));
    }

    [TestMethod]
    public async Task OIDC_ROLE_CLAIMで入れ子のclaimからロールを読む()
    {
        var idp = new FakeIdp();
        var oidc = new Oidc(OidcSettings(new() { ["OIDC_ROLE_CLAIM"] = "realm_access.roles" }), new HttpClient(idp));
        var claims = await oidc.Verify(idp.IdToken(With(Base(), ("roles", new JsonArray("staff")), ("realm_access", new JsonObject { ["roles"] = new JsonArray("admin") }))), "n1", Now);
        Assert.AreSequenceEqual(new[] { "admin" }, claims.Custom!.ToArray());
        Assert.IsNull(oidc.Refusal(claims));
        var none = await oidc.Verify(idp.IdToken(Base()), "n1", Now);
        Assert.IsEmpty(none.Custom!);
        Assert.EndsWith("(realm_access.roles)", oidc.Refusal(none) ?? "");
    }

    [TestMethod]
    public void PKCEと戻り先と途中の控え()
    {
        Assert.AreEqual("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Oidc.ChallengeOf("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        Assert.AreEqual("https://s.doany.io/auth/callback", Oidc.RedirectUri("https://s.doany.io"));
        Assert.AreEqual("/", Oidc.SafeReturn(null));
        foreach (var bad in new[] { "//evil.example", "/\\evil.example", "/\t/evil.example", "/\n/evil.example", "/a\\b", "https://evil.example", "/a b", "/\u007f" })
            Assert.AreEqual("/", Oidc.SafeReturn(bad), bad);
        Assert.AreEqual("/quakes/x", Oidc.SafeReturn("/quakes/x"));
        Assert.AreEqual("/", Oidc.SafeReturn("/"));
        Assert.IsNull(Oidc.ReadPending(null));
        Assert.IsNull(Oidc.ReadPending("{bad"));
        Assert.IsNull(Oidc.ReadPending("""{"state":"s","nonce":"n","verifier":"v","to":""}"""));
        Assert.AreEqual("/map", Oidc.ReadPending("""{"state":"s","nonce":"n","verifier":"v","to":"/map"}""")!.To);
        Assert.AreEqual("""{"state":"s","nonce":"n","verifier":"v","to":"/地図"}""", new Pending("s", "n", "v", "/地図").ToJson());
    }

    // --- ログインの道 ---

    sealed class Server : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }
        public required string Dir { get; init; }
        public required FakeIdp Idp { get; init; }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
            SqliteConnection.ClearAllPools();
            await TempDir.DeleteAsync(Dir);
        }
    }

    async Task<Server> Start(bool oidc = true, string publicUrl = "https://s.example")
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        var idp = new FakeIdp();
        var settings = oidc
            ? new Settings
            {
                DataDir = dir,
                Urls = "http://127.0.0.1:0",
                OidcIssuer = $"{FakeIdp.Issuer}/",
                OidcClientId = FakeIdp.ClientId,
                OidcClientSecret = "shhh",
                PublicUrl = publicUrl,
                ReceiveOff = true,
            }
            : new Settings { DataDir = dir, Urls = "http://127.0.0.1:0", ReceiveOff = true };
        var app = App.Build(settings, b => b.Services.AddSingleton(new Oidc(settings, new HttpClient(idp))));
        await app.StartAsync(TestContext.CancellationToken);
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        return new Server { App = app, Http = http, Dir = dir, Idp = idp };
    }

    async Task<HttpResponseMessage> Get(Server s, string path, string? cookie = null, string method = "GET")
    {
        var r = new HttpRequestMessage(new HttpMethod(method), path);
        if (cookie is not null) r.Headers.TryAddWithoutValidation("cookie", cookie);
        r.Headers.TryAddWithoutValidation("origin", $"https://{s.Http.BaseAddress!.Authority}");
        return await s.Http.SendAsync(r, TestContext.CancellationToken);
    }

    static string? TypeOf(HttpResponseMessage res) => res.Content.Headers.ContentType?.ToString();

    static string? LocationOf(HttpResponseMessage res) => res.Headers.Location?.OriginalString;

    static string[] Cookies(HttpResponseMessage res) => res.Headers.TryGetValues("set-cookie", out var v) ? [.. v] : [];

    async Task<string> Text(HttpResponseMessage res) => await res.Content.ReadAsStringAsync(TestContext.CancellationToken);

    [TestMethod]
    public async Task OIDCを設定していなければログインの道は404を文字化けしないよう返す()
    {
        await using var s = await Start(oidc: false);
        foreach (var path in new[] { "/auth/login", "/auth/callback?code=x&state=y" })
        {
            using var res = await Get(s, path);
            Assert.AreEqual(HttpStatusCode.NotFound, res.StatusCode);
            Assert.AreEqual("text/plain; charset=utf-8", TypeOf(res));
            Assert.AreEqual("OIDC が設定されていません", await Text(res));
        }
    }

    [TestMethod]
    public async Task ログインしてCookieで開けログアウトする()
    {
        await using var s = await Start();
        s.Idp.Claims = With(Base(), ("exp", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600), ("roles", new JsonArray("admin")), ("nonce", null));

        // ログインしていなければ、画面の読み込みはログインへ、fetch は 401
        using (var page = new HttpRequestMessage(HttpMethod.Get, "/api/speech?x=1"))
        {
            page.Headers.TryAddWithoutValidation("accept", "text/html");
            using var res = await s.Http.SendAsync(page, TestContext.CancellationToken);
            Assert.AreEqual(HttpStatusCode.Found, res.StatusCode);
            Assert.AreEqual("/auth/login?to=%2Fapi%2Fspeech%3Fx%3D1", LocationOf(res));
        }

        using var login = await Get(s, "/auth/login?to=/map");
        Assert.AreEqual(HttpStatusCode.Found, login.StatusCode);
        var location = login.Headers.Location!.OriginalString;
        Assert.StartsWith($"{FakeIdp.Issuer}/authorize?client_id=test-client&response_type=code&redirect_uri=https%3A%2F%2Fs.example%2Fauth%2Fcallback&scope=openid+profile&state=", location);
        Assert.Contains("&code_challenge_method=S256", location);
        Assert.AreEqual("DENY", login.Headers.TryGetValues("x-frame-options", out var xf) ? xf.Single() : null);
        var set = Cookies(login).Single();
        Assert.StartsWith("__Host-sonae_login=", set);
        Assert.EndsWith("; Max-Age=600; Path=/; HttpOnly; Secure; SameSite=Lax", set);
        var raw = set["__Host-sonae_login=".Length..set.IndexOf(';', StringComparison.Ordinal)];
        var pending = Oidc.ReadPending(Uri.UnescapeDataString(raw))!;
        Assert.AreEqual("/map", pending.To);
        var q = WebUrl.ParseQuery(location[location.IndexOf('?', StringComparison.Ordinal)..]).ToDictionary(p => p.Key, p => p.Value);
        Assert.AreEqual(pending.State, q["state"]);
        Assert.AreEqual(pending.Nonce, q["nonce"]);
        Assert.AreEqual(Oidc.ChallengeOf(pending.Verifier), q["code_challenge"]);

        // state が違えば断る (控えの Cookie は消す)
        using (var bad = await Get(s, $"/auth/callback?code=c1&state=x", $"__Host-sonae_login={raw}"))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, bad.StatusCode);
            Assert.AreEqual("ログインできませんでした: state が合いません", await Text(bad));
            Assert.AreSequenceEqual(new[] { "__Host-sonae_login=; Max-Age=0; Path=/; HttpOnly; Secure; SameSite=Lax" }, Cookies(bad));
        }

        s.Idp.Nonce = pending.Nonce;
        using var callback = await Get(s, $"/auth/callback?code=c1&state={pending.State}", $"__Host-sonae_login={raw}");
        Assert.AreEqual(HttpStatusCode.SeeOther, callback.StatusCode, await Text(callback));
        Assert.AreEqual("/map", LocationOf(callback));
        var cookies = Cookies(callback);
        Assert.HasCount(2, cookies);
        Assert.AreEqual("__Host-sonae_login=; Max-Age=0; Path=/; HttpOnly; Secure; SameSite=Lax", cookies[0]);
        Assert.StartsWith("__Host-sonae_session=", cookies[1]);
        Assert.EndsWith($"; Max-Age={Sessions.Ttl}; Path=/; HttpOnly; Secure; SameSite=Lax", cookies[1]);
        var form = WebUrl.ParseQuery("?" + s.Idp.TokenForms.Single()).ToDictionary(p => p.Key, p => p.Value);
        Assert.AreEqual("authorization_code", form["grant_type"]);
        Assert.AreEqual("c1", form["code"]);
        Assert.AreEqual("https://s.example/auth/callback", form["redirect_uri"]);
        Assert.AreEqual("shhh", form["client_secret"]);
        // 型は charset を付けない
        Assert.AreEqual("application/x-www-form-urlencoded", s.Idp.TokenTypes.Single());
        Assert.AreEqual(pending.Verifier, form["code_verifier"]);

        var session = cookies[1]["__Host-sonae_session=".Length..cookies[1].IndexOf(';', StringComparison.Ordinal)];
        using (var api = await Get(s, "/api/speech", $"__Host-sonae_session={session}"))
            Assert.AreEqual(HttpStatusCode.OK, api.StatusCode);

        // ログアウトは POST だけ
        using (var get = await Get(s, "/auth/logout", $"__Host-sonae_session={session}"))
        {
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, get.StatusCode);
            Assert.AreEqual("POST", get.Content.Headers.TryGetValues("allow", out var a) || get.Headers.TryGetValues("allow", out a) ? a.Single() : null);
        }
        using (var logout = await Get(s, "/auth/logout", $"__Host-sonae_session={session}", "POST"))
        {
            Assert.AreEqual(HttpStatusCode.OK, logout.StatusCode);
            Assert.AreEqual("text/html; charset=utf-8", TypeOf(logout));
            Assert.Contains("ログアウトしました。", await Text(logout));
            Assert.AreSequenceEqual(new[] { "__Host-sonae_session=; Max-Age=0; Path=/; HttpOnly; Secure; SameSite=Lax" }, Cookies(logout));
        }
        using (var after = await Get(s, "/api/speech", $"__Host-sonae_session={session}"))
            Assert.AreEqual(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [TestMethod]
    public async Task 戻ってきたときの失敗は理由を出して断る()
    {
        await using var s = await Start();
        using var login = await Get(s, "/auth/login");
        var set = Cookies(login).Single();
        var raw = set["__Host-sonae_login=".Length..set.IndexOf(';', StringComparison.Ordinal)];
        var pending = Oidc.ReadPending(Uri.UnescapeDataString(raw))!;
        Assert.AreEqual("/", pending.To);
        var cookie = $"__Host-sonae_login={raw}";

        async Task Refused(string path, string? c, string message)
        {
            using var res = await Get(s, path, c);
            Assert.AreEqual(HttpStatusCode.Forbidden, res.StatusCode, path);
            Assert.AreEqual("text/plain; charset=utf-8", TypeOf(res));
            Assert.AreEqual($"ログインできませんでした: {message}", await Text(res));
        }
        await Refused("/auth/callback?error=access_denied&error_description=%E6%96%AD%E3%82%8A", cookie, "access_denied 断り");
        await Refused("/auth/callback?error=x", cookie, "x");
        await Refused($"/auth/callback?code=c&state={pending.State}", null, "ログインの途中の控えがありません。もう一度お試しください");
        await Refused($"/auth/callback?state={pending.State}", cookie, "code がありません");
        // ロールが無い
        s.Idp.Nonce = pending.Nonce;
        s.Idp.Claims = With(Base(), ("exp", DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600), ("roles", new JsonArray("staff")), ("nonce", null));
        await Refused($"/auth/callback?code=c&state={pending.State}", cookie, "ロール admin を持っていません");
    }

    [TestMethod]
    public async Task IdPの設定を読めなければ502で理由を出しPUBLIC_URLが読めなければ始めない()
    {
        await using (var s = await Start())
        {
            s.Idp.DiscoveryDown = true;
            using var res = await Get(s, "/auth/login");
            Assert.AreEqual(HttpStatusCode.BadGateway, res.StatusCode);
            Assert.AreEqual($"ログインを始められませんでした: OIDC の設定を読めません (500) {FakeIdp.Issuer}/.well-known/openid-configuration", await Text(res));
        }
        await using (var s = await Start(publicUrl: "not a url"))
        {
            using var res = await Get(s, "/auth/login");
            Assert.AreEqual(HttpStatusCode.BadGateway, res.StatusCode);
            Assert.AreEqual("ログインを始められませんでした: PUBLIC_URL を URL として読めません", await Text(res));
        }
    }
}
