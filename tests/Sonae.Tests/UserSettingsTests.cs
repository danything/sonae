using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Sonae.Tests;

/// <summary>ログインした人の端末どうしでそろえる設定 (UserSettings)。項目ごとの新しさ・購読の条件・SSE・道・DB の移行</summary>
[TestClass]
public sealed class UserSettingsTests
{
    public TestContext TestContext { get; set; } = null!;

    static readonly Home Maebashi = new("1020100", "群馬県前橋市", new() { Code = "220", Name = "群馬県北部" }, "100000", "100010", []);
    const long Hour = 60 * 60_000;

    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>DB だけの組 (HTTP は立てない)</summary>
    sealed class Kit : IDisposable
    {
        public string Dir { get; } = Directory.CreateTempSubdirectory("sonae-shared-").FullName;
        public Clock Clock { get; } = new();
        public Database Db { get; }
        public UserSettings Shared { get; }
        public Pusher Pusher { get; }

        public Kit()
        {
            Db = new Database(new Settings { DataDir = Dir });
            Shared = new UserSettings(Db, Clock);
            Pusher = new Pusher(Db, PushKit.Vapid(), new HttpClient(new PushKit.FakeHttp(_ => HttpStatusCode.Created)));
        }

        public PushPrefs PrefsOf(string subject, string endpoint) => Pusher.List(subject).Single(s => s.Endpoint == endpoint).Prefs;

        public void Dispose()
        {
            Db.Dispose();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Dir, recursive: true);
        }
    }

    static SettingsChange All(PushPrefs prefs, string? only = null, long age = 0, bool create = true, string? endpoint = null) =>
        new() { Create = create, Endpoint = endpoint, Home = (prefs.Home, age), Scopes = (prefs, age), Only = (only, age) };

    static string J(PushPrefs? p) => p is null ? "null" : PushPrefsJson.ToJson(p);

    static string? Town(PushPrefs p) => p.Home?.Name;

    const string Phone = "https://fcm.googleapis.com/fcm/send/phone";
    const string Pc = "https://fcm.googleapis.com/fcm/send/pc";
    const string Other = "https://fcm.googleapis.com/fcm/send/other";

    [TestMethod]
    public void 初めてなら作り先に作られていれば変えずに返し無いものは作らない()
    {
        using var k = new Kit();
        Assert.IsNull(k.Shared.Put("u", All(PushPrefs.Default, create: false)));
        Assert.IsNull(k.Shared.Get("u"));
        var tokyo = PushPrefs.Default with { Home = PushKit.Tokyo };
        Assert.AreEqual(J(tokyo), J(k.Shared.Put("u", All(tokyo, "quake"))!.Prefs));
        // ほかの端末が先に作っていた。違う地域を黙って上書きしない
        var second = k.Shared.Put("u", All(PushPrefs.Default with { Home = Maebashi }))!;
        Assert.AreEqual("東京都千代田区", Town(second.Prefs));
        Assert.AreEqual("quake", second.Only);
        // 人ごとに別
        Assert.IsNull(k.Shared.Get("v"));
    }

    [TestMethod]
    public void 項目ごとに後から替えたほうが勝つ()
    {
        using var k = new Kit();
        k.Shared.Put("u", All(PushPrefs.Default with { Home = PushKit.Tokyo }));
        k.Clock.Now = k.Clock.Now.AddHours(3);
        k.Shared.Put("u", new SettingsChange { Home = (Maebashi, 0) });
        // つながらない間 (2 時間前) に替えた地域は、後から替えた地域に負ける。範囲は、ほかに替えた人がいないので入る
        var r = k.Shared.Put("u", new SettingsChange { Home = (null, 2 * Hour), Scopes = (PushPrefs.Default with { Eew = "off" }, 2 * Hour) })!;
        Assert.AreEqual("群馬県前橋市", Town(r.Prefs));
        Assert.AreEqual("off", r.Prefs.Eew);
        // 範囲の変更に地域は付いてこない
        r = k.Shared.Put("u", new SettingsChange { Scopes = (PushPrefs.Default with { Home = PushKit.Tokyo }, 0) })!;
        Assert.AreEqual("群馬県前橋市", Town(r.Prefs));
        // 時計のおかしい端末 (とても古い) でも落ちず、入れない
        Assert.AreEqual(r.Rev, k.Shared.Put("u", new SettingsChange { Only = ("quake", long.MaxValue) })!.Rev);
    }

    [TestMethod]
    public void ほかの地域は並びごとに後勝ちで範囲を替えても残り住んでいる地域と重なれば外れる()
    {
        using var k = new Kit();
        k.Shared.Put("u", All(PushPrefs.Default with { Home = PushKit.Tokyo }));
        var work = Maebashi with { Label = "職場" };
        k.Shared.Put("u", new SettingsChange { Places = ([work], 0) });
        // ほかの地域を知らない前の版の端末が、範囲を替えた
        var r = k.Shared.Put("u", new SettingsChange { Scopes = (PushPrefs.Default with { Eew = "off" }, 0) })!;
        Assert.AreEqual("職場 (群馬県前橋市)", r.Prefs.Places.Single().Shown);
        // つながらない間に外したものは、後から替えたほうに負ける
        k.Clock.Now = k.Clock.Now.AddHours(1);
        Assert.HasCount(1, k.Shared.Put("u", new SettingsChange { Places = ([], 2 * Hour) })!.Prefs.Places);
        Assert.IsEmpty(k.Shared.Put("u", new SettingsChange { Home = (Maebashi, 0) })!.Prefs.Places);
    }

    [TestMethod]
    public void 購読の条件はそろえていたものと送ってきたブラウザのものだけ替わる()
    {
        using var k = new Kit();
        var tokyo = PushPrefs.Default with { Home = PushKit.Tokyo };
        var maebashi = PushPrefs.Default with { Home = Maebashi };
        k.Pusher.Save("u", PushKit.Subscription(Pc), tokyo, "PC");
        k.Pusher.Save("u", PushKit.Subscription(Phone), maebashi, "スマホ");
        k.Pusher.Save("v", PushKit.Subscription(Other), tokyo, "別の人");
        var hooks = new Webhooks(k.Db, new HttpClient(), null);
        hooks.Add("u", "https://discord.com/api/webhooks/1/x", tokyo);

        // PC が先にそろえ始めても、スマホ (まだ選んでいない) の通知の地域は変えない
        k.Shared.Put("u", All(tokyo, endpoint: Pc));
        k.Shared.Put("u", new SettingsChange { Scopes = (PushPrefs.Default with { Tsunami = "off" }, 0) });
        Assert.AreEqual("off", k.PrefsOf("u", Pc).Tsunami);
        Assert.AreEqual(J(maebashi), J(k.PrefsOf("u", Phone)));

        // スマホが「ほかの端末の設定」を選ぶと、変更が無くても購読を合わせる。この後は一緒に替わる
        k.Shared.Put("u", new SettingsChange { Endpoint = Phone });
        Assert.AreEqual(PushKit.Tokyo.Name, Town(k.PrefsOf("u", Phone)));
        k.Shared.Put("u", new SettingsChange { Home = (Maebashi, 0) });
        Assert.AreEqual(Maebashi.Name, Town(k.PrefsOf("u", Phone)));
        Assert.AreEqual(Maebashi.Name, Town(k.PrefsOf("u", Pc)));

        // 別の人の購読は、その endpoint を送っても変えない。Webhook も変えない
        k.Shared.Put("u", new SettingsChange { Endpoint = Other });
        Assert.AreEqual(J(tokyo), J(k.PrefsOf("v", Other)));
        Assert.AreEqual(J(tokyo), J(hooks.List("u").Single().Prefs));
    }

    [TestMethod]
    public void つないだときと替わったときにその人の画面だけに送る()
    {
        using var k = new Kit();
        var (a, b, other) = (new List<string>(), new List<string>(), new List<string>());
        var stop = k.Shared.Connect("u", a.Add);
        k.Shared.Connect("u", b.Add);
        k.Shared.Connect("v", other.Add);
        Assert.AreSequenceEqual(new[] { $"event: settings\ndata: {{\"who\":\"{UserSettings.WhoOf("u")}\",\"settings\":null}}\n\n" }, a.ToArray());
        k.Shared.Put("u", All(PushPrefs.Default, "weather"));
        Assert.HasCount(2, b);
        Assert.Contains("\"only\":\"weather\"", b[1]);
        // 変わらなければ送らない
        k.Shared.Put("u", new SettingsChange { Only = ("weather", 0), Endpoint = Pc });
        Assert.HasCount(2, b);
        stop();
        k.Shared.Remove("u");
        Assert.HasCount(2, a);
        Assert.Contains("\"settings\":null", b[2]);
        Assert.HasCount(1, other);
        Assert.IsNull(k.Shared.Get("u"));
    }

    [TestMethod]
    public void 百八十日使わなければ消し開けば延びる()
    {
        using var k = new Kit();
        k.Shared.Put("u", All(PushPrefs.Default, "quake"));
        k.Shared.Put("v", All(PushPrefs.Default, "quake"));
        k.Clock.Now = k.Clock.Now.AddDays(100);
        k.Shared.Connect("u", _ => { })();
        k.Clock.Now = k.Clock.Now.AddDays(81);
        Assert.AreEqual(1, k.Shared.Prune());
        Assert.IsNotNull(k.Shared.Get("u"));
        Assert.IsNull(k.Shared.Get("v"));
    }

    [TestMethod]
    public void 前の版のDBから上げても前の版に戻しても読み書きできる()
    {
        var dir = Directory.CreateTempSubdirectory("sonae-db-").FullName;
        try
        {
            var path = Path.Combine(dir, "sonae.db");
            // 前の版 (15) の DB に、購読を 1 つ
            using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                c.Open();
                foreach (var sql in Db.Migrations.Take(15)) Sql.Run(c, sql);
                Sql.Run(c, "PRAGMA user_version = 15");
                Sql.Run(c, "INSERT INTO push_subscriptions VALUES ('e', 'u', 'p', 'a', '{\"eew\":\"warning\"}', 'l', 1, 2)");
            }
            using var now = Db.Open(path);
            Assert.AreEqual((long)Db.Migrations.Length, Sql.Scalar(now, "PRAGMA user_version"));
            Assert.AreEqual(0L, Sql.Scalar(now, "SELECT count(*) FROM user_settings"));
            Assert.AreEqual("{\"eew\":\"warning\"}", Sql.Text(now, "SELECT prefs FROM push_subscriptions"));
            // 前の版に戻しても、前の版の文 (列の名前を書いて足す) がそのまま通る。足した列は空か既定の値
            Sql.Run(now, "INSERT INTO push_subscriptions (endpoint, subject, p256dh, auth, prefs, label, created_at, updated_at) VALUES ('f', 'u', 'p', 'a', '{}', 'l', 1, 2)");
            Sql.Run(now, "INSERT INTO user_settings (subject, prefs, list_only, home_at, scopes_at, only_at, rev, used_at) VALUES ('u', '{}', NULL, 1, 1, 1, 1, 1)");
            Assert.AreEqual(2L, Sql.Scalar(now, "SELECT count(*) FROM push_subscriptions WHERE away IS NULL AND away_until IS NULL"));
            Assert.AreEqual(0L, Sql.Scalar(now, "SELECT places_at FROM user_settings"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    // --- 道と SSE (本物の Kestrel) ---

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

    /// <summary>OIDC と、信頼するネットワーク (この機械) の両方を持つサーバー</summary>
    async Task<Server> Start()
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        var app = App.Build(new Settings
        {
            DataDir = dir,
            Urls = "http://127.0.0.1:0",
            Production = true,
            OidcIssuer = "https://login.example/tenant/v2.0",
            OidcClientId = "test-client",
            OidcClientSecret = "shhh",
            ReceiveOff = true,
            ShutdownTimeout = TimeSpan.FromSeconds(1),
            Trust = TrustConfig.From(k => k == "TRUSTED_NETWORKS" ? "127.0.0.0/8,::1/128" : null),
        });
        await app.StartAsync(TestContext.CancellationToken);
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        return new Server { App = app, Http = http, Dir = dir };
    }

    static HttpRequestMessage Req(string method, string path, string? cookie, string? json = null)
    {
        var r = new HttpRequestMessage(new HttpMethod(method), path);
        r.Headers.TryAddWithoutValidation("accept", "application/json");
        if (cookie is not null) r.Headers.TryAddWithoutValidation("cookie", $"__Host-sonae_session={cookie}");
        if (json is not null) r.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return r;
    }

    async Task<(HttpStatusCode Status, string Body)> Send(Server s, HttpRequestMessage r)
    {
        using var res = await s.Http.SendAsync(r, TestContext.CancellationToken);
        return (res.StatusCode, await res.Content.ReadAsStringAsync(TestContext.CancellationToken));
    }

    /// <summary>SSE をつないで、初めに来る settings の data を返す。2 秒待って来なければ null</summary>
    async Task<string?> FirstSettings(Server s, string? cookie)
    {
        using var res = await s.Http.SendAsync(Req("GET", "/api/stream", cookie), HttpCompletionOption.ResponseHeadersRead, TestContext.CancellationToken);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(TestContext.CancellationToken));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            while (await reader.ReadLineAsync(limit.Token) is { } line)
                if (line == "event: settings") return (await reader.ReadLineAsync(limit.Token))!["data: ".Length..];
        }
        catch (OperationCanceledException) when (!TestContext.CancellationToken.IsCancellationRequested)
        {
            // 来なかった
        }
        return null;
    }

    [TestMethod]
    public async Task ログインした人だけが読み書きでき信頼するネットワークの人にはそろえない()
    {
        await using var s = await Start();
        var sessions = s.App.Services.GetRequiredService<Sessions>();
        var (me, you) = (sessions.Create("me", "私").Id, sessions.Create("you", "あなた").Id);
        var who = UserSettings.WhoOf("me");

        // 信頼するネットワークから来て、ログインしていない人 (全員で 1 人の扱い)
        var trusted = await Send(s, Req("PUT", "/api/settings", null, $$$"""{"who":"{{{UserSettings.WhoOf(Trust.TrustedSubject)}}}","create":true}"""));
        Assert.AreEqual(HttpStatusCode.NotFound, trusted.Status);
        Assert.IsNull(await FirstSettings(s, null));

        // ログインしていれば、信頼するネットワークの中でもその人として扱う
        Assert.AreEqual($$$"""{"who":"{{{who}}}","settings":null}""", await FirstSettings(s, me));
        var put = await Send(s, Req("PUT", "/api/settings", me,
            $$$"""{"who":"{{{who}}}","create":true,"changes":{"home":{"code":"1020100","name":"群馬県前橋市"},"scopes":{"eew":"off"},"only":"quake"},"age":{"home":5,"scopes":0,"only":0}}"""));
        Assert.AreEqual(HttpStatusCode.OK, put.Status);
        var saved = JsonNode.Parse(put.Body)!["settings"]!;
        Assert.AreEqual("1020100", (string)saved["prefs"]!["home"]!["code"]!);
        Assert.AreEqual("off", (string)saved["prefs"]!["eew"]!);
        Assert.AreEqual("quake", (string)saved["only"]!);
        Assert.AreEqual(put.Body, await FirstSettings(s, me));
        Assert.Contains("\"settings\":null", (await FirstSettings(s, you))!);

        // 別の人の印・読めない値・JSON でない本文は断り、変えない
        foreach (var (cookie, body, status) in new[]
        {
            (you, $$$"""{"who":"{{{who}}}","changes":{"home":null}}""", HttpStatusCode.Conflict),
            (me, $$$"""{"who":"{{{who}}}","changes":{"home":{"code":"x"} } }""", HttpStatusCode.BadRequest),
            (me, $$$"""{"who":"{{{who}}}","changes":{"only":"all"}}""", HttpStatusCode.BadRequest),
            (me, $$$"""{"who":"{{{who}}}","changes":{"scopes":1}}""", HttpStatusCode.BadRequest),
            (me, $$$"""{"who":"{{{who}}}","changes":{"only":"weather"}}""", HttpStatusCode.BadRequest),
            (me, "x", HttpStatusCode.BadRequest),
        })
            Assert.AreEqual(status, (await Send(s, Req("PUT", "/api/settings", cookie, body))).Status, body);
        Assert.AreEqual(put.Body, await FirstSettings(s, me));
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await Send(s, Req("GET", "/api/settings", me))).Status);

        // DB に持つのは sub と設定 (と替えた・使った時刻) だけ
        var columns = s.App.Services.GetRequiredService<Database>().Use(c => Sql.Texts(c, "SELECT name FROM pragma_table_info('user_settings')"));
        Assert.AreSequenceEqual(new[] { "subject", "prefs", "list_only", "home_at", "scopes_at", "only_at", "rev", "used_at", "places_at" }, columns.ToArray());

        Assert.AreEqual($$$"""{"who":"{{{who}}}","settings":null}""", (await Send(s, Req("DELETE", "/api/settings", me, $$$"""{"who":"{{{who}}}"}"""))).Body);
        // 消した後に、そろえているつもりの端末が送っても作り直さない
        Assert.Contains("\"settings\":null", (await Send(s, Req("PUT", "/api/settings", me, $$$"""{"who":"{{{who}}}","changes":{"only":"quake"},"age":{"only":0}}"""))).Body);
    }
}
