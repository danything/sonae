using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>
/// 気象庁ホームページ (bosai) の予備の読み手 (tests/jma-bosai-eqvol.test.ts・jma-bosai-weather.test.ts の「読み方」の意図)。
/// Bun 版の出力 (golden) と比べる
/// </summary>
[TestClass]
public sealed class BosaiParseTests
{
    static JsonNode G(string name) => Golden.Expected("axis", name)!;
    static string InText(string name) => G(name)["in"]!.GetValue<string>();
    static string F(string path) => Golden.Fixture($"jma-bosai/{path}");

    static void Same(string name, JsonNode? actual, bool hasIn = true)
    {
        var expected = hasIn ? G(name)["out"] : G(name);
        if (Golden.Diff(expected, actual, "$") is { } d) Assert.Fail($"{name}: {d}\n期待: {expected?.ToJsonString()}\n実際: {actual?.ToJsonString()}");
    }

    static JsonNode? Run(Func<JsonNode?> f)
    {
        try
        {
            return f() ?? JsonValue.Create((string?)null);
        }
        catch (Exception e)
        {
            return new JsonObject { ["error"] = Fetching.Describe(e) };
        }
    }

    static JsonNode? Items(List<Normalized> items) => JsonNode.Parse(NormalizedJson.Of(items));

    static JsonNode Tsunamis(List<BosaiEqvol.TsunamiEntry> list) =>
        new JsonArray([.. list.Select(i => (JsonNode)new JsonObject { ["name"] = i.Name, ["code"] = i.Code, ["reportedAt"] = i.ReportedAt })]);

    static JsonNode Volcanoes(List<BosaiEqvol.VolcanoEntry> list) =>
        new JsonArray([.. list.Select(i => (JsonNode)new JsonObject { ["eventId"] = i.EventId, ["reportedAt"] = i.ReportedAt })]);

    static JsonNode? Without(JsonNode? n, params string[] keys)
    {
        if (n is JsonObject o)
            foreach (var k in keys) o.Remove(k);
        return n;
    }

    static JsonNode Warnings((List<BosaiWeather.WarningEntry> Warnings, int Unknown) r) => new JsonObject
    {
        ["warnings"] = new JsonArray([.. r.Warnings.Select(w => (JsonNode)new JsonObject
        {
            ["key"] = w.Key,
            ["controlAt"] = w.ControlAt,
            ["body"] = w.Body,
            ["warning"] = Without(AxisKit.Node(w.Warning), "updatedAt"),
        })]),
        ["unknown"] = r.Unknown,
    };

    static JsonNode? Denbun(WeatherInfo? i) => i is null ? null : Without(AxisKit.Node(i), "updatedAt", "cancelled");

    static readonly BosaiWeather.Areas Table = BosaiWeather.ParseAreas(F("area.json"));

    [TestMethod]
    public void 津波の高さの文を電文のdescriptionの形に作り直す()
    {
        var heights = G("bosai/height")["in"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Same("bosai/height", new JsonArray([.. heights.Select(h => (JsonNode)JsonValue.Create(BosaiEqvol.TsunamiHeightText(h)))]));
        Assert.AreEqual("０．２ｍ未満", BosaiEqvol.TsunamiHeightText("<0.2"));
        Assert.AreEqual("１０ｍ超", BosaiEqvol.TsunamiHeightText(">10"));
    }

    [TestMethod]
    public void 津波の一覧から本文の名前と種別と時刻を読む()
    {
        Same("bosai/tsunami-list", Tsunamis(BosaiEqvol.ParseTsunamiList(F("tsunami-list.json"))), hasIn: false);
        Same("bosai/tsunami-list-made", Tsunamis(BosaiEqvol.ParseTsunamiList(InText("bosai/tsunami-list-made"))));
        Assert.ThrowsExactly<JmaFormatException>(() => BosaiEqvol.ParseTsunamiList("{}"));
    }

    [TestMethod]
    public void 津波の本文を気象庁XMLと同じ津波の報に読む()
    {
        Same("bosai/tsunami", Items(BosaiEqvol.ParseTsunami(F("20261106195344_20261106193937_VTSE41_0.json"), "VTSE41")), hasIn: false);
        // 津波情報 (VTSE51) のサンプル電文を bosai の形に直したもの
        Same("bosai/tsunami-vtse51", Items(BosaiEqvol.ParseTsunami(InText("bosai/tsunami-vtse51"), "VTSE51")));
    }

    [TestMethod]
    public void 津波の高さが文字でなければ読めないとし_数でも言葉でもなければ条件に落とす()
    {
        Same("bosai/tsunami-height-object", Run(() => Items(BosaiEqvol.ParseTsunami(InText("bosai/tsunami-height-object"), "VTSE41"))));
        Same("bosai/tsunami-height-nan", Run(() => Items(BosaiEqvol.ParseTsunami(InText("bosai/tsunami-height-nan"), "VTSE41"))));
    }

    [TestMethod]
    public void JSONをXMLに戻すとき字を逃がし_英語の名前とnullを捨てる()
    {
        var cases = G("bosai/json-to-xml")["in"]!.AsArray();
        Same("bosai/json-to-xml", new JsonArray([.. cases.Select(c => (JsonNode)JsonValue.Create(BosaiEqvol.JsonToXml(AxisKit.Element(c![0]), c[1]!.GetValue<string>())))]));
    }

    [TestMethod]
    public void 噴火警報_予報の本文を気象庁XMLと同じ火山の報に読む()
    {
        var text = F("volcano-warning-508.json");
        Same("bosai/volcano-508", Items(BosaiEqvol.ParseVolcano(text, "VFVO50")), hasIn: false);
        Same("bosai/volcano-508-as-56", Run(() => Items(BosaiEqvol.ParseVolcano(text, "VFVO56"))), hasIn: false);
        Same("bosai/volcano-empty", Run(() => Items(BosaiEqvol.ParseVolcano("{}", "VFVO50"))), hasIn: false);
        // サンプル電文と同じ中身なら、id・タイトル・見出しが電文と同じ (置き換えても通知が鳴り直さない)
        Same("bosai/volcano-sample", Items(BosaiEqvol.ParseVolcano(InText("bosai/volcano-sample"), "VFVO50")));
    }

    [TestMethod]
    public void 火山の一覧から識別番号と発表の時刻を古い順に読む()
    {
        Same("bosai/volcano-list", Volcanoes(BosaiEqvol.ParseVolcanoList(F("volcano-warning.json"))), hasIn: false);
        Same("bosai/volcano-list-made", Volcanoes(BosaiEqvol.ParseVolcanoList(InText("bosai/volcano-list-made"))));
        Assert.IsEmpty(BosaiEqvol.ParseVolcanoList("[]"));
    }

    [TestMethod]
    public void 地域の表を読む()
    {
        static JsonObject Map(Dictionary<string, string> m) => new([.. m.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))]);
        var a = BosaiWeather.ParseAreas(InText("bosai/areas"));
        Same("bosai/areas", new JsonObject { ["offices"] = Map(a.Offices), ["class10"] = Map(a.Class10), ["class20"] = Map(a.Class20) });
        Same("bosai/areas-size", new JsonObject { ["offices"] = Table.Offices.Count, ["class10"] = Table.Class10.Count, ["class20"] = Table.Class20.Count }, hasIn: false);
        Assert.ThrowsExactly<JmaFormatException>(() => BosaiWeather.ParseAreas("[]"));
    }

    [TestMethod]
    public void 警報_注意報の一覧をR06の電文と同じ形にする()
    {
        Same("bosai/warnings", Warnings(BosaiWeather.ParseWarnings(F("warning-map.json"), Table)), hasIn: false);
        // 危険警報・知らない種類のコードと地域の表に無い府県予報区・訂正と見出しの無い報など
        foreach (var name in new[] { "bosai/warnings-49", "bosai/warnings-unknown", "bosai/warnings-misc" })
            Same(name, Warnings(BosaiWeather.ParseWarnings(InText(name), Table)));
        var (ws, unknown) = BosaiWeather.ParseWarnings(InText("bosai/warnings-unknown"), Table);
        Assert.AreEqual(2, unknown);
        Assert.HasCount(3, ws);
        Assert.ThrowsExactly<JmaFormatException>(() => BosaiWeather.ParseWarnings("""{"a":1}""", Table));
    }

    [TestMethod]
    public void 種類の名前はサンプル電文R06の名前と同じ字()
    {
        foreach (var (file, code) in new[]
        {
            ("15_16_01_241031_VPWW56.xml", "VPWW56"),
            ("15_16_04_251222_VPWW58.xml", "VPWW58"),
            ("15_16_06_241226_VPWW60.xml", "VPWW60"),
            ("15_16_07_250825_VPWW61.xml", "VPWW61"),
            ("15_17_01_251222_VPWW55.xml", "VPWW55"),
        })
        {
            var w = JmaWeather.ParseWeatherXml(Golden.Fixture($"jma/{file}"), code).OfType<WarningItem>().Single().Warning;
            foreach (var k in w.Areas.Concat(w.Released).SelectMany(a => a.Kinds)) Assert.AreEqual(k.Name, BosaiWeather.KindNames[k.Code]);
        }
    }

    [TestMethod]
    public void 気象情報の一覧から府県気象防災速報だけを新しい順に()
    {
        static JsonNode Infos(List<BosaiWeather.InfoEntry> l) => new JsonArray([.. l.Select(i => (JsonNode)new JsonObject { ["name"] = i.Name, ["controlAt"] = i.ControlAt })]);
        Same("bosai/information", Infos(BosaiWeather.ParseInformation(F("information.json"))), hasIn: false);
        Same("bosai/information-made", Infos(BosaiWeather.ParseInformation(InText("bosai/information-made"))));
        Assert.ThrowsExactly<JmaFormatException>(() => BosaiWeather.ParseInformation("{}"));
    }

    [TestMethod]
    public void 府県気象防災速報の本文を気象庁XMLのVPBS50と同じ形の報にする()
    {
        var info = BosaiWeather.ParseDenbun(F("20261126190843_0_VPBS50_471000.json"));
        Same("bosai/denbun", Denbun(info), hasIn: false);
        Assert.IsNotNull(info);
        Assert.IsTrue(Model.Warnings.IsNotifiedBosai(info));
        // 記録雨だけの速報は採らず、取消は情報タグが無くても採る。一連の情報の鍵は XML と同じ規則
        foreach (var name in new[] { "bosai/denbun-record", "bosai/denbun-cancel", "bosai/denbun-no-event" })
            Same(name, Run(() => Denbun(BosaiWeather.ParseDenbun(InText(name)))));
        Assert.ThrowsExactly<JmaFormatException>(() => BosaiWeather.ParseDenbun("[]"));
    }
}
