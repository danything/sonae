using System.Text.Json.Nodes;
using Sonae.Sources;
using static Sonae.Tests.ForeignKit;

namespace Sonae.Tests;

/// <summary>海外の地震と国際津波の読み手を、Bun 版の出力 (Golden/foreign.json、b79f8f1 の dotnet/compare/golden/foreign.ts) と比べる</summary>
[TestClass]
public sealed class ForeignGoldenTests
{
    public static IEnumerable<object[]> Names => Golden.Names("foreign");

    static readonly string Usgs_ = Golden.Fixture("usgs/4.5_day.geojson");
    static readonly string[] EmscLines = Golden.Fixture("emsc/made-messages.jsonl").Trim().Split('\n');
    static readonly string PtwcFeed = Golden.Fixture("ptwc/PHEBAtom.xml");
    static readonly string Wepa = Golden.Fixture("jma-bosai/20261025022014_0_WEPA40_RJTD.txt");

    static string Edit(string json, Action<JsonNode> edit)
    {
        var n = JsonNode.Parse(json)!;
        edit(n);
        // TS の試験と同じく JSON.stringify の形で書く
        return ForeignJs.Stringify(ForeignJs.ParseJson(n.ToJsonString()));
    }

    static string PtwcEntry(string link, string title) =>
        $"<feed><title>T</title><entry><id>urn:uuid:x</id><updated>2026-11-13T16:43:19Z</updated><title>{title}</title>{link}</entry></feed>";

    static string Emsc(string text) => Text(EmscSource.Parse(text) is { } m ? ForeignKit.Of(m) : null);

    static string Actual(string name) => name switch
    {
        "usgs/day" => ForeignKit.Of(Usgs.Parse(Usgs_)),
        "usgs/quarry" => ForeignKit.Of(Usgs.Parse(Edit(Usgs_, d => d["features"]![0]!["properties"]!["type"] = "quarry blast"))),
        "emsc/0" => Emsc(EmscLines[0]),
        "emsc/1" => Emsc(EmscLines[1]),
        "emsc/2" => Emsc(EmscLines[2]),
        "emsc/delete" => Emsc("""{"action":"delete"}"""),
        "emsc/no-lastupdate" => Emsc(Edit(EmscLines[0], d => d["data"]!["properties"]!.AsObject().Remove("lastupdate"))),
        "emsc/no-lastupdate-fixed" => Emsc(Edit(EmscLines[0], d =>
        {
            d["data"]!["properties"]!.AsObject().Remove("lastupdate");
            d["action"] = "update";
            d["data"]!["properties"]!["mag"] = 5.2;
        })),
        "emsc/textual" => Emsc(Edit(EmscLines[0], d =>
        {
            var p = d["data"]!["properties"]!;
            p["lat"] = " -1.5e0 ";
            p["lon"] = "0x10";
            p["depth"] = -7.25;
            p["mag"] = "4.50";
            p["flynn_region"] = "  ";
            p["unid"] = "a/b";
            p["lastupdate"] = "壊れた";
        })),
        "geonet/mmi4" => ForeignKit.Of(Geonet.Parse(Golden.Fixture("geonet/quake-mmi4.json"))),
        "geonet/edge" => ForeignKit.Of(Geonet.Parse(Edit(Golden.Fixture("geonet/quake-mmi4.json"), d =>
        {
            double[] mags = [4.25, 4.35, 0.05];
            double[] lats = [-42.125, 1e-7, -0.001];
            var fs = d["features"]!.AsArray();
            for (var i = 0; i < fs.Count; i++)
            {
                fs[i]!["properties"]!["magnitude"] = mags[i];
                fs[i]!["properties"]!["quality"] = "best";
                fs[i]!["geometry"]!["coordinates"]![1] = lats[i];
            }
        }))),
        "cwa/made" => ForeignKit.Of(Cwa.Parse(Golden.Fixture("cwa/made-E-A0015-001.json"))),
        "cwa/time" => Text(new JsonArray([.. new[]
        {
            "2026-11-13 10:20:30", "2026-11-13T10:20:30+08:00", "2026-11-13 10:20:30Z", "2026-11-13 10:20:30.5+0900", "不明",
        }.Select(s => (JsonNode?)(Cwa.ToIso(s) is { } t ? JsonValue.Create(t) : null))])),
        "cwa/link" => Text(new JsonArray([.. new[]
        {
            "https://scweb.cwa.gov.tw/zh-tw/earthquake/", "https://cwa.gov.tw/", "https://evilcwa.gov.tw/", "http://www.cwa.gov.tw/", "https://cwa.gov.tw.example/",
        }.Select(s => (JsonNode?)JsonValue.Create(Cwa.Link(s)))])),
        "ptwc/feed" => ForeignKit.Of(Ptwc.Parse(PtwcFeed)),
        "ptwc/empty" => ForeignKit.Of(Ptwc.Parse("<feed><title>x</title></feed>")),
        "ptwc/evil" => ForeignKit.Of(Ptwc.Parse(PtwcFeed.Replace(
            "https://www.tsunami.gov/events/PHEB/2026/11/13/26317050/1/WECA42/WECA42.txt", "javascript:alert(1)", StringComparison.Ordinal))),
        "ptwc/http-entities" => ForeignKit.Of(Ptwc.Parse(PtwcEntry("""<link href="http://www.tsunami.gov/a.txt" rel="alternate"/>""", "A &amp; B &#x41;&#66; <b>C</b>"))),
        "jma-bosai/list" => Text(new JsonArray([.. BosaiTsunami.ParseList(Golden.Fixture("jma-bosai/list.json")).Select(ForeignKit.Of)])),
        "jma-bosai/advisory" => Text(ForeignKit.Of(BosaiTsunami.ToAdvisory(BosaiTsunami.ParseList(Golden.Fixture("jma-bosai/list.json"))[0], Wepa))),
        "jma-bosai/advisories" => Text(new JsonArray([.. BosaiTsunami.ParseList(Golden.Fixture("jma-bosai/list.json")).Select(i => ForeignKit.Of(BosaiTsunami.ToAdvisory(i, Wepa)))])),
        "jma-bosai/bare" => Text(ForeignKit.Of(BosaiTsunami.ToAdvisory(
            new BosaiTsunami.ListItem("2026-11-01T00:00:00Z", "20261301000000_0_WEPA40_RJTD.txt", "-13.8", "-170.1", 10.5, 6.25),
            "\r\nTSUNAMI MESSAGE\r\n\r\nEVALUATION\r\n\r\n  NO THREAT  \r\n"))),
        "jma-bosai/bad-list" => Text(new JsonArray([.. BosaiTsunami.ParseList(
            """[{"fname":"../../etc/passwd","time":"x"},{"fname":"20261025022014_10_WEPA40_RJTD.txt","time":"2026-10-25T02:20:00Z"},{"fname":"20261025022014_1_WEPA40_RJTD.txt","time":"2026-10-25T02:20:00Z","epicenter":{"lat":1},"depth":"5"}]""")
            .Select(ForeignKit.Of)])),
        _ => throw new InvalidOperationException($"{name} の入力がありません"),
    };

    [TestMethod]
    [DynamicData(nameof(Names))]
    public void Bun版と同じに読む(string name) => Golden.AssertSame("foreign", name, Actual(name));
}
