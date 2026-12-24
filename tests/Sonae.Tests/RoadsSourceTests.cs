using System.Text;
using Sonae.Model;
using Sonae.Sources;
using static Sonae.Tests.ForeignKit;
using static Sonae.Tests.RoadsKit;

namespace Sonae.Tests;

/// <summary>通行止めの取得のループと自動の発見</summary>
[TestClass]
public sealed class RoadsSourceTests
{
    public TestContext TestContext { get; set; } = null!;

    const string Updated = "2026-07-31T07:00:00.000Z";
    const string Kumamoto = "https://www.mlit.go.jp/road/saigai/r8kumamoto/map/json/dourokisei.geojson";
    const string Etc = "https://www.mlit.go.jp/road/saigai/r8kumamoto/map/json/ETC2.0_speed_data.geojson";
    static readonly string Map = RoadDiscover.DisasterMapUrl("r8kumamoto");
    static readonly string Douro = Golden.Fixture("roads/dourokisei.geojson");
    static readonly string Speed = Golden.Fixture("roads/ETC2.0_speed_data.geojson");

    /// <summary>決まったページを返す偽の HTTP (無いものは 404)</summary>
    static Handler Site(Dictionary<string, Func<HttpResponseMessage>> pages) =>
        new((url, _) => pages.TryGetValue(url, out var f) ? f() : Status(404));

    static Func<HttpResponseMessage> Ok(string body, string etag) => () => ForeignKit.Ok(body, ("etag", etag));

    static Handler KumamotoSite() => Site(new()
    {
        [RoadDiscover.ListUrl] = Ok(Golden.Fixture("roads/road-index.html"), "\"l1\""),
        [Map] = Ok(Golden.Fixture("roads/kumamoto-map.html"), "\"m1\""),
        [Kumamoto] = Ok(Douro, "\"g1\""),
        [Etc] = Ok(Speed, "\"g2\""),
    });

    [TestMethod]
    public void 全面通行止めで解除されていないものだけを採る()
    {
        var lines = Roads.Parse(Douro, Updated);
        Assert.AreSequenceEqual(["南九州自動車道", "県道205号向山日之影線"], lines.Select(l => l.Properties.Route ?? "").ToList());
        Assert.AreEqual("全面通行止め", lines[1].Properties.Rule);
        Assert.AreEqual(2.8, lines[1].Properties.LengthKm);
        Assert.AreEqual("LineString", lines[0].Geometry.Type);
        Assert.AreSequenceEqual([false, false, false, true, true], Roads.Parse(Speed, Updated).Select(l => l.Properties.Slow ?? false).ToList());
    }

    [TestMethod]
    public void ETC2の速度の線は点を間引かず元の順のまま描く()
    {
        double[][] coords = [[130.69752, 32.70332], [130.69724, 32.70329], [130.69711, 32.70326], [130.6973, 32.70328], [130.69705, 32.7032], [130.69687, 32.70314], [130.69697, 32.70315]];
        var points = string.Join(",", coords.Select(c => FormattableString.Invariant($"[{c[0]},{c[1]}]")));
        var text = """{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"LineString","coordinates":[""" + points
            + """]},"properties":{"_color":"#0000ff","_weight":1}}]}""";
        var line = Roads.Parse(text, Updated)[0].Geometry.Line!;
        Assert.HasCount(coords.Length, line);
        for (var i = 0; i < coords.Length; i++) Assert.AreSequenceEqual(coords[i], line[i]);
    }

    [TestMethod]
    public void 登録が無ければ作らない()
    {
        using var t = new TempDb();
        using var http = new HttpClient(Site([]));
        Assert.IsNull(RoadSource.Create(t.Db, [], new RoadOptions { Http = http }));
    }

    [TestMethod]
    public async Task 三十分ごとに条件付きで取り304なら前のものを出し続ける()
    {
        using var t = new TempDb();
        var handler = new Handler((url, n) =>
        {
            if (n > 2) return Status(304);
            return ForeignKit.Ok(url == Kumamoto ? Douro : Speed, ("etag", $"\"e{n}\""), ("last-modified", "Fri, 31 Jul 2026 07:00:00 GMT"));
        });
        using var http = new HttpClient(handler);
        var waits = new List<double>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var source = RoadSource.Create(t.Db, [Kumamoto, Etc], new RoadOptions { Http = http, Log = _ => { }, Sleep = SleepThenStop(waits, stop, 2) });
        Assert.IsNotNull(source);
        await source.RunAsync(stop.Token);
        Assert.AreSequenceEqual([Roads.IntervalMs, Roads.IntervalMs], waits);
        // 2 回目は前の ETag と Last-Modified を付ける
        Assert.AreEqual("\"e1\"", handler.Calls[2].Headers["if-none-match"]);
        Assert.AreEqual("Fri, 31 Jul 2026 07:00:00 GMT", handler.Calls[2].Headers["if-modified-since"]);
        var r = Roads.Response(t.Db, [Kumamoto, Etc]);
        Assert.IsTrue(r.Enabled);
        // 速度の細い線を先に、通行止めを後に (通行止めを上に描く)
        Assert.AreSequenceEqual(["speed", "speed", "speed", "speed", "speed", "closed", "closed"], r.Data.Features.Select(f => f.Properties.Kind).ToList());
        Assert.AreEqual(Updated, r.Data.Features[6].Properties.Updated);
        // 登録から外した URL のものは出さない
        Assert.HasCount(5, Roads.Response(t.Db, [Etc]).Data.Features);
        var empty = Roads.Response(t.Db, []);
        Assert.IsFalse(empty.Enabled);
        Assert.AreEqual("""{"enabled":false,"data":{"type":"FeatureCollection","features":[]}}""", System.Text.Json.JsonSerializer.Serialize(empty, RoadsJson.Relaxed.RoadResponse));
    }

    [TestMethod]
    public async Task 失敗したら五分から倍々に空ける()
    {
        using var t = new TempDb();
        using var http = new HttpClient(new Handler((_, _) => Status(503)));
        var waits = new List<double>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var source = RoadSource.Create(t.Db, [Kumamoto], new RoadOptions { Http = http, Log = _ => { }, Sleep = SleepThenStop(waits, stop, 4) });
        Assert.IsNotNull(source);
        await source.RunAsync(stop.Token);
        Assert.AreSequenceEqual([5 * 60_000.0, 10 * 60_000, 20 * 60_000, 30 * 60_000], waits);
        Assert.Contains("503", source.Status().LastError ?? "");
    }

    async Task<(List<string> Urls, string? Error, TempDb Db)> RunOnce(Dictionary<string, Func<HttpResponseMessage>> pages)
    {
        var t = new TempDb();
        var handler = Site(pages);
        using var http = new HttpClient(handler);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var source = RoadSource.Create(t.Db, [Kumamoto], new RoadOptions { Http = http, Log = _ => { }, Sleep = SleepThenStop([], stop, 1) })!;
        await source.RunAsync(stop.Token);
        return ([.. handler.Calls.Select(c => c.Url)], source.Status().LastError, t);
    }

    [TestMethod]
    public async Task GoJpの外へのリダイレクトは辿らない()
    {
        var (urls, error, db) = await RunOnce(new() { [Kumamoto] = () => Redirect(302, "http://169.254.169.254/latest") });
        using var _ = db;
        Assert.AreSequenceEqual([Kumamoto], urls);
        Assert.Contains("リダイレクト先", error ?? "");
    }

    [TestMethod]
    public async Task GoJpの中のリダイレクトは辿る()
    {
        const string moved = "https://www.qsr.mlit.go.jp/x/dourokisei.geojson";
        var (urls, _, db) = await RunOnce(new()
        {
            [Kumamoto] = () => Redirect(301, moved),
            [moved] = () => ForeignKit.Ok(Douro),
        });
        using var __ = db;
        Assert.AreSequenceEqual([Kumamoto, moved], urls);
        Assert.HasCount(2, Roads.Response(db.Db, [Kumamoto]).Data.Features);
    }

    [TestMethod]
    public async Task リダイレクトは三回まで()
    {
        var (urls, error, db) = await RunOnce(new()
        {
            [Kumamoto] = () => Redirect(302, "/a"),
            ["https://www.mlit.go.jp/a"] = () => Redirect(302, "/b"),
            ["https://www.mlit.go.jp/b"] = () => Redirect(302, "/c"),
            ["https://www.mlit.go.jp/c"] = () => Redirect(302, "/d"),
        });
        using var _ = db;
        Assert.HasCount(4, urls);
        Assert.Contains("リダイレクトを辿れません (302)", error ?? "");
    }

    [TestMethod]
    public async Task 上限を超える本文は読まずに打ち切る()
    {
        var (_, error, db) = await RunOnce(new()
        {
            [Kumamoto] = () =>
            {
                var res = ForeignKit.Ok("{}");
                res.Content.Headers.ContentLength = Roads.MaxBytes + 1L;
                return res;
            },
        });
        using var _ = db;
        Assert.Contains("大きすぎます", error ?? "");
        using var big = ForeignKit.Ok(new string('x', 100));
        await Assert.ThrowsExactlyAsync<BodyTooLargeException>(() => Fetching.ReadTextCapped(big, "u", TestContext.CancellationToken, 10));
        using var small = new HttpResponseMessage { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("あい")) };
        Assert.AreEqual("あい", await Fetching.ReadTextCapped(small, "u", TestContext.CancellationToken, 10));
    }

    [TestMethod]
    public async Task 一覧から見つけたURLを取り三時間たつまで一覧を読み直さない()
    {
        using var t = new TempDb();
        var site = KumamotoSite();
        using var http = new HttpClient(site);
        var time = new FakeTime(Time.Parse("2026-11-21T01:00:00Z"));
        var end = time.Ms + RoadDiscover.IntervalMs;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var statuses = new List<SourceStatus>();
        var source = RoadSource.Create(t.Db, [], new RoadOptions
        {
            Http = http,
            Discover = true,
            Log = _ => { },
            Time = time,
            OnStatus = statuses.Add,
            Sleep = (ms, _) =>
            {
                time.Ms += ms;
                if (time.Ms > end) stop.Cancel();
                return Task.CompletedTask;
            },
        });
        Assert.IsNotNull(source);
        await source.RunAsync(stop.Token);
        var lists = site.Calls.Where(c => c.Url == RoadDiscover.ListUrl).ToList();
        // 起動したときと、3 時間たったとき
        Assert.HasCount(2, lists);
        Assert.Contains("sonae", lists[0].Headers["user-agent"]);
        Assert.AreEqual("\"l1\"", lists[1].Headers["if-none-match"]);
        Assert.HasCount(2, site.Calls.Where(c => c.Url == Map).ToList());
        // GeoJSON は 30 分ごと
        Assert.HasCount(7, site.Calls.Where(c => c.Url == Kumamoto).ToList());
        Assert.AreSequenceEqual([Kumamoto, Etc], Roads.ActiveUrls(t.Db, [], true));
        Assert.IsEmpty(Roads.ActiveUrls(t.Db, [], false));
        Assert.HasCount(7, Roads.Response(t.Db, Roads.ActiveUrls(t.Db, [], true)).Data.Features);
        Assert.AreSequenceEqual(["令和8年熊本地震"], RoadDiscover.Discovered(t.Db)!.Disasters.Select(d => d.Name).ToList());
        var last = statuses.Last(s => s.Roads is not null).Roads!;
        Assert.IsTrue(last.Discover);
        Assert.AreSequenceEqual(["令和8年熊本地震"], last.Disasters);
        Assert.AreEqual(0, last.Manual);
        Assert.IsNull(last.Problem);
    }

    [TestMethod]
    public async Task 起動し直しても前に一覧を読んでから三時間たつまで読まない()
    {
        using var t = new TempDb();
        using (var first = new HttpClient(KumamotoSite()))
            await RoadDiscover.DiscoverOnce(t.Db, first, TestContext.CancellationToken, () => 0);
        var site = KumamotoSite();
        using var http = new HttpClient(site);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var source = RoadSource.Create(t.Db, [], new RoadOptions
        {
            Http = http,
            Discover = true,
            Log = _ => { },
            Time = new FakeTime(60_000),
            Sleep = SleepThenStop([], stop, 1),
        })!;
        await source.RunAsync(stop.Token);
        Assert.AreSequenceEqual([Kumamoto, Etc], site.Calls.Select(c => c.Url).ToList());
    }

    [TestMethod]
    public async Task トップページが304なら地図のページは読まない()
    {
        using var t = new TempDb();
        const string extra = "https://www.qsr.mlit.go.jp/x/dourokisei.geojson";
        using (var first = new HttpClient(KumamotoSite()))
            await RoadDiscover.DiscoverOnce(t.Db, first, TestContext.CancellationToken, () => 0);
        var second = Site(new() { [RoadDiscover.ListUrl] = () => Status(304) });
        using var http = new HttpClient(second);
        var (data, _) = await RoadDiscover.DiscoverOnce(t.Db, http, TestContext.CancellationToken, () => 1000);
        Assert.AreSequenceEqual([RoadDiscover.ListUrl], second.Calls.Select(c => c.Url).ToList());
        Assert.AreEqual("\"l1\"", second.Calls[0].Headers["if-none-match"]);
        Assert.AreEqual("1970-01-01T00:00:01.000Z", data.CheckedAt);
        Assert.HasCount(1, data.Disasters);
        // 手で入れた URL と合わせる
        Assert.AreSequenceEqual([extra, Kumamoto, Etc], Roads.ActiveUrls(t.Db, [extra, Kumamoto], true));
    }

    [TestMethod]
    public async Task 一覧が読めないときは前に見つけたものを使い続ける()
    {
        using var t = new TempDb();
        using (var first = new HttpClient(KumamotoSite()))
            await RoadDiscover.DiscoverOnce(t.Db, first, TestContext.CancellationToken, () => 0);
        // 作りが変わったページ (タイトルが無い) が返る
        using var http = new HttpClient(Site(new()
        {
            [RoadDiscover.ListUrl] = () => ForeignKit.Ok("<html></html>"),
            [Kumamoto] = Ok(Douro, "\"g1\""),
            [Etc] = Ok(Speed, "\"g2\""),
        }));
        var waits = new List<double>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var source = RoadSource.Create(t.Db, [], new RoadOptions
        {
            Http = http,
            Discover = true,
            Log = _ => { },
            Time = new FakeTime(RoadDiscover.IntervalMs + 1),
            Sleep = SleepThenStop(waits, stop, 1),
        })!;
        await source.RunAsync(stop.Token);
        var s = source.Status();
        // 止めた後は stopped になるので、状態の中身だけを見る
        Assert.IsNotNull(s.Roads);
        Assert.AreEqual("一覧が読めません", s.Roads.Problem);
        Assert.AreSequenceEqual(["令和8年熊本地震"], s.Roads.Disasters);
        Assert.Contains("タイトル", s.LastError ?? "");
        // 前に見つけた GeoJSON は取り続ける
        Assert.HasCount(7, Roads.Response(t.Db, Roads.ActiveUrls(t.Db, [], true)).Data.Features);
        Assert.AreSequenceEqual([5 * 60_000.0], waits);
    }

    [TestMethod]
    public async Task 一覧が読めなくても前に取ったものがあれば受信中のまま()
    {
        using var t = new TempDb();
        using (var first = new HttpClient(KumamotoSite()))
            await RoadDiscover.DiscoverOnce(t.Db, first, TestContext.CancellationToken, () => 0);
        using var http = new HttpClient(Site(new()
        {
            [RoadDiscover.ListUrl] = () => ForeignKit.Ok("<html></html>"),
            [Kumamoto] = Ok(Douro, "\"g1\""),
            [Etc] = Ok(Speed, "\"g2\""),
        }));
        string? state = null;
        RoadSource? source = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        source = RoadSource.Create(t.Db, [], new RoadOptions
        {
            Http = http,
            Discover = true,
            Log = _ => { },
            Time = new FakeTime(RoadDiscover.IntervalMs + 1),
            Sleep = (_, _) =>
            {
                state = source!.Status().State;
                stop.Cancel();
                return Task.CompletedTask;
            },
        });
        await source!.RunAsync(stop.Token);
        Assert.AreEqual("connected", state);
    }

    [TestMethod]
    public async Task 地図のページに使えるGeoJSONが無ければその災害を添えて出す()
    {
        using var t = new TempDb();
        using var http = new HttpClient(Site(new()
        {
            [RoadDiscover.ListUrl] = Ok(Golden.Fixture("roads/road-index.html"), "\"l1\""),
            [Map] = Ok("<title>道路：令和８年熊本地震　通れるマップ - 国土交通省</title>", "\"m1\""),
        }));
        var (data, problems) = await RoadDiscover.DiscoverOnce(t.Db, http, TestContext.CancellationToken, () => 0);
        Assert.AreSequenceEqual(["r8kumamoto"], problems.Select(p => p.Name).ToList());
        Assert.Contains("GeoJSON が見当たりません", problems[0].Error);
        Assert.IsEmpty(data.Disasters);
        // 次も地図のページを読み直すよう、トップページの ETag を残さない
        Assert.IsNull(data.Etag);
    }

    [TestMethod]
    public async Task 地図のページが読めなかったら三十分後に一覧を読み直す()
    {
        using var t = new TempDb();
        var site = Site(new() { [RoadDiscover.ListUrl] = Ok(Golden.Fixture("roads/road-index.html"), "\"l1\"") });
        using var http = new HttpClient(site);
        var time = new FakeTime(0);
        SourceStatus? s = null;
        RoadSource? source = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        source = RoadSource.Create(t.Db, [], new RoadOptions
        {
            Http = http,
            Discover = true,
            Log = _ => { },
            Time = time,
            Sleep = (ms, _) =>
            {
                s = source!.Status();
                time.Ms += ms;
                if (time.Ms > 60 * 60_000) stop.Cancel();
                return Task.CompletedTask;
            },
        });
        await source!.RunAsync(stop.Token);
        Assert.HasCount(2, site.Calls.Where(c => c.Url == RoadDiscover.ListUrl).ToList());
        Assert.IsNotNull(s?.Roads);
        Assert.AreEqual("r8kumamotoの地図のページが読めません", s.Roads.Problem);
    }

    [TestMethod]
    public async Task 災害が無ければ何も取らず受信中のまま()
    {
        using var t = new TempDb();
        var site = Site(new() { [RoadDiscover.ListUrl] = Ok("<title>道路 - 国土交通省</title><a href=\"/road/index.html\">x</a>", "\"l2\"") });
        using var http = new HttpClient(site);
        SourceStatus? s = null;
        RoadSource? source = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        source = RoadSource.Create(t.Db, [], new RoadOptions
        {
            Http = http,
            Discover = true,
            Log = _ => { },
            Sleep = (_, _) =>
            {
                s = source!.Status();
                stop.Cancel();
                return Task.CompletedTask;
            },
        });
        await source!.RunAsync(stop.Token);
        Assert.AreSequenceEqual([RoadDiscover.ListUrl], site.Calls.Select(c => c.Url).ToList());
        Assert.IsNotNull(s?.Roads);
        Assert.AreEqual("connected", s.State);
        Assert.IsEmpty(s.Roads.Disasters);
        Assert.IsFalse(Roads.Response(t.Db, Roads.ActiveUrls(t.Db, [], true)).Enabled);
    }

    [TestMethod]
    public async Task 一覧の行き先がGoJpの外へリダイレクトしたら辿らない()
    {
        using var t = new TempDb();
        var site = Site(new() { [RoadDiscover.ListUrl] = () => Redirect(302, "https://example.com/road/index.html") });
        using var http = new HttpClient(site);
        var e = await Assert.ThrowsExactlyAsync<GoJpException>(() => RoadDiscover.DiscoverOnce(t.Db, http, TestContext.CancellationToken, () => 0));
        Assert.Contains("リダイレクト先", e.Message);
        Assert.HasCount(1, site.Calls);
    }

    [TestMethod]
    public void 出さなくなったURLの線だけを捨てる()
    {
        using var t = new TempDb();
        foreach (var id in new[] { $"road:{Kumamoto}", $"road:{Etc}", "road:discover", "msil:x" })
            t.Db.Use(c => Sql.Run(c, "INSERT INTO layer_cache (id, fetched_at, data) VALUES (?, ?, '{}')", id, Updated));
        Roads.Forget(t.Db, [Etc]);
        Assert.AreSequenceEqual(["msil:x", "road:discover", $"road:{Etc}"], t.Db.Use(c => Sql.Texts(c, "SELECT id FROM layer_cache ORDER BY id")));
    }

    [TestMethod]
    public void 前の版が書いたJSONを読める()
    {
        // 前の版 (Bun 版) が layer_cache に書いた形 (JSON.stringify) をそのまま読む (前の DB を使い続ける)
        using var t = new TempDb();
        const string bun = """{"etag":"\"e\"","data":{"type":"FeatureCollection","features":[{"type":"Feature","properties":{"kind":"closed","route":"国道1号","rule":"全面通行止め","lengthKm":2.8,"updated":"2026-07-31T07:00:00.000Z"},"geometry":{"type":"MultiLineString","coordinates":[[[139.1,35.1],[139.2,35.2]]]}},{"type":"Feature","properties":{"kind":"speed","slow":true,"updated":"2026-07-31T07:00:00.000Z"},"geometry":{"type":"LineString","coordinates":[[139.1,35.1],[139.2,35.2]]}}]}}""";
        t.Db.Use(c => Sql.Run(c, "INSERT INTO layer_cache (id, fetched_at, data) VALUES (?, ?, ?)", $"road:{Kumamoto}", Updated, bun));
        var r = Roads.Response(t.Db, [Kumamoto]);
        Assert.AreSequenceEqual(["speed", "closed"], r.Data.Features.Select(f => f.Properties.Kind).ToList());
        var json = System.Text.Json.JsonSerializer.Serialize(r, RoadsJson.Relaxed.RoadResponse);
        Assert.Contains("\"coordinates\":[[[139.1,35.1],[139.2,35.2]]]", json);
        Assert.Contains("\"route\":\"国道1号\"", json);
    }
}
