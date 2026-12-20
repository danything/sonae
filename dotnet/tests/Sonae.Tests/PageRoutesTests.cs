using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Sonae.Model;

namespace Sonae.Tests;

/// <summary>画面 (`/`)・そのデータ (`/api/page`)・静的なファイル・404 の画面 (4 本目の土台)</summary>
[TestClass]
public sealed class PageRoutesTests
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
            Directory.Delete(Dir, recursive: true);
        }
    }

    const string BuiltAt = "Sun, 20 Dec 2026 04:58:58 GMT";

    /// <summary>組んだ画面のまね (assets.json と wwwroot) を置き、手元の開発のログイン無しで立てる</summary>
    async Task<Server> Start(bool assets = true, Func<string, string?>? env = null)
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        var web = Path.Combine(dir, "web");
        if (assets)
        {
            Directory.CreateDirectory(Path.Combine(web, "wwwroot/_app/immutable"));
            Directory.CreateDirectory(Path.Combine(web, "wwwroot/areas"));
            await File.WriteAllTextAsync(Path.Combine(web, "wwwroot/areas/offices.json"), "{\"a\":1}", TestContext.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(web, "wwwroot/_app/immutable/main-abc.js"), "x", TestContext.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(web, "assets.json"), $$"""
                {
                  "builtAt": "{{BuiltAt}}",
                  "entry": "/_app/immutable/main-abc.js",
                  "styles": ["/_app/immutable/app-def.css"],
                  "preload": ["/_app/immutable/chunk-1.js"],
                  "files": {
                    "/areas/offices.json": { "type": "application/json;charset=utf-8", "etag": "\"1f6a63b4b8671f6a\"" },
                    "/_app/immutable/main-abc.js": { "type": "text/javascript;charset=utf-8", "etag": "\"aa\"" },
                    "/_app/immutable/gone-1.js": { "type": "text/javascript;charset=utf-8", "etag": "\"bb\"" }
                  }
                }
                """, TestContext.CancellationToken);
        }
        var settings = new Settings
        {
            DataDir = dir,
            WebDir = web,
            Urls = "http://127.0.0.1:0",
            AuthDisabledRequested = true,
            ReceiveOff = true,
            Env = env ?? (_ => null),
        };
        var app = App.Build(settings);
        await app.StartAsync(TestContext.CancellationToken);
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None }) { BaseAddress = new Uri(app.Urls.First()) };
        return new Server { App = app, Http = http, Dir = dir };
    }

    static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.NonValidated.TryGetValues(name, out var v) || res.Content.Headers.NonValidated.TryGetValues(name, out v) ? string.Join(", ", v) : null;

    async Task<HttpResponseMessage> Get(Server s, string path, params (string, string)[] headers)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, path);
        foreach (var (k, v) in headers) r.Headers.TryAddWithoutValidation(k, v);
        return await s.Http.SendAsync(r, TestContext.CancellationToken);
    }

    [TestMethod]
    public async Task 組んだものに載っていても無いファイルは知らない道と同じ404で頭を付けない()
    {
        await using var s = await Start();
        using var res = await Get(s, "/_app/immutable/gone-1.js");
        Assert.AreEqual(HttpStatusCode.NotFound, res.StatusCode);
        Assert.IsNull(Header(res, "etag"));
    }

    [TestMethod]
    public void 埋め込むJSONはscriptを閉じる字と改行の字を逃がす()
    {
        Assert.AreEqual("{\"a\":\"\\u003c/script\\u003e\\u0026\\u2028\\u2029\"}", PageRoutes.Embed("{\"a\":\"</script>&\u2028\u2029\"}"));
    }

    [TestMethod]
    public void 選んだものはqueryで最初に値のある種類()
    {
        Assert.AreEqual(("tsunami", "t1"), PageRoutes.Selected(WebUrl.ParseQuery("?q=&e=e1&t=t1")));
        Assert.AreEqual(("quake", "a"), PageRoutes.Selected(WebUrl.ParseQuery("?q=a&q=b")));
        Assert.IsNull(PageRoutes.Selected(WebUrl.ParseQuery("?about=1&k=quake")));
    }

    static WeatherWarning Warning(string at, int areas, string status = "normal") => new()
    {
        Id = $"130000-{at}",
        Code = "VPWW55",
        Office = new CodeName { Code = "130000", Name = "東京都" },
        Status = status,
        InfoType = "発表",
        ReportedAt = at,
        Title = "",
        Headline = "",
        Areas = [.. Enumerable.Range(0, areas).Select(_ => new WarningArea { Code = "1310100", Name = "千代田区", Kinds = [] })],
        Released = [],
        UpdatedAt = "",
    };

    [TestMethod]
    public void 府県予報区の解除は全部の種別に出ていない時だけいちばん新しい時刻で()
    {
        Assert.IsNull(PageRoutes.LiftedOffice([]));
        Assert.IsNull(PageRoutes.LiftedOffice([Warning("2026-11-14T09:00:00+09:00", 0), Warning("2026-11-14T10:00:00+09:00", 1)]));
        Assert.IsNull(PageRoutes.LiftedOffice([Warning("2026-11-14T09:00:00+09:00", 0, "training")]));
        Assert.AreEqual(
            "{\"office\":{\"code\":\"130000\",\"name\":\"東京都\"},\"reportedAt\":\"2026-11-14T10:00:00+09:00\"}",
            PageRoutes.LiftedOffice([Warning("2026-11-14T09:00:00+09:00", 0), Warning("2026-11-14T10:00:00+09:00", 0)]));
    }

    [TestMethod]
    public async Task 画面は外枠とデータを埋め込み入口のJSを読む()
    {
        await using var s = await Start();
        var res = await Get(s, "/", ("accept", "text/html"));
        Assert.AreEqual(HttpStatusCode.OK, res.StatusCode);
        Assert.AreEqual("DENY", Header(res, "x-frame-options"));
        var html = await res.Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.StartsWith("<!doctype html>", html);
        Assert.Contains("<link href=\"./_app/immutable/main-abc.js\" rel=\"modulepreload\">", html);
        Assert.Contains("<link href=\"./_app/immutable/chunk-1.js\" rel=\"modulepreload\">", html);
        Assert.Contains("<link href=\"./_app/immutable/app-def.css\" rel=\"stylesheet\">", html);
        Assert.Contains("<script type=\"module\" src=\"./_app/immutable/main-abc.js\"></script>", html);
        Assert.Contains("<title>sonae</title>", html);
        // 名前は逃がさずに書く (Razor の既定は日本語を &#x… にする)
        Assert.Contains("data-testid=\"user-menu\">開発</button>", html);
        // テーマとスマホの形の inline script は app.html と一字も違わない
        var app = await File.ReadAllTextAsync(Path.Combine(FindRepo(), "src/app.html"), TestContext.CancellationToken);
        var script = app[app.IndexOf("    <script>", StringComparison.Ordinal)..(app.IndexOf("    </script>", StringComparison.Ordinal) + 13)];
        Assert.Contains(script, html);
        var start = html.IndexOf("<script type=\"application/json\" id=\"boot\">", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start);
        var boot = html[(start + 42)..html.IndexOf("</script>", start, StringComparison.Ordinal)];
        var api = await Get(s, "/api/page");
        Assert.AreEqual("application/json", Header(api, "content-type"));
        Assert.AreEqual(await api.Content.ReadAsStringAsync(TestContext.CancellationToken), boot);
        using var doc = JsonDocument.Parse(boot);
        Assert.AreEqual("dev", doc.RootElement.GetProperty("user").GetProperty("subject").GetString());
        Assert.AreEqual(0, doc.RootElement.GetProperty("snapshot").GetProperty("lastSeq").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("quake").ValueKind);
        Assert.IsFalse(doc.RootElement.GetProperty("training").GetBoolean());
        string[] keys = ["user", "snapshot", "training", "eewHistory", "quake", "longPeriod", "tsunami", "volcano", "advisory", "liftedOffice", "weatherInfo", "foreign", "eew"];
        Assert.AreSequenceEqual(keys, doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
    }

    [TestMethod]
    public async Task view1なら画面の値と詳しい内容を足しまだ描かない枠は空のまま()
    {
        await using var s = await Start();
        var html = await (await Get(s, "/", ("accept", "text/html"))).Content.ReadAsStringAsync(TestContext.CancellationToken);
        // 中身をまだ TS が描く枠 (詳しい内容) を除き、Razor が描く
        // 一覧の列は Razor が描く (空の DB なので、チップと空のときの文)
        Assert.Contains("<span data-text=\"label\">すべて</span> <span class=\"num\" data-text=\"count\">0</span>", html);
        Assert.Contains("まだ情報を受けていません", html);
        using var plain = JsonDocument.Parse(await (await Get(s, "/api/page?view=2")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.IsFalse(plain.RootElement.TryGetProperty("view", out _));
        using var doc = JsonDocument.Parse(await (await Get(s, "/api/page?q=x&view=1")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        var view = doc.RootElement.GetProperty("view");
        Assert.AreEqual(0, view.GetProperty("timeline").GetArrayLength());
        Assert.AreEqual(0, view.GetProperty("counts").GetProperty("all").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, doc.RootElement.GetProperty("quake").ValueKind);
        using var none = JsonDocument.Parse(await (await Get(s, "/api/page?view=1")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual("", none.RootElement.GetProperty("detail").GetString());
    }

    [TestMethod]
    public async Task 選んだものの詳しい内容は画面にもview1にも同じHTMLで描く()
    {
        await using var s = await Start();
        // 無いものを選んだ: 帯と「この情報はありません」。戻る先は選んだものを外したリンク
        using var doc = JsonDocument.Parse(await (await Get(s, "/api/page?q=x&about=1&view=1")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        var detail = doc.RootElement.GetProperty("detail").GetString()!;
        Assert.StartsWith("<div class=\"detail-bar c-detail-bar\"><a class=\"button ghost small\" href=\"/?about=1\" data-testid=\"back\">", detail);
        Assert.Contains("<p class=\"bold\">この情報はありません</p>", detail);
        var html = await (await Get(s, "/?q=x&about=1", ("accept", "text/html"))).Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains(detail, html);
        // 選んでいればスマホの形は一覧のタブで開く (Bun 版の tab の初めの値)
        Assert.Contains("data-view=\"list\"", html);
        var top = await (await Get(s, "/", ("accept", "text/html"))).Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains("data-view=\"map\"", top);
    }

    [TestMethod]
    public async Task ヘッダーとdockと下のタブと出典と注意はサーバーが描く()
    {
        await using var s = await Start();
        var top = await (await Get(s, "/", ("accept", "text/html"))).Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains("data-view=\"map\"", top);
        Assert.Contains("data-testid=\"dock-hint\"", top);
        Assert.Contains("aria-current=\"page\" data-testid=\"tab-map\"", top);
        Assert.Contains("aria-labelledby=\"about-title\"", top);
        Assert.Contains("受信を開始していません", top);
        // 選んだもので開いたら一覧のタブ。dock は種類のチップ。「出典と注意」は今の query に about=1
        var sel = await (await Get(s, "/?q=x", ("accept", "text/html"))).Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains("data-view=\"list\"", sel);
        Assert.Contains("class=\"chips scroll\"", sel);
        Assert.Contains("href=\"/?q=x&amp;about=1\"", sel);
        Assert.Contains("aria-current=\"page\" data-testid=\"tab-list\"", sel);
        using var doc = JsonDocument.Parse(await (await Get(s, "/api/page?q=x&view=1")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        var view = doc.RootElement.GetProperty("view");
        Assert.AreEqual("list", view.GetProperty("tab").GetString());
        Assert.AreEqual("/?q=x&about=1", view.GetProperty("aboutHref").GetString());
    }

    [TestMethod]
    public async Task 訓練はSONAE_TRAININGがonのときだけ()
    {
        await using var s = await Start(env: n => n == "SONAE_TRAINING" ? " on " : null);
        using var doc = JsonDocument.Parse(await (await Get(s, "/api/page")).Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.IsTrue(doc.RootElement.GetProperty("training").GetBoolean());
    }

    [TestMethod]
    public async Task 静的なファイルはログインより前に型とETagを付けて配り合えば304()
    {
        await using var s = await Start();
        var res = await Get(s, "/areas/offices.json");
        Assert.AreEqual(HttpStatusCode.OK, res.StatusCode);
        // 型は本文を読む前に見る (HttpClient は本文を読むと型を読み直して書き換える)
        Assert.AreEqual("application/json;charset=utf-8", Header(res, "content-type"));
        Assert.AreEqual("{\"a\":1}", await res.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.AreEqual("\"1f6a63b4b8671f6a\"", Header(res, "etag"));
        Assert.AreEqual(BuiltAt, Header(res, "last-modified"));
        Assert.IsNull(Header(res, "x-frame-options"));
        Assert.IsNull(Header(res, "cache-control"));
        var hit = await Get(s, "/areas/offices.json", ("if-none-match", "W/\"1f6a63b4b8671f6a\""));
        Assert.AreEqual(HttpStatusCode.NotModified, hit.StatusCode);
        var miss = await Get(s, "/areas/offices.json", ("if-none-match", "\"x\""), ("if-modified-since", BuiltAt));
        Assert.AreEqual(HttpStatusCode.OK, miss.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotModified, (await Get(s, "/areas/offices.json", ("if-modified-since", BuiltAt))).StatusCode);
        var js = await Get(s, "/_app/immutable/main-abc.js");
        Assert.AreEqual("public,max-age=31536000,immutable", Header(js, "cache-control"));
        var head = await s.Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/areas/offices.json"), TestContext.CancellationToken);
        Assert.AreEqual("7", Header(head, "content-length"));
    }

    [TestMethod]
    public async Task 知らない道は404の画面で画像の読み込みには字だけ()
    {
        await using var s = await Start(assets: false);
        var page = await Get(s, "/nope", ("accept", "text/html"));
        Assert.AreEqual(HttpStatusCode.NotFound, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.Contains("<h1>404</h1> <p>Not Found</p>", html);
        Assert.DoesNotContain("id=\"boot\"", html);
        var image = await Get(s, "/nope.png", ("sec-fetch-dest", "image"));
        Assert.AreEqual(HttpStatusCode.NotFound, image.StatusCode);
        Assert.AreEqual("Not Found", await image.Content.ReadAsStringAsync(TestContext.CancellationToken));
        // 組んだものが無くても画面は描く (入口の JS は無い)
        var root = await (await Get(s, "/")).Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.DoesNotContain("type=\"module\"", root);
        Assert.Contains("id=\"boot\"", root);
    }

    static string FindRepo()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "src/app.html"))) dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("src/app.html が見つかりません");
        return dir;
    }
}
