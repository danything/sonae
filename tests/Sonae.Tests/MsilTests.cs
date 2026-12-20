using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>試験ごとの DB (一時のフォルダー。終わったら消す)</summary>
sealed class TempDb : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"sonae-test-{Guid.NewGuid():N}");
    public readonly Database Db;

    public TempDb() => Db = new Database(new Settings { DataDir = dir });

    public void Dispose()
    {
        Db.Dispose();
        try
        {
            Directory.Delete(dir, true);
        }
        catch (IOException)
        {
            // 消せなくても試験は続ける
        }
    }
}

/// <summary>海しるの層と潮汐推算 (tests/msil.test.ts のうちサーバーの所の意図)</summary>
[TestClass]
public sealed class MsilTests
{
    public TestContext TestContext { get; set; } = null!;

    const string Key = "test-key-0123";

    static string Fixture(string path) => Golden.Fixture(path);

    static string Props(IEnumerable<MarineFeature> fs) => JsonSerializer.Serialize(fs.Select(f => f.Properties).ToList(), MsilJson.Plain.ListMarinePoint);

    [TestMethod]
    public void 海底地殻変動観測点は名前と設置水深と設置機関と設置年月とURL()
    {
        var r = Msil.Parse(Msil.Gnssa, Fixture("msil/seabed-crust-deformation-info.json"));
        Assert.IsFalse(r.More);
        Assert.AreEqual(3, r.Count);
        var f = r.Features[0];
        Assert.AreSequenceEqual(new[] { 143.36408, 38.88887 }, f.Geometry.Coordinates);
        Assert.AreEqual(new MarinePoint
        {
            Kind = "gnssa",
            Name = "釜石沖２",
            DepthM = 2300,
            Org = "海上保安庁",
            Since = "2000/07",
            Url = "https://www1.kaiho.mlit.go.jp/chikaku/kaitei/sgs/datalist.html",
        }, f.Properties);
    }

    [TestMethod]
    public void 標高と水深の書き方()
    {
        Assert.AreEqual(732, Msil.HeightOf("732m"));
        Assert.AreEqual(-81, Msil.HeightOf("-81m"));
        Assert.AreEqual(-95, Msil.HeightOf("‐95m"));
        Assert.AreEqual(-14, Msil.HeightOf("−14 m"));
        Assert.IsNull(Msil.HeightOf(" "));
        Assert.IsNull(Msil.HeightOf("不明"));
    }

    [TestMethod]
    public void 海上保安庁のページでないURLと位置の無い点は捨て形が違えば例外()
    {
        const string text = """
            {"type":"FeatureCollection","features":[
              {"type":"Feature","geometry":{"type":"Point","coordinates":[140,35]},"properties":{"観測地点名":"A","URL":"javascript:alert(1)"}},
              {"type":"Feature","geometry":null,"properties":{"観測地点名":"B"}}
            ],"exceededTransferLimit":true}
            """;
        var r = Msil.Parse(Msil.Gnssa, text);
        Assert.HasCount(1, r.Features);
        Assert.IsNull(r.Features[0].Properties.Url);
        Assert.IsTrue(r.More);
        Assert.ThrowsExactly<FormatException>(() => Msil.Parse(Msil.Gnssa, "{}"));
    }

    [TestMethod]
    public void URLにキーを入れない()
    {
        Assert.AreEqual("https://api.msil.go.jp/seabed-crust-deformation-info/v2/MapServer/1/query?f=geojson&where=1%3D1&outFields=*", Msil.Url(Msil.Gnssa));
        Assert.Contains("&resultOffset=1000", Msil.Url(Msil.Gnssa, 1000));
        Assert.AreEqual("https://api.msil.go.jp/tide-prediction/v3/station", Msil.Tide.Url);
        Assert.AreEqual("https://api.msil.go.jp/tide-prediction/v3/data?stationCode=0114&date=20261128", Msil.TideUrl("0114", "2026-11-28"));
    }

    [TestMethod]
    public void 潮汐推算の地点は名前とコードで形の違うコードは捨てる()
    {
        var r = Msil.Parse(Msil.Tide, Fixture("msil/tide-station.json"));
        Assert.AreEqual("""[{"kind":"tide","name":"根室","code":"0114"},{"kind":"tide","name":"作り物港","code":"9901"}]""", Props(r.Features));
    }

    /// <summary>決まった答えを返す HTTP (パスの最初の段と resultOffset で引く)</summary>
    static ForeignKit.Handler Fake(Dictionary<string, object> bodies) => new((url, _) =>
    {
        var u = new Uri(url);
        var path = u.AbsolutePath.Split('/')[1];
        var offset = System.Web.HttpUtility.ParseQueryString(u.Query)["resultOffset"] ?? "0";
        var b = bodies.GetValueOrDefault($"{path}@{offset}") ?? bodies.GetValueOrDefault(path);
        return b switch
        {
            int status => ForeignKit.Status(status),
            string s => ForeignKit.Ok(s),
            _ => ForeignKit.Status(404),
        };
    });

    static Dictionary<string, object> Bodies() => new()
    {
        ["seabed-crust-deformation-info"] = Fixture("msil/seabed-crust-deformation-info.json"),
        ["marine-volcano-DB"] = Fixture("msil/marine-volcano-DB.json"),
        ["coast-guard-office"] = Fixture("msil/coast-guard-office.json"),
        ["tide-prediction"] = Fixture("msil/tide-station.json"),
    };

    static JsonNode Response(Database db, bool enabled) =>
        JsonNode.Parse(JsonSerializer.Serialize(Msil.Response(db, enabled), MsilJson.Plain.MarineResponse))!;

    [TestMethod]
    public void キーが無ければ作らない()
    {
        using var t = new TempDb();
        Assert.IsNull(Msil.Source(t.Db, null));
        Assert.IsNull(Msil.Source(t.Db, "  "));
        Assert.IsNull(Msil.Key(_ => " "));
        Assert.AreEqual("k", Msil.Key(_ => " k "));
    }

    [TestMethod]
    public async Task キーはヘッダーで送り層を1つずつ取得して保存し1日待つ()
    {
        using var t = new TempDb();
        var handler = Fake(Bodies());
        using var http = new HttpClient(handler);
        var waits = new List<double>();
        using var cts = new CancellationTokenSource();
        var now = DateTimeOffset.Parse("2026-11-20T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        var source = Msil.Source(t.Db, Key, new MsilOptions
        {
            Http = http,
            Now = () => now,
            Log = _ => { },
            Sleep = (ms, _) =>
            {
                waits.Add(ms);
                cts.Cancel();
                return Task.CompletedTask;
            },
        });
        Assert.IsNotNull(source);
        await source.RunAsync(cts.Token);
        Assert.AreSequenceEqual(new[]
        {
            "/seabed-crust-deformation-info/v2/MapServer/1/query",
            "/marine-volcano-DB/v2/MapServer/1/query",
            "/coast-guard-office/v2/MapServer/1/query",
            "/tide-prediction/v3/station",
        }, handler.Calls.Select(c => new Uri(c.Url).AbsolutePath).ToArray());
        foreach (var c in handler.Calls)
        {
            Assert.AreEqual(Key, c.Headers["ocp-apim-subscription-key"]);
            Assert.DoesNotContain(Key, c.Url);
        }
        Assert.AreSequenceEqual(new[] { Msil.IntervalMs }, waits.ToArray());
        var r = Response(t.Db, true);
        // 3 + 4 + 2 + 2 (形の違うコードの地点は捨てる)
        Assert.AreEqual(11, r["data"]!["features"]!.AsArray().Count);
        Assert.AreEqual("""{"gnssa":"2026-11-20T00:00:00.000Z","volcano":"2026-11-20T00:00:00.000Z","office":"2026-11-20T00:00:00.000Z","tide":"2026-11-20T00:00:00.000Z"}""",
            r["fetchedAt"]!.ToJsonString());
        Assert.AreEqual("stopped", source.Status().State);
    }

    [TestMethod]
    public async Task 起動し直しても前に取得してから1日たつまでは取得しない()
    {
        using var t = new TempDb();
        var cache = new LayerCache(t.Db);
        const string fc = """{"type":"FeatureCollection","features":[]}""";
        cache.Put(Msil.CacheId("gnssa"), fc, "2026-11-19T12:00:00.000Z");
        cache.Put(Msil.CacheId("volcano"), fc, "2026-11-19T18:00:00.000Z");
        cache.Put(Msil.CacheId("office"), fc, "2026-11-19T18:00:00.000Z");
        cache.Put(Msil.CacheId("tide"), fc, "2026-11-19T18:00:00.000Z");
        var handler = Fake(Bodies());
        using var http = new HttpClient(handler);
        var waits = new List<double>();
        using var cts = new CancellationTokenSource();
        var source = Msil.Source(t.Db, Key, new MsilOptions
        {
            Http = http,
            Now = () => DateTimeOffset.Parse("2026-11-20T06:00:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds(),
            Log = _ => { },
            Sleep = (ms, _) =>
            {
                waits.Add(ms);
                cts.Cancel();
                return Task.CompletedTask;
            },
        });
        await source!.RunAsync(cts.Token);
        Assert.IsEmpty(handler.Calls);
        // 早いほう (海底地殻変動観測点) の 1 日後まで
        Assert.AreSequenceEqual(new double[] { 6 * 60 * 60_000 }, waits.ToArray());
    }

    [TestMethod]
    public async Task exceededTransferLimitならresultOffsetで続きを取る()
    {
        using var t = new TempDb();
        var bodies = Bodies();
        var first = JsonNode.Parse((string)bodies["seabed-crust-deformation-info"])!.AsObject();
        first["exceededTransferLimit"] = true;
        var second = JsonNode.Parse((string)bodies["seabed-crust-deformation-info"])!.AsObject();
        var fs = second["features"]!.AsArray();
        while (fs.Count > 1) fs.RemoveAt(fs.Count - 1);
        bodies.Remove("seabed-crust-deformation-info");
        bodies["seabed-crust-deformation-info@0"] = first.ToJsonString();
        bodies["seabed-crust-deformation-info@3"] = second.ToJsonString();
        var handler = Fake(bodies);
        using var http = new HttpClient(handler);
        using var cts = new CancellationTokenSource();
        await Msil.Source(t.Db, Key, new MsilOptions
        {
            Http = http,
            Log = _ => { },
            Sleep = (_, _) =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            },
        })!.RunAsync(cts.Token);
        Assert.AreSequenceEqual(new string?[] { null, "3", null, null, null },
            handler.Calls.Select(c => System.Web.HttpUtility.ParseQueryString(new Uri(c.Url).Query)["resultOffset"]).ToArray());
        Assert.AreEqual(4, Response(t.Db, true)["data"]!["features"]!.AsArray().Count(f => (string?)f!["properties"]!["kind"] == "gnssa"));
    }

    [TestMethod]
    public async Task 失敗したら15分から倍々に空け前に取ったものは残す()
    {
        using var t = new TempDb();
        new LayerCache(t.Db).Put(Msil.CacheId("gnssa"),
            """{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"Point","coordinates":[140,35]},"properties":{"kind":"gnssa","name":"前の点"}}]}""",
            "2026-11-01T00:00:00.000Z");
        var handler = Fake(new() { ["seabed-crust-deformation-info"] = 500 });
        using var http = new HttpClient(handler);
        var waits = new List<double>();
        var logs = new List<string>();
        using var cts = new CancellationTokenSource();
        var source = Msil.Source(t.Db, Key, new MsilOptions
        {
            Http = http,
            Log = logs.Add,
            Sleep = (ms, _) =>
            {
                waits.Add(ms);
                if (waits.Count == 2) cts.Cancel();
                return Task.CompletedTask;
            },
        })!;
        await source.RunAsync(cts.Token);
        Assert.AreSequenceEqual(new double[] { 15 * 60_000, 30 * 60_000 }, waits.ToArray());
        Assert.DoesNotContain(Key, string.Join("\n", logs));
        Assert.Contains("500", source.Status().LastError ?? "");
        Assert.AreEqual("前の点", (string?)Response(t.Db, true)["data"]!["features"]![0]!["properties"]!["name"]);
    }

    [TestMethod]
    public void キーが無ければ置いてあるものも画面に渡さない()
    {
        using var t = new TempDb();
        new LayerCache(t.Db).Put(Msil.CacheId("gnssa"), """{"type":"FeatureCollection","features":[{"type":"Feature"}]}""");
        Assert.IsNull(Golden.Diff(JsonNode.Parse("""{"enabled":false,"fetchedAt":{},"data":{"type":"FeatureCollection","features":[]}}"""), Response(t.Db, false), "$"));
    }

    /// <summary>1 分ごとの 1 日分 (半日周期の作り物)</summary>
    static double[] SineDay() =>
        [.. Enumerable.Range(0, 1441).Select(i => ForeignJs.Round(100 + 80 * Math.Cos((i - 180) / 745.0 * 2 * Math.PI)))];

    [TestMethod]
    public void 推算潮位の答えを読み値の並びが半日に満たない例は1時間ごとと読む()
    {
        var d = Msil.ParseTide("0114", "2026-01-05", Fixture("msil/tide-data-example.json"));
        Assert.AreEqual(3600, d.StepSec);
        Assert.AreEqual("2026-01-05T12:00:00.000Z", d.Start);
        Assert.HasCount(24, d.Tide);
        var tide = JsonSerializer.Serialize(SineDay());
        var full = Msil.ParseTide("0114", "2026-11-28", $$"""{"interval":60,"stationCode":"0114","tide":{{tide}}}""");
        Assert.AreEqual(60, full.StepSec);
        // time が無ければ、その日の 0 時 (日本時間) から
        Assert.AreEqual("2026-11-27T15:00:00.000Z", full.Start);
        // 時差の無い時刻は日本時間と読む
        Assert.AreEqual("2026-11-27T15:00:00.000Z", Msil.ParseTide("0114", "2026-11-28", $$"""{"time":"2026-11-28T00:00:00","tide":{{tide}}}""").Start);
        Assert.ThrowsExactly<FormatException>(() => Msil.ParseTide("0114", "2026-11-28", "{}"));
        Assert.ThrowsExactly<FormatException>(() => Msil.ParseTide("0114", "2026-11-28", """{"tide":[1,"x"]}"""));
    }

    static (TideFetcher Fetcher, ForeignKit.Handler Handler, Action<long> Advance, HttpClient Http) Setup(TempDb t)
    {
        new LayerCache(t.Db).Put(Msil.CacheId("tide"),
            JsonSerializer.Serialize(new MarineCollection(Msil.Parse(Msil.Tide, Fixture("msil/tide-station.json")).Features), MsilJson.Plain.MarineCollection));
        var tide = JsonSerializer.Serialize(SineDay());
        var handler = new ForeignKit.Handler((_, _) => ForeignKit.Ok($$"""{"time":"2026-11-28T00:00:00+09:00","interval":60,"stationCode":"0114","tide":{{tide}}}"""));
        var http = new HttpClient(handler);
        var now = DateTimeOffset.Parse("2026-11-28T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        return (new TideFetcher(t.Db, Key, http, () => now), handler, ms => now += ms, http);
    }

    [TestMethod]
    public async Task 一覧にある地点の今日の値を取得し同じ日はキャッシュを返す()
    {
        using var t = new TempDb();
        var (fetcher, handler, advance, http) = Setup(t);
        using var _ = http;
        var d = await fetcher.Today("0114");
        Assert.AreEqual("2026-11-28", d.Date);
        Assert.HasCount(1441, d.Tide);
        await fetcher.Today("0114");
        Assert.HasCount(1, handler.Calls);
        Assert.AreEqual(Key, handler.Calls[0].Headers["ocp-apim-subscription-key"]);
        Assert.DoesNotContain(Key, handler.Calls[0].Url);
        Assert.Contains("date=20261128", handler.Calls[0].Url);
        // 日本時間の日が替わったら取り直す
        advance(15 * 60 * 60_000);
        Assert.AreEqual("2026-11-29", (await fetcher.Today("0114")).Date);
        Assert.HasCount(2, handler.Calls);
    }

    [TestMethod]
    public void 一覧に無い地点と形の違うコードは取得しない()
    {
        using var t = new TempDb();
        var (fetcher, handler, _, http) = Setup(t);
        using var _h = http;
        foreach (var code in new[] { "1234", "../x", "" })
        {
            var e = Assert.ThrowsExactly<TideRefused>(() => fetcher.Today(code));
            Assert.AreEqual(404, e.Status);
        }
        Assert.IsEmpty(handler.Calls);
    }

    [TestMethod]
    public async Task 十分に30回より多くは取得しない()
    {
        using var t = new TempDb();
        var features = new JsonArray([.. Enumerable.Range(0, Msil.TideMaxFetches + 1).Select(i => (JsonNode)new JsonObject
        {
            ["type"] = "Feature",
            ["geometry"] = new JsonObject { ["type"] = "Point", ["coordinates"] = new JsonArray(140, 35) },
            ["properties"] = new JsonObject { ["kind"] = "tide", ["name"] = $"地点{i}", ["code"] = $"{1000 + i}" },
        })]);
        new LayerCache(t.Db).Put(Msil.CacheId("tide"), new JsonObject { ["type"] = "FeatureCollection", ["features"] = features }.ToJsonString());
        var tide = JsonSerializer.Serialize(SineDay());
        var handler = new ForeignKit.Handler((_, _) => ForeignKit.Ok($$"""{"tide":{{tide}}}"""));
        using var http = new HttpClient(handler);
        var now = DateTimeOffset.Parse("2026-11-28T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        var fetcher = new TideFetcher(t.Db, Key, http, () => now);
        for (var i = 0; i < Msil.TideMaxFetches; i++) await fetcher.Today($"{1000 + i}");
        var e = Assert.ThrowsExactly<TideRefused>(() => fetcher.Today($"{1000 + Msil.TideMaxFetches}"));
        Assert.AreEqual(429, e.Status);
        Assert.HasCount(Msil.TideMaxFetches, handler.Calls);
        now += 10 * 60_000;
        await fetcher.Today($"{1000 + Msil.TideMaxFetches}");
        Assert.HasCount(Msil.TideMaxFetches + 1, handler.Calls);
    }
}
