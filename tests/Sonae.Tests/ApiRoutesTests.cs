using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>残りの /api の道 (speech・livecams・marine・roads・volcano-ash・typhoon-*・tide)。本物の Kestrel で叩く</summary>
[TestClass]
public sealed class ApiRoutesTests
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

    /// <summary>手元の開発のログイン無し (人は dev)。voice があれば、それを家の VOICEVOX にする</summary>
    async Task<Server> Start(Voicevox? voice = null, Dictionary<string, string>? env = null)
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        env ??= [];
        var settings = new Settings
        {
            DataDir = dir,
            Urls = "http://127.0.0.1:0",
            AuthDisabledRequested = true,
            ReceiveOff = true,
            Env = name => env.GetValueOrDefault(name),
        };
        var app = App.Build(settings, b => b.Services.AddSingleton(new Speech(voice)));
        await app.StartAsync(TestContext.CancellationToken);
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        return new Server { App = app, Http = http, Dir = dir };
    }

    static HttpRequestMessage Req(string path, string method = "GET", string? body = null, string type = "application/json", string? accept = null)
    {
        var r = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null) r.Content = new StringContent(body, Encoding.UTF8, type);
        if (accept is not null) r.Headers.TryAddWithoutValidation("accept", accept);
        return r;
    }

    async Task<(HttpStatusCode Status, string? Type, string Body, HttpResponseMessage Res)> Send(Server s, HttpRequestMessage r)
    {
        var res = await s.Http.SendAsync(r, TestContext.CancellationToken);
        return (res.StatusCode, res.Content.Headers.ContentType?.ToString(), await res.Content.ReadAsStringAsync(TestContext.CancellationToken), res);
    }

    static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.NonValidated.TryGetValues(name, out var v) || res.Content.Headers.NonValidated.TryGetValues(name, out v) ? string.Join(", ", v) : null;

    async Task<Voicevox> Connected()
    {
        var v = new Voicevox(new FakeEngine(), () => PushKit.Now);
        Assert.IsTrue(await v.Check());
        for (var i = 0; i < 500 && v.Busy; i++) await Task.Delay(5, TestContext.CancellationToken);
        return v;
    }

    [TestMethod]
    public async Task VOICEVOXが無ければ使えないと返し音は503()
    {
        await using var s = await Start();
        var get = await Send(s, Req("/api/speech"));
        Assert.AreEqual("application/json", get.Type);
        Assert.StartsWith("""{"available":false,""", get.Body);
        var post = await Send(s, Req("/api/speech", "POST", """{"text":"x"}""", accept: "application/json"));
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, post.Status);
        Assert.AreEqual("""{"status":503,"message":"VOICEVOX は使っていません"}""", post.Body);
        var delete = await Send(s, Req("/api/speech", "DELETE", "{}"));
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, delete.Status);
        Assert.AreEqual("GET, POST, HEAD", Header(delete.Res, "allow"));
    }

    [TestMethod]
    public async Task 決まった文の音を返す()
    {
        await using var s = await Start(await Connected());
        var wav = await Send(s, Req("/api/speech", "POST", $$"""{"text":"{{Readout.Sample}}"}"""));
        Assert.AreEqual(HttpStatusCode.OK, wav.Status);
        Assert.AreEqual("audio/wav", wav.Type);
        Assert.AreEqual("private, no-store", Header(wav.Res, "cache-control"));
        Assert.EndsWith(Readout.Sample, wav.Body);
        var unknown = await Send(s, Req("/api/speech", "POST", """{"text":"勝手な文です。"}"""));
        Assert.AreEqual(HttpStatusCode.NotFound, unknown.Status);
        Assert.AreEqual("text/plain; charset=utf-8", unknown.Type);
        Assert.AreEqual("この文は読み上げられません", unknown.Body);
        var tooLong = await Send(s, Req("/api/speech", "POST", $$"""{"text":"{{new string('あ', 501)}}"}""", accept: "application/json"));
        Assert.AreEqual("""{"status":400,"message":"text (500 字まで) が要ります"}""", tooLong.Body);
        var notJson = await Send(s, Req("/api/speech", "POST", "x", accept: "application/json"));
        Assert.AreEqual("""{"status":400,"message":"JSON の本文が要ります"}""", notJson.Body);
    }

    [TestMethod]
    public async Task 起動し直した後でも詳しい内容を開いた事象の原稿だけは音を返す()
    {
        var v = await Connected();
        await using var s = await Start(v);
        var store = s.App.Services.GetRequiredService<Store>();
        const string file = "jma/32-35_06_04_240613_VXSE53.xml";
        var body = Golden.Fixture(file);
        store.Ingest(new Incoming { Source = "jma", Key = file, Code = "VXSE53", Body = body, Items = JmaXml.ParseJmaXml(body, "VXSE53") });
        var quake = store.Quakes(1).Single();
        var text = Readout.Of(Notify.NoticeOf(new NoticeEvent("quake", quake), double.NegativeInfinity)!).First(p => !Readout.IsFixed(p));
        var ask = $$"""{"text":"{{text}}"}""";
        // 起動した後に受けていない事象の文は、まだ読ませない。一覧を開いただけでも足さない
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, Req("/api/speech", "POST", ask))).Status);
        await Send(s, Req("/api/page?view=1"));
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, Req("/api/speech", "POST", ask))).Status);
        await Send(s, Req($"/api/page?q={quake.Id}&view=1"));
        var wav = await Send(s, Req("/api/speech", "POST", ask));
        Assert.AreEqual(HttpStatusCode.OK, wav.Status);
        Assert.EndsWith(text, wav.Body);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Send(s, Req("/api/speech", "POST", """{"text":"勝手な文です。"}"""))).Status);
    }

    [TestMethod]
    public async Task 置いてあるものを渡す道は無ければ空で答え入れ物の期限を付ける()
    {
        await using var s = await Start();
        var live = await Send(s, Req("/api/livecams"));
        Assert.AreEqual("application/json", live.Type);
        Assert.AreEqual("no-store", Header(live.Res, "cache-control"));
        Assert.AreEqual("""{"enabled":false,"cams":{}}""", live.Body);
        var marine = await Send(s, Req("/api/marine"));
        Assert.AreEqual("private, max-age=60", Header(marine.Res, "cache-control"));
        // キーの並びも見る (type が先)
        Assert.AreEqual("""{"enabled":false,"fetchedAt":{},"data":{"type":"FeatureCollection","features":[]}}""", marine.Body);
        var roads = await Send(s, Req("/api/roads"));
        Assert.AreEqual("private, max-age=300", Header(roads.Res, "cache-control"));
        Assert.AreEqual("""{"enabled":false,"data":{"type":"FeatureCollection","features":[]}}""", roads.Body);
        // HEAD は本文を付けない
        var head = await Send(s, Req("/api/livecams", "HEAD"));
        Assert.AreEqual(HttpStatusCode.OK, head.Status);
        Assert.AreEqual("", head.Body);
        var post = await Send(s, Req("/api/roads", "POST", "{}"));
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, post.Status);
        Assert.AreEqual("GET, HEAD", Header(post.Res, "allow"));
    }

    [TestMethod]
    public async Task 海しるの点は全部の層が揃ってから長く覚えさせる()
    {
        await using var s = await Start(env: new() { ["MSIL_API_KEY"] = "test" });
        var cache = new LayerCache(s.App.Services.GetRequiredService<Database>());
        foreach (var l in Msil.Layers)
        {
            Assert.AreEqual("private, max-age=60", Header((await Send(s, Req("/api/marine"))).Res, "cache-control"), l.Kind);
            cache.Put(Msil.CacheId(l.Kind), """{"type":"FeatureCollection","features":[]}""");
        }
        Assert.AreEqual("private, max-age=3600", Header((await Send(s, Req("/api/marine"))).Res, "cache-control"));
    }

    [TestMethod]
    public async Task 降灰予報と台風の道はidとseriesの形を確かめる()
    {
        await using var s = await Start();
        foreach (var bad in new[] { "/api/volcano-ash", "/api/volcano-ash?id=VFVO56-x", "/api/volcano-ash?id=VFVO53-a%20b", "/api/volcano-ash?id=VFVO53-a/b" })
        {
            var r = await Send(s, Req(bad, accept: "application/json"));
            Assert.AreEqual(HttpStatusCode.BadRequest, r.Status, bad);
            Assert.AreEqual("""{"status":400,"message":"id が正しくありません"}""", r.Body);
        }
        // HEAD のエラーは Content-Length を付けない (JSON でも画面でも)
        foreach (var accept in new[] { "application/json", "text/html" })
        {
            var head = await Send(s, Req("/api/volcano-ash?id=x", "HEAD", accept: accept));
            Assert.AreEqual(HttpStatusCode.BadRequest, head.Status);
            Assert.IsNull(Header(head.Res, "content-length"), accept);
            Assert.IsNotNull(head.Type, accept);
        }
        var ash = await Send(s, Req("/api/volcano-ash?id=VFVO53-20261114090000_306"));
        Assert.AreEqual("""{"ash":null}""", ash.Body);
        Assert.AreEqual("private, max-age=60", Header(ash.Res, "cache-control"));
        foreach (var path in new[] { "/api/typhoon-probability", "/api/typhoon-track" })
        {
            var bad = await Send(s, Req($"{path}?series=typhoon-TC20a", accept: "application/json"));
            Assert.AreEqual("""{"status":400,"message":"series が正しくありません"}""", bad.Body);
        }
        var p = await Send(s, Req("/api/typhoon-probability?series=typhoon-TC2601"));
        Assert.AreEqual("""{"probability":null}""", p.Body);
        Assert.AreEqual("private, max-age=60", Header(p.Res, "cache-control"));
        var t = await Send(s, Req("/api/typhoon-track?series=typhoon-TC2601"));
        Assert.AreEqual("""{"points":[]}""", t.Body);
        Assert.AreEqual("private, no-cache", Header(t.Res, "cache-control"));
    }

    [TestMethod]
    public async Task 潮汐推算はキーが無ければ404で地点が無ければ404()
    {
        await using (var s = await Start())
        {
            var r = await Send(s, Req("/api/tide?station=0001"));
            Assert.AreEqual(HttpStatusCode.NotFound, r.Status);
            Assert.AreEqual("application/json", r.Type);
            Assert.AreEqual("no-store", Header(r.Res, "cache-control"));
            Assert.AreEqual("""{"error":"海しるの API のキーがありません"}""", r.Body);
        }
        await using (var s = await Start(env: new() { ["MSIL_API_KEY"] = "k" }))
        {
            var r = await Send(s, Req("/api/tide?station=0001"));
            Assert.AreEqual(HttpStatusCode.NotFound, r.Status);
            Assert.AreEqual("""{"error":"この地点の潮汐推算はありません"}""", r.Body);
        }
    }
}
