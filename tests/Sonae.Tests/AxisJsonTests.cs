using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>AXIS の読み手 (tests/axis.test.ts・axis-jmx.test.ts の「読む」と「XML に戻す」の意図)。Bun 版の出力 (golden) と比べる</summary>
[TestClass]
public sealed class AxisJsonTests
{
    static IEnumerable<object[]> Names(string prefix) => Golden.Names("axis").Where(n => ((string)n[0]).StartsWith(prefix, StringComparison.Ordinal));

    public static IEnumerable<object[]> Fixtures => Names("axis/");
    public static IEnumerable<object[]> Eews => Names("eew/");
    public static IEnumerable<object[]> Texts => Names("parse/");
    public static IEnumerable<object[]> Jmx => Names("jmx/");
    public static IEnumerable<object[]> JmxSkips => Names("jmx-skip/");

    static JsonNode In(string name) => Golden.Expected("axis", name)!["in"]!;

    static void Same(string name, JsonNode actual, string key = "out")
    {
        var expected = Golden.Expected("axis", name)![key];
        if (Golden.Diff(expected, actual, "$") is { } d) Assert.Fail($"{name}: {d}\n期待: {expected?.ToJsonString()}\n実際: {actual.ToJsonString()}");
    }

    [TestMethod]
    [DynamicData(nameof(Fixtures))]
    public void 試験のメッセージを読むとBun版と同じ(string name) =>
        Golden.AssertSame("axis", name, AxisKit.Of(AxisJson.Parse(Golden.Fixture(name))).ToJsonString());

    [TestMethod]
    [DynamicData(nameof(Eews))]
    public void 緊急地震速報の形を変えたものもBun版と同じ(string name) => Same(name, AxisKit.Of(AxisJson.ParseEew(AxisKit.Element(In(name)))));

    [TestMethod]
    [DynamicData(nameof(Texts))]
    public void 文字のメッセージ_ほかのチャンネル_形の違うものもBun版と同じ(string name) =>
        Same(name, AxisKit.Of(AxisJson.Parse(In(name).GetValue<string>())));

    [TestMethod]
    [DynamicData(nameof(Jmx))]
    public void 気象庁の電文をXMLに戻すとBun版と同じ字になり_読むと同じ(string name)
    {
        var g = Golden.Expected("axis", name)!;
        var code = g["code"]!.GetValue<string>();
        var xml = AxisJmx.ToXml(AxisKit.Element(g["in"]), code);
        Assert.AreEqual(g["xml"]!.GetValue<string>(), xml);
        if (g["out"] is null) return;
        var parse = JmaXml.WantedCodes.Contains(code) ? (Func<string, string, List<Normalized>>)JmaXml.ParseJmaXml : (x, c) => JmaWeather.ParseWeatherXml(x, c);
        Same(name, JsonNode.Parse(AxisKit.Run(() => NormalizedJson.Of(parse(xml, code))))!);
    }

    [TestMethod]
    [DynamicData(nameof(JmxSkips))]
    public void 読まない電文はBun版と同じ訳で捨てる(string name) => Same(name, AxisKit.Of(AxisJmx.Parse(AxisKit.Element(In(name)))));

    [TestMethod]
    public void 読むのは確かめた種別だけ() =>
        Assert.AreSequenceEqual(["VXSE51", "VXSE52", "VXSE53", "VXSE61"], AxisJmx.Codes.ToList());

    [TestMethod]
    public void 予報は警報の地域を持たず_警報の電文には印を付ける()
    {
        var f = AxisJson.Parse(Golden.Fixture("axis/made-forecast.json"));
        Assert.AreEqual("20261130100010-forecast-4", f.Key);
        Assert.IsNotNull(f.Report);
        Assert.IsEmpty(f.Report.WarnAreas);
        Assert.IsNull(f.Report.WarningTelegram);
        var w = AxisJson.Parse(Golden.Fixture("axis/made-warning.json"));
        Assert.IsNotNull(w.Report);
        Assert.IsTrue(w.Report.WarningTelegram);
        Assert.AreEqual("5-", w.Report.MaxInt);
    }

    [TestMethod]
    public void 読めない形のものの鍵はBunのhashと同じ()
    {
        var g = Golden.Expected("axis", "hash")!;
        var texts = g["in"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.AreSequenceEqual(g["out"]!.AsArray().Select(n => n!.GetValue<string>()).ToList(), texts.Select(AxisJson.HashKey).ToList());
    }

    [TestMethod]
    public void 気象庁の電文の作り物は気象庁のフィードと同じ源と鍵()
    {
        var m = AxisJson.Parse(Golden.Fixture("axis/made-jmx-VXSE52.json"));
        Assert.AreEqual("jmx-seismology", m.Channel);
        Assert.IsNotNull(m.Message);
        Assert.AreEqual("jma", m.Message.Source);
        Assert.AreEqual("https://www.data.jma.go.jp/developer/xml/data/20080613234615_0_VXSE52_010000.xml", m.Message.Key);
        Assert.IsNotNull(m.Message.Xml);
        var items = JmaXml.ParseJmaXml(m.Message.Xml, "VXSE52");
        Assert.AreEqual(NormalizedJson.Of(JmaXml.ParseJmaXml(Golden.Fixture("jma/32-35_06_01_240613_VXSE52.xml"), "VXSE52")), NormalizedJson.Of(items));
        using var doc = JsonDocument.Parse(NormalizedJson.Of(items));
        Assert.AreEqual("20080614084350", doc.RootElement[0].GetProperty("eventId").GetString());
    }
}
