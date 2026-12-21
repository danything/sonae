using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>
/// 保存 (Store) を Bun 版と突き合わせる。golden (b79f8f1 の dotnet/compare/golden/store.ts) の入力の列を C# の読み手で Incoming にして
/// C# の Store に入れ、返ったイベントの列と読み出しが Bun 版と同じかを見る。時刻は固定
/// </summary>
[TestClass]
public sealed class StoreGoldenTests
{
    const string Group = "store";

    public static IEnumerable<object[]> Cases => Golden.Names(Group);

    static JsonElement Element(JsonNode? n) => JsonDocument.Parse(n?.ToJsonString() ?? "null").RootElement.Clone();

    static List<Normalized> TryItems(Func<List<Normalized>> f)
    {
        try
        {
            return f();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>golden の 1 つの入力を Incoming にする (store.ts の incomings)</summary>
    static List<Incoming> Incomings(JsonObject s, string now)
    {
        var kind = (string)s["kind"]!;
        var key = (string?)s["key"];
        var code = (string?)s["code"] ?? "";
        var text = s["file"] is { } file ? Golden.Fixture((string)file!) : (string?)s["text"] ?? "";
        var input = s["input"];
        var pick = (string?)s["pick"];
        List<Incoming> Keyed(List<WolfxKeyed> rows, string c) =>
            [.. (pick == "last" ? rows.TakeLast(1) : pick == "first" ? rows.Take(1) : rows)
                .Select(r => new Incoming { Source = "wolfx", Key = key ?? r.Key, Code = c, Items = [r.Item] })];
        switch (kind)
        {
            case "jma":
            case "weather":
                return
                [
                    new Incoming
                    {
                        Source = kind == "jma" ? "jma" : "jma-weather",
                        Key = key ?? "",
                        Code = code,
                        Body = text,
                        Items = TryItems(() => kind == "jma" ? JmaXml.ParseJmaXml(text, code) : JmaWeather.ParseWeatherXml(text, code)),
                    },
                ];
            case "p2p":
                return
                [
                    new Incoming
                    {
                        Source = "p2p",
                        Key = key ?? "",
                        // JS の String(value.code)
                        Code = input?["code"] is JsonValue v && v.TryGetValue<string>(out var sc) ? sc : input?["code"]?.ToJsonString() ?? "undefined",
                        Body = input?.ToJsonString(),
                        Items = P2pJson.Parse(Element(input)),
                    },
                ];
            case "wolfx":
                {
                    var m = WolfxJson.Parse(Element(input));
                    if (m.Type != "eew" || m.Report is null) return [];
                    return [new Incoming { Source = "wolfx", Key = key ?? m.Key ?? "", Code = "jma_eew", Items = [new EewItem(m.Report)] }];
                }
            case "eqlist":
                return Keyed(WolfxJson.ParseEqlist(Element(input), (string?)s["at"] ?? now), "jma_eqlist");
            case "special":
                return Keyed(WolfxJson.ParseSpecialEq(Element(input)), "jma_special_eq");
            case "tsunami":
                return Keyed(WolfxJson.ParseTsunami(Element(input)), "jma_tsunami");
            case "usgs":
                return Usgs.Parse(text);
            case "geonet":
                return Geonet.Parse(text);
            case "cwa":
                return Cwa.Parse(text);
            case "emsc":
                return EmscSource.Parse(text) is { } e ? [e] : [];
            default:
                throw new InvalidOperationException($"知らない kind: {kind}");
        }
    }

    static JsonNode? Node<T>(T value) => JsonNode.Parse(Json.Write(value));
    static JsonArray Nodes<T>(IEnumerable<T> items) => [.. items.Select(Node)];

    /// <summary>light: 地震の報の並びと観測点を外す (store.ts の strip)</summary>
    static JsonNode? Strip(JsonNode? n, bool light)
    {
        if (light && n is JsonObject o)
        {
            o.Remove("reports");
            o.Remove("stations");
        }
        return n;
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Bun版と同じに保存して読み出す(string name)
    {
        var c = Golden.Expected(Group, name)!.AsObject();
        var now = (string)c["now"]!;
        var light = (bool?)c["light"] ?? false;
        var dir = Path.Combine(Path.GetTempPath(), $"sonae-store-{Guid.NewGuid():N}");
        try
        {
            using var db = new Database(new Settings { DataDir = dir });
            var store = new Store(db, () => now);
            var events = new JsonArray();
            foreach (var step in c["steps"]!.AsArray())
            {
                var one = new JsonArray();
                foreach (var m in Incomings(step!.AsObject(), now))
                    foreach (var e in store.Ingest(m))
                        one.Add(new JsonObject { ["seq"] = e.Seq, ["type"] = e.Type, ["data"] = Strip(JsonNode.Parse(e.Data), light) });
                events.Add(one);
            }
            var volcanoes = store.Volcanoes();
            var infos = store.WeatherInfos();
            var typhoons = infos.Where(i => i.Kind == "typhoon").Select(i => i.Series).Distinct().ToList();
            var reads = new JsonObject
            {
                ["quakes"] = new JsonArray([.. store.Quakes().Select(q => Strip(Node(q), light))]),
                ["tsunamis"] = Nodes(store.Tsunamis()),
                ["eews"] = Nodes(store.Eews(20, true)),
                ["advisories"] = Nodes(store.Advisories()),
                ["volcanoes"] = Nodes(volcanoes),
                ["volcanoLevels"] = Nodes(store.VolcanoLevels()),
                ["volcanoAsh"] = new JsonArray([.. volcanoes.Select(v => store.VolcanoAsh(v.Id) is { } a ? Node(a) : null)]),
                ["longPeriods"] = Nodes(store.LongPeriods()),
                ["currentWarnings"] = Nodes(store.CurrentWarnings()),
                ["outlooks"] = Nodes(store.Outlooks()),
                ["weatherInfos"] = Nodes(infos),
                ["typhoonTracks"] = new JsonArray([.. typhoons.Select(s => (JsonNode)new JsonArray([..
                    store.TyphoonTrack(s).Select(p => (JsonNode)new JsonObject { ["time"] = p.Time, ["lat"] = p.Lat, ["lon"] = p.Lon })]))]),
                ["typhoonProbabilities"] = new JsonArray([.. typhoons.Select(s => store.TyphoonProbability(s) is { } p ? Node(p) : null)]),
                ["foreignQuakes"] = Nodes(store.ForeignQuakes()),
                ["lastSeq"] = store.LastSeq(),
                ["eventsAfter"] = new JsonArray([.. store.EventsAfter(0).Select(e => (JsonNode)new JsonArray(e.Seq, e.Type))]),
            };
            if (Golden.Diff(c["events"], events, "$.events") is { } d) Assert.Fail($"{name}: {d}");
            if (Golden.Diff(c["reads"], reads, "$.reads") is { } r) Assert.Fail($"{name}: {r}");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
