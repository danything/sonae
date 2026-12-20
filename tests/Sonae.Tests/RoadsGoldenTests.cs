using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>通行止め・自動の発見・YouTube の読み手を、Bun 版の出力 (Golden/roads.json、b79f8f1 の dotnet/compare/golden/roads.ts) と比べる</summary>
[TestClass]
public sealed class RoadsGoldenTests
{
    const string Updated = "2026-07-31T07:00:00.000Z";

    public static IEnumerable<object[]> Cases => Golden.Names("roads").Where(n => ((string)n[0]).Contains('/', StringComparison.Ordinal));

    static JsonNode? Error(Func<JsonNode?> f)
    {
        try
        {
            return f();
        }
        catch (Exception e) when (e is FormatException or GoJpException)
        {
            return new JsonObject { ["error"] = true };
        }
    }

    static JsonNode? Run(string name, JsonNode input) => name[..name.IndexOf('/')] switch
    {
        "roads" => Error(() => JsonNode.Parse(JsonSerializer.Serialize(Roads.Parse((string)input!, Updated), RoadsJson.Relaxed.ListRoadFeature))),
        "slugs" => Error(() => new JsonArray([.. RoadDiscover.DisasterSlugs((string)input!).Select(s => (JsonNode)s)])),
        "map" => Map(RoadDiscover.ReadDisasterMap((string)input["html"]!, (string)input["slug"]!)),
        _ => throw new InvalidOperationException(name),
    };

    static JsonObject Map((string Name, List<string> Urls) m) => new() { ["name"] = m.Name, ["urls"] = new JsonArray([.. m.Urls.Select(u => (JsonNode)u)]) };

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Bun版と同じに読む(string name)
    {
        var c = Golden.Expected("roads", name)!.AsObject();
        var actual = Run(name, c["input"]!);
        if (Golden.Diff(c["output"], actual, "$") is { } d) Assert.Fail($"{name}: {d}\n実際: {actual?.ToJsonString()}");
    }

    [TestMethod]
    public void 登録できるURLの判定がBun版と同じ()
    {
        foreach (var (url, expected) in Golden.Expected("roads", "problem")!.AsObject())
            Assert.AreEqual(expected is null ? null : (string?)expected, Roads.UrlProblem(url), url);
    }

    [TestMethod]
    public void 環境変数のURLの並びの読み方がBun版と同じ()
    {
        foreach (var (env, expected) in Golden.Expected("roads", "urls")!.AsObject())
        {
            var (urls, rejected) = Roads.Urls(env);
            var actual = new JsonObject
            {
                ["urls"] = new JsonArray([.. urls.Select(u => (JsonNode)u)]),
                ["rejected"] = new JsonArray([.. rejected.Select(r => (JsonNode)new JsonObject { ["url"] = r.Url, ["why"] = r.Why })]),
            };
            if (Golden.Diff(expected, actual, "$") is { } d) Assert.Fail($"{env}: {d}");
        }
    }

    [TestMethod]
    public void 自動の発見のオンオフと見つけたURLの形がBun版と同じ()
    {
        foreach (var (env, expected) in Golden.Expected("roads", "discoverOn")!.AsObject())
            Assert.AreEqual((bool)expected!, RoadDiscover.On(env), env);
        Assert.IsTrue(RoadDiscover.On(null));
        foreach (var (url, expected) in Golden.Expected("roads", "geojson")!.AsObject())
            Assert.AreEqual((bool)expected!, RoadDiscover.DiscoveredGeojson().IsMatch(url), url);
    }

    [TestMethod]
    public void YouTubeの動画を出してよいかがBun版と同じ()
    {
        var cam = Livecams.All.Single(c => c.Id == "oshima-motomachi");
        foreach (var (name, c) in Golden.Expected("roads", "usable")!.AsObject())
        {
            var v = YtVideo.From(JsonDocument.Parse(c!["input"]!.ToJsonString()).RootElement.Clone());
            Assert.AreEqual((bool)c["output"]!, v.Usable(cam), name);
        }
    }
}
