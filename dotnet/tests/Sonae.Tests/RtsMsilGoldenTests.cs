using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>TREM-RTS・SeisJS・海しる・潮位観測情報・地名の読みの読み手を、Bun 版の出力 (Golden/rts-msil.json) と比べる</summary>
[TestClass]
public sealed class RtsMsilGoldenTests
{
    public static IEnumerable<object[]> Names => Golden.Names("rts-msil");

    static JsonNode Input(string name) => Golden.Expected("rts-msil", name)!["input"]!;

    static JsonElement Element(JsonNode? n) => JsonDocument.Parse(n?.ToJsonString() ?? "null").RootElement.Clone();

    static JsonArray Pair(string k, JsonNode? v) => new(JsonValue.Create(k), v);

    static JsonNode Station(RtsStation s) => new JsonArray(s.Lon, s.Lat);

    static JsonNode? Run(string name)
    {
        var input = Input(name);
        var group = name == "msil/height" ? name : name[..(name.LastIndexOf('/') is var i and > 0 ? i : name.Length)];
        switch (group)
        {
            case "trem/stations":
                return new JsonArray([.. TremSource.ParseStations((string)input!).Select(p => Pair(p.Key, Station(p.Value)))]);
            case "trem/rts":
                return new JsonArray([.. TremSource.DecodeRts((string)input!).Select(p => Pair(p.Key, p.Value))]);
            case "seis/list":
                return new JsonArray([.. SeisSource.ParseList(Element(input)).Select(p => Pair(p.Key, Station(p.Value)))]);
            case "seis/reading":
                {
                    var r = SeisSource.Parse(Element(input));
                    if (r is null) return null;
                    var o = new JsonObject { ["id"] = r.Id, ["i"] = r.I, ["private"] = r.Private };
                    if (r.At is { } at) o["at"] = Station(at);
                    return o;
                }
            case "tide":
                {
                    var d = Msil.ParseTide((string)input["code"]!, (string)input["date"]!, (string)input["text"]!);
                    return JsonNode.Parse(JsonSerializer.Serialize(d, MsilJson.Plain.TideDay));
                }
            case "tidetime":
                return TideProbe.ParseTime((string)input!);
            case "triggers":
                {
                    static List<T> Read<T>(JsonNode? list) => [.. list!.AsArray().Select(x => Json.Read<T>(x!.ToJsonString())!)];
                    var s = new ProbeState(Read<Tsunami>(input["tsunamis"]), Read<Quake>(input["quakes"]), Read<WeatherWarning>(input["warnings"]));
                    var now = input["now"] is { } n ? (long)n : DateTimeOffset.Parse("2026-11-16T10:30:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
                    return new JsonArray([.. TideProbe.Triggers(s, now).Select(x => JsonValue.Create(x))]);
                }
            case "readings":
                return new JsonArray([.. Readings.All.Select(r => new JsonObject { ["surface"] = r.Surface, ["pronunciation"] = r.Pronunciation, ["accent"] = r.Accent })]);
            case "msil/height":
                return new JsonArray([.. input.AsArray().Select(h => Msil.HeightOf((string)h!) is { } v ? JsonValue.Create(v) : null)]);
            default:
                {
                    // msil/<層>/<名前>
                    var kind = name.Split('/')[1];
                    var l = Msil.Layers.FirstOrDefault(x => x.Kind == kind) ?? Msil.Gnssa;
                    var r = Msil.Parse(l, (string)input!);
                    var fc = JsonNode.Parse(JsonSerializer.Serialize(new MarineCollection(r.Features), MsilJson.Plain.MarineCollection))!;
                    return new JsonObject { ["features"] = fc["features"]!.DeepClone(), ["count"] = r.Count, ["more"] = r.More };
                }
        }
    }

    [TestMethod]
    [DynamicData(nameof(Names))]
    public void Bun版と同じに読む(string name)
    {
        JsonNode? actual;
        try
        {
            actual = Run(name);
        }
        catch (Exception e) when (e is not AssertFailedException)
        {
            actual = new JsonObject { ["throws"] = true };
        }
        var expected = Golden.Expected("rts-msil", name)!["output"];
        var diff = Golden.Diff(expected, actual, "$");
        if (diff is not null) Assert.Fail($"rts-msil/{name}: {diff}\n期待: {expected?.ToJsonString()}\n実際: {actual?.ToJsonString()}");
    }
}
