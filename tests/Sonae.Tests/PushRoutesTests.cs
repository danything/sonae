using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Sonae.Tests;

/// <summary>/api/push・/api/webhooks とその test の道。本物の Kestrel を空いているポートで立てて叩く</summary>
[TestClass]
public sealed class PushRoutesTests
{
    public TestContext TestContext { get; set; } = null!;

    sealed class Server : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }
        public required string Dir { get; init; }
        public required PushKit.FakeHttp Sent { get; init; }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
            SqliteConnection.ClearAllPools();
            await TempDir.DeleteAsync(Dir);
        }
    }

    /// <summary>手元の開発のログイン無し (人は dev)。vapid なら VAPID の鍵を入れる。送る先は偽の HTTP</summary>
    async Task<Server> Start(bool vapid)
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        var jwk = Vapid.NewPrivateJwk();
        var env = new Dictionary<string, string>
        {
            ["PUBLIC_URL"] = "https://s.example",
        };
        if (vapid) env["VAPID_PRIVATE_JWK"] = jwk;
        var settings = new Settings
        {
            DataDir = dir,
            Urls = "http://127.0.0.1:0",
            AuthDisabledRequested = true,
            ReceiveOff = true,
            PublicUrl = "https://s.example",
            Env = name => env.GetValueOrDefault(name),
        };
        var fake = new PushKit.FakeHttp(_ => HttpStatusCode.Created);
        var app = App.Build(settings, b => b.Services.AddSingleton(sp => new Notifiers(sp.GetRequiredService<Database>(), settings, new HttpClient(fake))));
        await app.StartAsync(TestContext.CancellationToken);
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        return new Server { App = app, Http = http, Dir = dir, Sent = fake };
    }

    static HttpRequestMessage Req(string path, string method = "GET", string? json = null, string type = "application/json", string? accept = null)
    {
        var r = new HttpRequestMessage(new HttpMethod(method), path);
        if (json is not null) r.Content = new StringContent(json, Encoding.UTF8, type);
        if (accept is not null) r.Headers.TryAddWithoutValidation("accept", accept);
        return r;
    }

    async Task<(HttpStatusCode Status, string? Type, string Body, HttpResponseMessage Res)> Send(Server s, HttpRequestMessage r)
    {
        var res = await s.Http.SendAsync(r, TestContext.CancellationToken);
        return (res.StatusCode, res.Content.Headers.ContentType?.ToString(), await res.Content.ReadAsStringAsync(TestContext.CancellationToken), res);
    }

    static string Subscription(string endpoint)
    {
        var sub = PushKit.Subscription(endpoint);
        return new JsonObject { ["endpoint"] = sub.Endpoint, ["keys"] = new JsonObject { ["p256dh"] = sub.P256dh, ["auth"] = sub.Auth } }.ToJsonString();
    }

    [TestMethod]
    public async Task 鍵が無ければWebPushは切ってあると返し登録は受けない()
    {
        await using var s = await Start(vapid: false);
        var get = await Send(s, Req("/api/push"));
        Assert.AreEqual(HttpStatusCode.OK, get.Status);
        Assert.AreEqual("application/json", get.Type);
        Assert.AreEqual("""{"enabled":false}""", get.Body);
        var put = await Send(s, Req("/api/push", "PUT", "{}", accept: "*/*"));
        Assert.AreEqual(HttpStatusCode.NotFound, put.Status);
        Assert.AreEqual("application/json; charset=utf-8", put.Type);
        Assert.AreEqual("""{"status":404,"message":"Web Push は切ってあります (VAPID の鍵がありません)"}""", put.Body);
        // Accept が無い (や HTML の) 読み込みには、既定のエラーの画面
        var html = await Send(s, Req("/api/push", "PUT", "{}"));
        Assert.AreEqual("text/html; charset=utf-8", html.Type);
        Assert.Contains("<h1>Web Push は切ってあります (VAPID の鍵がありません)</h1>", html.Body);
    }

    [TestMethod]
    public async Task 購読を登録し一覧に出し試しに送り解除する()
    {
        await using var s = await Start(vapid: true);
        const string endpoint = "https://fcm.googleapis.com/fcm/send/a";
        var bad = await Send(s, Req("/api/push", "PUT", """{"subscription":{"endpoint":"https://evil.example/x"}}""", accept: "application/json"));
        Assert.AreEqual(HttpStatusCode.BadRequest, bad.Status);
        Assert.Contains("対応していない配信サービス", bad.Body);
        var notJson = await Send(s, Req("/api/push", "PUT", "x", accept: "application/json"));
        Assert.AreEqual(HttpStatusCode.BadRequest, notJson.Status);
        Assert.Contains("JSON の本文が要ります", notJson.Body);

        var put = await Send(s, Req("/api/push", "PUT", $$"""{"subscription":{{Subscription(endpoint)}},"prefs":{"eew":"off"},"label":"Chrome"}"""));
        Assert.AreEqual("""{"ok":true}""", put.Body);
        var list = JsonNode.Parse((await Send(s, Req("/api/push"))).Body)!;
        Assert.IsTrue((bool)list["enabled"]!);
        Assert.HasCount(87, (string)list["publicKey"]!);
        var sub = list["subscriptions"]![0]!;
        Assert.AreEqual(endpoint, (string)sub["endpoint"]!);
        Assert.AreEqual("Chrome", (string)sub["label"]!);
        Assert.AreEqual("""{"home":null,"eew":"off","quake":"everywhere","tsunami":"everywhere","volcano":"everywhere","weather":"nearby"}""", sub["prefs"]!.ToJsonString());

        // お出かけ先: 市町村と、そこから引いた地域だけを受ける
        Task<(HttpStatusCode Status, string? Type, string Body, HttpResponseMessage Res)> Away(string place, long until, string ep = endpoint) =>
            Send(s, Req("/api/push/away", "PUT", $$"""{"endpoint":"{{ep}}","place":{{place}},"until":{{until}}}""", accept: "application/json"));
        const string town = """{"code":"1020100","name":"群馬県前橋市","quake":null,"office":"100000","ichiji":"100010","tsunami":[]}""";
        var soonest = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
        Assert.AreEqual(HttpStatusCode.BadRequest, (await Away("""{"code":"x"}""", soonest)).Status);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await Away(town, 1)).Status);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Away(town, soonest, "https://fcm.googleapis.com/fcm/send/b")).Status);
        Assert.AreEqual("""{"ok":true}""", (await Away(town, soonest)).Body);
        using (var db = new SqliteConnection($"Data Source={Path.Combine(s.Dir, "sonae.db")};Pooling=False"))
        {
            db.Open();
            Assert.AreEqual(soonest, Sql.Scalar(db, "SELECT away_until FROM push_subscriptions"));
            Assert.AreEqual(town, Sql.Text(db, "SELECT away FROM push_subscriptions"));
        }
        Assert.AreEqual("""{"ok":true}""", (await Away("null", 0)).Body);

        var missing = await Send(s, Req("/api/push/test", "POST", """{"endpoint":"https://fcm.googleapis.com/fcm/send/b"}""", accept: "application/json"));
        Assert.AreEqual(HttpStatusCode.NotFound, missing.Status);
        for (var i = 0; i < 5; i++)
            Assert.AreEqual("""{"result":"ok"}""", (await Send(s, Req("/api/push/test", "POST", $$"""{"endpoint":"{{endpoint}}"}"""))).Body);
        Assert.HasCount(5, s.Sent.Calls);
        Assert.AreEqual("60", s.Sent.Calls[0].Headers["ttl"]);
        // 1 人 10 分に 5 回まで
        var soon = await Send(s, Req("/api/push/test", "POST", $$"""{"endpoint":"{{endpoint}}"}"""));
        Assert.AreEqual(HttpStatusCode.TooManyRequests, soon.Status);
        Assert.AreSequenceEqual(new[] { "600" }, soon.Res.Headers.GetValues("retry-after").ToArray());
        Assert.AreEqual("""{"message":"試しの通知は続けて送れません。600 秒後に送れます"}""", soon.Body);

        var noEndpoint = await Send(s, Req("/api/push", "DELETE", "{}", accept: "application/json"));
        Assert.AreEqual("""{"status":400,"message":"endpoint が要ります"}""", noEndpoint.Body);
        Assert.AreEqual("""{"ok":true}""", (await Send(s, Req("/api/push", "DELETE", $$"""{"endpoint":"{{endpoint}}"}"""))).Body);
        Assert.AreEqual("""{"ok":false}""", (await Send(s, Req("/api/push", "DELETE", $$"""{"endpoint":"{{endpoint}}"}"""))).Body);
    }

    [TestMethod]
    public async Task WebhookはJSONだけ受けホストだけを返す()
    {
        await using var s = await Start(vapid: false);
        var xml = await Send(s, Req("/api/webhooks", "POST", "{}", "application/xml", accept: "application/json"));
        Assert.AreEqual(HttpStatusCode.UnsupportedMediaType, xml.Status);
        var bad = await Send(s, Req("/api/webhooks", "POST", """{"url":"ftp://x/y"}""", accept: "application/json"));
        Assert.AreEqual("""{"status":400,"message":"http か https の URL を入れてください"}""", bad.Body);
        var add = await Send(s, Req("/api/webhooks", "POST", """{"url":"  https://discord.com/api/webhooks/1/secret  ","prefs":{}}"""));
        Assert.AreEqual("""{"id":1}""", add.Body);
        var list = await Send(s, Req("/api/webhooks"));
        Assert.DoesNotContain("secret", list.Body);
        var w = JsonNode.Parse(list.Body)!["webhooks"]![0]!;
        Assert.AreEqual("discord.com", (string)w["host"]!);
        Assert.IsNull(w["lastStatus"]);
        Assert.AreEqual("""{"count":1}""", (await Send(s, Req("/api/webhooks", "PUT", """{"prefs":{"eew":"off"}}"""))).Body);

        Assert.AreEqual("""{"result":"ok"}""", (await Send(s, Req("/api/webhooks/test", "POST", """{"id":1}"""))).Body);
        var sent = JsonNode.Parse(s.Sent.Calls[0].Body)!;
        Assert.AreEqual("sonae の試しの通知\nこの Webhook に通知が届きます。\n<https://s.example/>", (string)sent["content"]!);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, Req("/api/webhooks/test", "POST", """{"id":"1"}""", accept: "application/json"))).Status);
        var after = JsonNode.Parse((await Send(s, Req("/api/webhooks"))).Body)!["webhooks"]![0]!;
        Assert.AreEqual("ok", (string)after["lastStatus"]!);

        Assert.AreEqual(HttpStatusCode.BadRequest, (await Send(s, Req("/api/webhooks", "DELETE", """{"id":"1"}""", accept: "application/json"))).Status);
        Assert.AreEqual("""{"ok":true}""", (await Send(s, Req("/api/webhooks", "DELETE", """{"id":1}"""))).Body);
        Assert.AreEqual("""{"webhooks":[]}""", (await Send(s, Req("/api/webhooks"))).Body);
    }

    [TestMethod]
    public async Task 使えないメソッドは405で使えるものを並べる()
    {
        await using var s = await Start(vapid: false);
        foreach (var (path, method, allow) in new[]
        {
            ("/api/push", "POST", "GET, PUT, DELETE, HEAD"),
            ("/api/push/test", "GET", "POST"),
            ("/api/webhooks", "PATCH", "GET, POST, PUT, DELETE, HEAD"),
            ("/api/webhooks/test", "DELETE", "POST"),
        })
        {
            var r = await Send(s, Req(path, method, method == "GET" ? null : "{}"));
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, r.Status, path);
            Assert.AreEqual(allow, string.Join(", ", r.Res.Content.Headers.Allow), path);
            Assert.AreEqual($"{method} method not allowed", r.Body);
        }
        var head = await Send(s, Req("/api/push", "HEAD"));
        Assert.AreEqual(HttpStatusCode.OK, head.Status);
        Assert.AreEqual("", head.Body);
    }
}
