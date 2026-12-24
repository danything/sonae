using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>公開モードの管理画面 (/admin)。偽の IdP でログインし、本物の Kestrel を叩く</summary>
[TestClass]
public sealed class AdminTests
{
    public TestContext TestContext { get; set; } = null!;

    CancellationToken Stop => TestContext.CancellationToken;

    const string Site = "https://sn.example";
    const string To = "https://fcm.googleapis.com/fcm/send/a";

    sealed class Server : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }
        public required string Dir { get; init; }
        public FakeIdp Idp { get; init; } = new();
        public System.Collections.Concurrent.ConcurrentQueue<string> Sent { get; init; } = [];
        public T Get<T>() where T : notnull => App.Services.GetRequiredService<T>();

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
            SqliteConnection.ClearAllPools();
            await TempDir.DeleteAsync(Dir);
        }
    }

    async Task<Server> Start(bool open = true, bool oidc = true, string front = "", string? dir = null, TimeProvider? time = null)
    {
        dir ??= Directory.CreateTempSubdirectory("sonae-").FullName;
        var jwk = Vapid.NewPrivateJwk();
        var idp = new FakeIdp();
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var settings = new Settings
        {
            DataDir = dir,
            Urls = "http://127.0.0.1:0",
            Public = open,
            AuthDisabledRequested = !open && !oidc,
            FrontSecret = front,
            OidcIssuer = oidc ? $"{FakeIdp.Issuer}/" : "",
            OidcClientId = FakeIdp.ClientId,
            OidcClientSecret = "shhh",
            PublicUrl = Site,
            Origin = Site,
            ReceiveOff = true,
            Env = name => name switch { "VAPID_PRIVATE_JWK" => jwk, "PUBLIC_URL" => Site, _ => null },
        };
        var push = new HttpClient(new PushKit.FakeHttp(url =>
        {
            sent.Enqueue(url);
            return url.EndsWith("/gone", StringComparison.Ordinal) ? HttpStatusCode.Gone : HttpStatusCode.Created;
        }));
        var app = App.Build(settings, b =>
        {
            if (time is not null) b.Services.AddSingleton(time);
            b.Services.AddSingleton(new Oidc(settings, new HttpClient(idp)));
            b.Services.AddSingleton(sp => new Notifiers(sp.GetRequiredService<Database>(), settings, push, controls: sp.GetRequiredService<SiteControls>(), stats: sp.GetRequiredService<UsageStats>()));
        });
        await app.StartAsync(Stop);
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        return new Server { App = app, Http = http, Dir = dir, Idp = idp, Sent = sent };
    }

    async Task<(HttpStatusCode Status, string Body, HttpResponseMessage Raw)> Send(Server s, string path, string? cookie = null, string method = "GET",
        (string, string)[]? form = null, string? origin = Site, string? site = "same-origin", string accept = "text/html")
    {
        var r = new HttpRequestMessage(new HttpMethod(method), path);
        r.Headers.TryAddWithoutValidation("accept", accept);
        if (cookie is not null) r.Headers.TryAddWithoutValidation("cookie", cookie);
        if (form is not null)
        {
            r.Content = new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Item1, f.Item2)));
            if (origin is not null) r.Headers.TryAddWithoutValidation("origin", origin);
            if (site is not null) r.Headers.TryAddWithoutValidation("sec-fetch-site", site);
        }
        var res = await s.Http.SendAsync(r, Stop);
        return (res.StatusCode, await res.Content.ReadAsStringAsync(Stop), res);
    }

    static string? CacheOf(HttpResponseMessage r) => r.Headers.NonValidated.TryGetValues("cache-control", out var v) ? v.ToString() : null;

    static List<string> CookiesOf(HttpResponseMessage r) => r.Headers.TryGetValues("set-cookie", out var v) ? [.. v] : [];

    /// <summary>偽の IdP でログインし終えたときの答え</summary>
    async Task<HttpResponseMessage> Callback(Server s, string role)
    {
        var login = (await Send(s, "/auth/login?to=/admin")).Raw;
        Assert.AreEqual(HttpStatusCode.Found, login.StatusCode);
        Assert.AreEqual("no-store", CacheOf(login));
        var q = System.Web.HttpUtility.ParseQueryString(login.Headers.Location!.Query);
        Assert.AreEqual($"{Site}/auth/callback", q["redirect_uri"]);
        s.Idp.Nonce = q["nonce"];
        s.Idp.Claims = new JsonObject
        {
            ["iss"] = FakeIdp.Issuer,
            ["aud"] = FakeIdp.ClientId,
            ["sub"] = "user-1",
            ["name"] = "テスト 太郎",
            ["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600,
            ["roles"] = new JsonArray(role),
        };
        return (await Send(s, $"/auth/callback?code=c&state={q["state"]}", CookiesOf(login)[0].Split(';')[0])).Raw;
    }

    async Task<string> Login(Server s)
    {
        var back = await Callback(s, "admin");
        Assert.AreEqual(HttpStatusCode.SeeOther, back.StatusCode);
        Assert.AreEqual("/admin", back.Headers.Location!.OriginalString);
        return CookiesOf(back).Single(c => c.StartsWith("__Host-sonae_session=", StringComparison.Ordinal)).Split(';')[0];
    }

    Task<(HttpStatusCode Status, string Body, HttpResponseMessage Raw)> Switch(Server s, string cookie, string name, bool on) =>
        Send(s, "/admin/switch", cookie, "POST", [("name", name), ("on", on ? "true" : "false")]);

    static Incoming Eew(string id, string kind = "warning") => new()
    {
        Source = "wolfx",
        Key = id,
        Code = "jma_eew",
        Items = [new EewItem(new()
        {
            EventId = id, Serial = 1, IssuedAt = Time.NowIso(), OriginTime = Time.NowIso(), Kind = kind, Final = false, Cancelled = false, Status = "normal",
            Assumed = false, Hypocenter = new() { Name = "茨城県南部", Lat = 36, Lon = 140, DepthKm = 10 }, Magnitude = 6.5, WarnAreas = ["茨城県南部"], Source = "wolfx",
        })],
    };

    static async Task Until(Func<bool> ok)
    {
        for (var i = 0; i < 200 && !ok(); i++) await Task.Delay(25);
        Assert.IsTrue(ok());
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public async Task OIDCの無い公開モードと家族用には管理画面が無い(bool open, bool oidc)
    {
        await using var s = await Start(open, oidc);
        foreach (var path in new[] { "/admin", "/admin/", "/ADMIN", "/admin/switch", "/admin/notice", "/%61dmin" })
        {
            // 家族用は、知らない道としてログインへ送る
            var want = oidc ? HttpStatusCode.Found : HttpStatusCode.NotFound;
            Assert.AreEqual(want, (await Send(s, path)).Status, path);
        }
        if (open)
            foreach (var path in new[] { "/auth/login", "/auth/callback" }) Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, path)).Status, path);
        var page = open ? (await Send(s, "/")).Body : "";
        Assert.DoesNotContain("/admin", page);
    }

    [TestMethod]
    public async Task 役割を持ってログインした人だけが開ける()
    {
        await using var s = await Start();
        var (status, _, raw) = await Send(s, "/admin");
        Assert.AreEqual(HttpStatusCode.Found, status);
        Assert.AreEqual("/auth/login?to=/admin", raw.Headers.Location!.OriginalString);
        Assert.AreEqual("no-store", CacheOf(raw));
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await Send(s, "/admin", accept: "application/json")).Status);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await Switch(s, "__Host-sonae_session=x", "eew", false)).Status);

        var refused = await Callback(s, "staff");
        Assert.AreEqual(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.DoesNotContain(c => c.StartsWith("__Host-sonae_session", StringComparison.Ordinal), CookiesOf(refused));

        var set = CookiesOf(await Callback(s, "admin")).Single(c => c.StartsWith("__Host-sonae_session=", StringComparison.Ordinal));
        Assert.EndsWith("; Max-Age=43200; Path=/; HttpOnly; Secure; SameSite=Lax", set);
        var cookie = set.Split(';')[0];
        var page = await Send(s, "/admin", cookie);
        Assert.AreEqual(HttpStatusCode.OK, page.Status);
        Assert.Contains("テスト 太郎", page.Body);
        Assert.AreEqual("no-store", CacheOf(page.Raw));
        Assert.AreEqual("DENY", page.Raw.Headers.GetValues("x-frame-options").Single());
        Assert.IsNull(page.Raw.Headers.Age);

        var gone = await Send(s, "/auth/logout", cookie, "POST", []);
        Assert.AreEqual(HttpStatusCode.OK, gone.Status);
        Assert.Contains("/auth/login?to=/admin", gone.Body);
        Assert.AreEqual(HttpStatusCode.Found, (await Send(s, "/admin", cookie)).Status);
    }

    sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead;
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Ahead;
        public override long GetTimestamp() => base.GetTimestamp() + (long)(Ahead.TotalSeconds * TimestampFrequency);
    }

    [TestMethod]
    public async Task ログインは使っていても12時間で切れる()
    {
        var clock = new Clock();
        await using var s = await Start(time: clock);
        var cookie = await Login(s);
        clock.Ahead = TimeSpan.FromHours(11.9);
        var (status, _, raw) = await Send(s, "/admin", cookie);
        Assert.AreEqual(HttpStatusCode.OK, status);
        Assert.IsEmpty(CookiesOf(raw));
        clock.Ahead = TimeSpan.FromHours(12.1);
        Assert.AreEqual(HttpStatusCode.Found, (await Send(s, "/admin", cookie)).Status);
    }

    [TestMethod]
    [DataRow("https://evil.example", "cross-site")]
    [DataRow(Site, "cross-site")]
    [DataRow(Site, "same-site")]
    [DataRow("null", null)]
    [DataRow(null, "same-origin")]
    [DataRow(null, null)]
    public async Task ほかのサイトから送らせた書き込みは受けない(string? origin, string? site)
    {
        await using var s = await Start();
        var cookie = await Login(s);
        foreach (var (path, form) in new[] { ("/admin/switch", new[] { ("name", "eew"), ("on", "false") }), ("/admin/notice", [("text", "x"), ("on", "true")]) })
            Assert.AreEqual(HttpStatusCode.Forbidden, (await Send(s, path, cookie, "POST", form, origin, site)).Status, path);
        // GET では替えられない
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, "/admin/switch?name=eew&on=false", cookie)).Status);
        Assert.AreEqual(0, s.Get<SiteControls>().Now.Rev);
    }

    /// <summary>書いたとおりのパスで送る。答えの番号と本文を返す</summary>
    async Task<(int Status, string Text)> Raw(Server s, string method, string target, string headers = "")
    {
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(s.Http.BaseAddress!.Host, s.Http.BaseAddress.Port, Stop);
        var stream = tcp.GetStream();
        const string form = "name=eew&on=false";
        var body = method == "GET" ? "" : $"content-type: application/x-www-form-urlencoded\r\norigin: {Site}\r\ncontent-length: {form.Length}\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"{method} {target} HTTP/1.1\r\nhost: 127.0.0.1\r\naccept: text/html\r\nconnection: close\r\n{headers}{body}\r\n{(body.Length > 0 ? form : "")}"), Stop);
        using var reader = new StreamReader(stream);
        var text = await reader.ReadToEndAsync(Stop);
        return (int.Parse(text.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture), text);
    }

    [TestMethod]
    public async Task どう書いてもログインと合言葉を抜けられない()
    {
        await using var s = await Start();
        // ログインしていない: 302 はログインへ、308 は末尾の / を外した先へ送るだけ
        foreach (var path in new[] { "/admin", "/admin/switch", "/admin/notice" })
            foreach (var method in new[] { "GET", "HEAD", "POST", "PUT", "DELETE" })
                foreach (var way in PublicModeTests.Ways(path))
                {
                    var (status, text) = await Raw(s, method == "HEAD" ? "GET" : method, way);
                    Assert.Contains(status, new[] { 302, 308, 400, 401, 404 }, $"{method} {way}");
                    Assert.DoesNotContain("今の接続", text, way);
                    Assert.DoesNotContain("s-maxage", text, way);
                }
        Assert.AreEqual(0, s.Get<SiteControls>().Now.Rev);

        await using var f = await Start(front: "aikotoba");
        foreach (var path in new[] { "/admin", "/admin/switch", "/auth/login", "/auth/callback", "/auth/logout" })
            foreach (var way in PublicModeTests.Ways(path))
                foreach (var method in new[] { "GET", "POST" }) Assert.Contains((await Raw(f, method, way)).Status, new[] { 400, 403 }, $"{method} {way}");
        Assert.AreEqual(302, (await Raw(f, "GET", "/admin", $"{PublicGate.FrontHeader}: aikotoba\r\n")).Status);
    }

    [TestMethod]
    public async Task 管理者がふつうの画面を開いても同じ答えで覚えさせる()
    {
        await using var s = await Start();
        var cookie = await Login(s);
        foreach (var path in new[] { "/", "/api/page?view=1", "/api/snapshot?seq=0" })
        {
            // 管理者が先に開いて、覚えさせても
            var mine = await Send(s, path, cookie);
            var other = await Send(s, path);
            Assert.AreEqual(mine.Body, other.Body, path);
            Assert.AreEqual(CacheOf(mine.Raw), CacheOf(other.Raw), path);
            Assert.StartsWith("public", CacheOf(other.Raw), path);
            Assert.IsEmpty(CookiesOf(mine.Raw), path);
            foreach (var word in new[] { "テスト 太郎", "user-1", "/admin", "/auth/" }) Assert.DoesNotContain(word, other.Body, $"{path} {word}");
        }
        // 前の答えの控えがあっても、ログインの要る道は毎回確かめる
        Assert.AreEqual(HttpStatusCode.OK, (await Send(s, "/admin", cookie)).Status);
        Assert.AreEqual(HttpStatusCode.Found, (await Send(s, "/admin")).Status);
    }

    /// <summary>SSE を開き、届いたものを貯める</summary>
    async Task<(StringBuilder Text, IDisposable Stream)> Listen(Server s, long after = 0)
    {
        var res = await s.Http.GetAsync($"/api/stream?after={after}", HttpCompletionOption.ResponseHeadersRead, Stop);
        var stream = await res.Content.ReadAsStreamAsync(Stop);
        var got = new StringBuilder();
        _ = Task.Run(async () =>
        {
            var buffer = new byte[8192];
            try
            {
                while (await stream.ReadAsync(buffer, Stop) is > 0 and var n)
                    lock (got) got.Append(Encoding.UTF8.GetString(buffer, 0, n));
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        }, CancellationToken.None);
        return (got, res);
    }

    static bool Has(StringBuilder sb, string text)
    {
        lock (sb) return sb.ToString().Contains(text, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task お知らせは平文でその場で届き起動し直しても残る()
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        const string text = "<script>alert(1)</script> & 点検\r\nします";
        string cookie;
        var s = await Start(dir: dir);
        try
        {
            cookie = await Login(s);
            await Send(s, "/");
            var (got, stream) = await Listen(s);
            using var _ = stream;
            await Until(() => Has(got, "event: site\ndata: {\"rev\":0,\"notice\":null,\"eew\":true,\"push\":\"on\"}"));
            Assert.AreEqual(HttpStatusCode.SeeOther, (await Send(s, "/admin/notice", cookie, "POST", [("text", text), ("on", "true")])).Status);
            await Until(() => Has(got, "\"rev\":1,\"notice\":\"<script>alert(1)</script> & 点検 します\""));
            // 長すぎる文と、空の文
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Send(s, "/admin/notice", cookie, "POST", [("text", new string('あ', SiteControls.NoticeMax + 1)), ("on", "true")])).Status);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await Send(s, "/admin/notice", cookie, "POST", [("text", " \n"), ("on", "true")])).Status);
            Assert.AreEqual(1, s.Get<SiteControls>().Now.Rev);
        }
        finally
        {
            s.Http.Dispose();
            await s.App.StopAsync(Stop);
            await s.App.DisposeAsync();
            SqliteConnection.ClearAllPools();
        }
        await using var again = await Start(dir: dir);
        var page = (await Send(again, "/")).Body;
        Assert.DoesNotContain("<script>alert(1)", page);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; &amp; 点検 します", page);
        var admin = (await Send(again, "/admin", cookie)).Body;
        Assert.DoesNotContain("<script>alert(1)", admin);
        Assert.Contains("お知らせを出した", admin);
        Assert.AreEqual(HttpStatusCode.SeeOther, (await Send(again, "/admin/notice", cookie, "POST", [("text", ""), ("on", "false")])).Status);
        // しまっても、文は次に使えるように残す
        Assert.IsNull(again.Get<SiteControls>().View.Notice);
        Assert.Contains("点検 します", again.Get<SiteControls>().Now.Notice);
        Assert.Contains("data-testid=\"site-note\" hidden", (await Send(again, "/?x=1")).Body);
    }

    [TestMethod]
    public async Task 緊急地震速報を止めると画面とSSEと通知の全部から消える()
    {
        await using var s = await Start();
        var cookie = await Login(s);
        var receiver = s.Get<Receiver>();
        receiver.StartNotify();
        s.Get<Notifiers>().Pusher!.Save(To, PushKit.Subscription(To), PushPrefs.Default with { Eew = "everywhere" }, "");
        var (got, stream) = await Listen(s);
        using var _ = stream;
        await Until(() => Has(got, "event: site"));
        receiver.Emit(Eew("20261223090000"));
        await Until(() => Has(got, "event: eew") && s.Sent.Count == 1);
        const string detail = "/api/page?view=1&eew=20261223090000";
        Assert.Contains("茨城県南部", (await Send(s, detail)).Body);
        Assert.Contains("茨城県南部", (await Send(s, "/api/snapshot?seq=1")).Body);

        Assert.AreEqual(HttpStatusCode.SeeOther, (await Switch(s, cookie, "eew", false)).Status);
        await Until(() => Has(got, "\"eew\":false,\"push\":\"no-eew\""));
        lock (got) got.Clear();
        receiver.Emit(Eew("20261223090100"));
        // SSE の埋め直しにも出さない
        var (late, second) = await Listen(s);
        using var __ = second;
        await Until(() => Has(late, "event: site"));
        await Task.Delay(300, Stop);
        Assert.IsFalse(Has(got, "event: eew"));
        Assert.IsFalse(Has(late, "event: eew"));
        Assert.HasCount(1, s.Sent);
        foreach (var path in new[] { $"{detail}&site=1", "/api/page?view=1&site=1", "/api/snapshot?seq=1&site=1", "/?eew=20261223090000&y=1" })
            Assert.DoesNotContain("茨城県南部", (await Send(s, path)).Body, path);
        Assert.DoesNotContain("data-note=\"eew\" hidden", (await Send(s, "/?z=1")).Body);
        // まだ無い切り替えの番号の答えは、覚えさせない
        Assert.AreEqual("no-store", CacheOf((await Send(s, "/api/snapshot?seq=1&site=9")).Raw));

        await Switch(s, cookie, "eew", true);
        receiver.Emit(Eew("20261223090200"));
        await Until(() => Has(got, "event: eew") && s.Sent.Count == 2);
        Assert.Contains("茨城県南部", (await Send(s, $"{detail}&site=2")).Body);
    }

    [TestMethod]
    public async Task 状況の文字は使い回し切り替えたらすぐ作り直す()
    {
        await using var s = await Start();
        var clock = new Clock();
        var controls = s.Get<SiteControls>();
        var frames = new StatusFrames(s.Get<Receiver>(), s.Get<Relay>(), controls, clock);
        var first = frames.Now;
        Assert.StartsWith("event: status\n", first.All);
        Assert.EndsWith(first.Relay, first.All);
        Assert.AreSame(first, frames.Now);
        controls.Set("a", "eew", false);
        var off = frames.Now;
        Assert.Contains("\"eew\":false", off.Site);
        clock.Ahead = TimeSpan.FromSeconds(1);
        Assert.AreNotSame(off, frames.Now);
    }

    [TestMethod]
    public async Task 続けて受けたものは先のものを配り終えるのが遅くても番号の順に届く()
    {
        await using var s = await Start();
        var receiver = s.Get<Receiver>();
        using var slow = new ManualResetEventSlim();
        using var overtaken = new ManualResetEventSlim();
        // 1 番を配る途中で止まっている間に、別の情報源が 2 番を受ける
        s.Get<Broker>().Subscribe(e =>
        {
            if (e.Seq > 1) overtaken.Set();
            else
            {
                slow.Set();
                overtaken.Wait(500, Stop);
            }
        });
        var (got, stream) = await Listen(s);
        using var _ = stream;
        await Until(() => Has(got, "event: site"));
        var first = Task.Run(() => receiver.Emit(Eew("20261223090000")), Stop);
        slow.Wait(Stop);
        var second = Task.Run(() => receiver.Emit(Eew("20261223090100")), Stop);
        await Task.WhenAll(first, second);
        await Until(() => Has(got, "id: 2\n"));
        Assert.IsTrue(Has(got, "id: 1\n"));
    }

    [TestMethod]
    public async Task 緊急地震速報を止めていても多すぎる埋め直しには取り直させる()
    {
        await using var s = await Start();
        var receiver = s.Get<Receiver>();
        for (var i = 0; i <= Sse.BacklogLimit; i++) receiver.Emit(Eew($"20261223{i:d6}"));
        s.Get<SiteControls>().Set("a", "eew", false);
        var (got, stream) = await Listen(s);
        using var _ = stream;
        await Until(() => Has(got, "event: site"));
        Assert.IsTrue(Has(got, "event: resync"));
        Assert.IsFalse(Has(got, "event: eew"));
    }

    [TestMethod]
    [DataRow("push")]
    [DataRow("push-eew")]
    public async Task 通知だけを止めても画面には出す(string name)
    {
        await using var s = await Start();
        var cookie = await Login(s);
        var receiver = s.Get<Receiver>();
        receiver.StartNotify();
        s.Get<Notifiers>().Pusher!.Save(To, PushKit.Subscription(To), PushPrefs.Default with { Eew = "everywhere" }, "");
        await Switch(s, cookie, name, false);
        var (got, stream) = await Listen(s);
        using var _ = stream;
        await Until(() => Has(got, name == "push" ? "\"push\":\"off\"" : "\"push\":\"no-eew\""));
        receiver.Emit(Eew("20261223090000"));
        await Until(() => Has(got, "event: eew"));
        await Task.Delay(300, Stop);
        Assert.IsEmpty(s.Sent);

        // 全部止めている間だけ、新しい登録を断る (登録済みの条件は替えられる)
        async Task<HttpStatusCode> Register(string to)
        {
            var sub = PushKit.Subscription(to);
            using var r = new HttpRequestMessage(HttpMethod.Put, "/api/push")
            {
                Content = new StringContent($$"""{"subscription":{"endpoint":"{{to}}","keys":{"p256dh":"{{sub.P256dh}}","auth":"{{sub.Auth}}"} },"prefs":{} }""", Encoding.UTF8, "application/json"),
            };
            return (await s.Http.SendAsync(r, Stop)).StatusCode;
        }
        Assert.AreEqual(name == "push" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK, await Register("https://fcm.googleapis.com/fcm/send/new"));
        Assert.AreEqual(HttpStatusCode.OK, await Register(To));
    }

    [TestMethod]
    public void 切り替えの知らせ先の1つが投げても残りに届く()
    {
        using var kit = new TempDb();
        var controls = new SiteControls(kit.Db, new Settings { Public = true }, TimeProvider.System);
        var told = 0;
        controls.Changed += () => throw new InvalidOperationException("x");
        controls.Changed += () => told++;
        Assert.IsTrue(controls.Set("a", "eew", false));
        Assert.AreEqual(1, told);
        Assert.IsFalse(controls.Now.Eew);
    }

    sealed class FakeSource(string id, int fails = 0) : ISource
    {
        public int Runs, Open;
        public string Id => id;
        public SourceStatus Status() => new() { Id = id, State = Open > 0 ? "connected" : "stopped", Since = "2026-12-23T00:00:00Z" };
        public async Task RunAsync(CancellationToken stop)
        {
            if (Interlocked.Increment(ref Runs) <= fails) throw new InvalidOperationException("database is locked");
            Interlocked.Increment(ref Open);
            try
            {
                await Task.Delay(Timeout.Infinite, stop);
            }
            finally
            {
                await Task.Delay(50, CancellationToken.None);
                Interlocked.Decrement(ref Open);
            }
        }
    }

    [TestMethod]
    public async Task 情報源を止めると接続を切り再開するとつなぎ直す()
    {
        await using var s = await Start();
        var cookie = await Login(s);
        var (p2p, usgs) = (new FakeSource("p2p"), new FakeSource("usgs"));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        s.Get<Receiver>().Watch([p2p, usgs], stop.Token);
        await Until(() => p2p.Open == 1 && usgs.Open == 1);
        await Switch(s, cookie, "source:p2p", false);
        await Until(() => p2p.Open == 0);
        Assert.AreEqual(1, usgs.Open);
        var status = s.Get<Receiver>().Statuses().Single(x => x.Id == "p2p");
        Assert.AreEqual(("off", "運営者が止めています"), (status.State, status.Reason));
        Assert.Contains("運営者が止めています", (await Send(s, "/api/page?view=1&site=1")).Body);
        // すぐに入れ直しても、前の接続が終わってからつなぐ
        await Switch(s, cookie, "source:p2p", true);
        await Switch(s, cookie, "source:p2p", false);
        await Switch(s, cookie, "source:p2p", true);
        await Until(() => p2p.Open == 1 && p2p.Runs >= 2);
        await Task.Delay(200, Stop);
        Assert.AreEqual(1, p2p.Open);
        await stop.CancelAsync();
        await Until(() => p2p.Open == 0 && usgs.Open == 0);
        await Switch(s, cookie, "source:usgs", false);
        await Switch(s, cookie, "source:usgs", true);
        await Task.Delay(100, Stop);
        Assert.AreEqual(1, usgs.Runs);
    }

    [TestMethod]
    public async Task 受信が例外で止まったら起こし直す()
    {
        await using var s = await Start();
        var p2p = new FakeSource("p2p", fails: 2);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        s.Get<Receiver>().RestartMs = 1;
        s.Get<Receiver>().Watch([p2p], stop.Token);
        await Until(() => p2p.Open == 1);
        Assert.AreEqual(3, p2p.Runs);
        await stop.CancelAsync();
        await Until(() => p2p.Open == 0);
    }

    [TestMethod]
    [DataRow("source:axis")]
    [DataRow("source:trem")]
    [DataRow("source:jshis")]
    [DataRow("source:<b>")]
    [DataRow("source:")]
    [DataRow("p2p")]
    [DataRow("")]
    public async Task 公開で使えない源と知らないものは切り替えられない(string name)
    {
        await using var s = await Start();
        var cookie = await Login(s);
        foreach (var on in new[] { true, false }) Assert.AreEqual(HttpStatusCode.BadRequest, (await Switch(s, cookie, name, on)).Status);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await Send(s, "/admin/switch", cookie, "POST", [("name", "eew"), ("on", "maybe")])).Status);
        Assert.AreEqual(0, s.Get<SiteControls>().Now.Rev);
        Assert.IsEmpty(s.Get<SiteControls>().Log(10));
    }

    [TestMethod]
    public async Task 替えた記録は残り消せない()
    {
        await using var s = await Start();
        var cookie = await Login(s);
        await Switch(s, cookie, "source:p2p", false);
        await Switch(s, cookie, "source:p2p", false);
        await Switch(s, cookie, "eew", false);
        await Switch(s, cookie, "source:seisjs", false);
        var log = s.Get<SiteControls>().Log(10);
        Assert.AreSequenceEqual(["Wolfx SeisJS (有志の観測点の揺れ・非公式)を止めた", "緊急地震速報を止めた", "P2P地震情報を止めた"], log.Select(l => l.What));
        Assert.AreEqual("テスト 太郎", log[0].Who);
        foreach (var sql in new[] { "DELETE FROM admin_log", "UPDATE admin_log SET who = 'x'" })
            Assert.ThrowsExactly<SqliteException>(() => s.Get<Database>().Use(c => Sql.Run(c, sql)));
        Assert.HasCount(3, s.Get<SiteControls>().Log(10));
    }

    [TestMethod]
    public async Task 接続の数と通知の結果を数えて宛先は残さない()
    {
        const string gone = "https://fcm.googleapis.com/fcm/send/gone";
        await using var s = await Start();
        var cookie = await Login(s);
        var stats = s.Get<UsageStats>();
        var (one, first) = await Listen(s);
        var (two, second) = await Listen(s);
        await Until(() => stats.Open == 2 && Has(one, "event: site") && Has(two, "event: site"));
        Assert.Contains("data-testid=\"open\">2</p>", (await Send(s, "/admin", cookie)).Body);
        first.Dispose();
        await Until(() => stats.Open == 1);
        // 閉じても、その分の最大は残る
        Assert.AreEqual(2, stats.Most(60).Count);
        second.Dispose();
        await Until(() => stats.Open == 0);

        foreach (var to in new[] { To, gone }) s.Get<Notifiers>().Pusher!.Save(to, PushKit.Subscription(to), PushPrefs.Default with { Eew = "everywhere" }, "");
        s.Get<Receiver>().StartNotify();
        s.Get<Receiver>().Emit(Eew("20261223090000"));
        await Until(() => stats.PushTotal(1) is { Ok: 1, Gone: 1 });
        var row = stats.Pushes(10).Single();
        Assert.AreEqual(("eew", 0L, 0L), (row.Type, row.Error, row.Dropped));
        Assert.IsTrue(row.Ms is >= 0 and < 30_000);
        var body = (await Send(s, "/admin", cookie)).Body;
        Assert.Contains("届けた 1・失敗 0・期限切れ 0・登録が消えた 1", body);
        foreach (var secret in new[] { "fcm.googleapis.com", "127.0.0.1" }) Assert.DoesNotContain(secret, body, secret);
    }

    [TestMethod]
    public async Task 統計は1分ごとに書き30日で消す()
    {
        using var kit = new TempDb();
        var clock = new Clock();
        var settings = new Settings { Public = true, OidcIssuer = "x", OidcClientId = "x", OidcClientSecret = "x" };
        using var stats = new UsageStats(kit.Db, settings, clock);
        var minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        long Count() => kit.Db.Use(c => (long)Sql.Scalar(c, "SELECT count(*) FROM connection_stats")!);
        for (var i = UsageStats.Days * 24 * 60 + 10; i > 0; i -= 60) stats.Write(minute - i);
        var kept = Count();
        Assert.AreEqual(UsageStats.Days * 24, kept);
        using (stats.Enter())
        using (stats.Enter())
            stats.Write(minute - 1);
        // 開いたままのものは、次の分の最大にも入る
        stats.Write(minute);
        Assert.AreEqual(2, stats.Most(10).Count);
        Assert.AreEqual(kept + 2, Count());
        var day = stats.Series(5, 288);
        Assert.HasCount(288, day);
        Assert.AreEqual(2, day.Max());
        Assert.Contains(v => v is null, day);
        await Task.CompletedTask;
    }

    [TestMethod]
    public void 統計を書けなかった分は次に書く()
    {
        using var kit = new TempDb();
        var settings = new Settings { Public = true, OidcIssuer = "x", OidcClientId = "x", OidcClientSecret = "x" };
        using var stats = new UsageStats(kit.Db, settings, TimeProvider.System);
        var minute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
        void Run(string sql) => kit.Db.Use(c => Sql.Run(c, sql));
        var notice = new Notice { Event = new("quake", ""), Tag = "", Level = 1, Title = "", Body = "", Url = "/", Urgency = "high", Ttl = 60, Sticky = false, Closing = false, At = 0 };
        stats.Enter().Dispose();
        stats.Delivered(notice, "ok");
        Run("ALTER TABLE push_stats RENAME TO away");
        stats.Write(minute - 1);
        stats.Delivered(notice, "ok");
        Run("ALTER TABLE away RENAME TO push_stats");
        stats.Write(minute);
        Assert.AreEqual(2, stats.PushTotal(1).Ok);
        Assert.AreEqual(1, stats.Most(10).Count);
    }

    [TestMethod]
    [DataRow(0, 4)]
    [DataRow(4, 4)]
    [DataRow(5, 10)]
    [DataRow(21, 40)]
    [DataRow(3000, 4000)]
    public void 目盛りは半分も整数になる(int max, int top) => Assert.AreEqual(top, AdminView.TopOf(max));

    [TestMethod]
    public void 線は記録の無い所で切れる() =>
        Assert.AreEqual("M0 100h0L25 50M75 0h0L100 100", AdminView.PathOf([0, 2, null, 4, 0], 4));
}
