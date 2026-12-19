using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>
/// 気象庁防災情報 XML の読み手 (tests/jma-xml.test.ts・jma-weather.test.ts・typhoon.test.ts・volcano*.test.ts・
/// weather-notes.test.ts・outlook.test.ts・info.test.ts の、読み方の意図)。値の全部は golden (Bun 版の出力) と比べる
/// </summary>
[TestClass]
public sealed partial class JmaXmlTests
{
    /// <summary>種別をファイル名から取る (tests/helpers.ts の codeOf)。サンプルの VXKOii はフィードでは VXKO50〜89 の 1 つ</summary>
    static string CodeOf(string file) => file.Contains("VXKOii", StringComparison.Ordinal) ? "VXKO53" : CodePattern().Match(file) is { Success: true } m ? m.Groups[1].Value : "";

    [GeneratedRegex(@"_([A-Z]{4}[0-9]{2})\.xml\z")]
    private static partial Regex CodePattern();

    static string Fixture(string file) => Golden.Fixture($"jma/{file}");

    static T One<T>(List<Normalized> items) where T : Normalized
    {
        Assert.HasCount(1, items);
        return Assert.IsInstanceOfType<T>(items[0]);
    }

    static T Jma<T>(string file) where T : Normalized => One<T>(JmaXml.ParseJmaXml(Fixture(file), CodeOf(file)));
    static WeatherInfo Info(string file, string? code = null) => One<WeatherItem>(JmaWeather.ParseWeatherXml(Fixture(file), code ?? CodeOf(file))).Info;
    static WeatherWarning Warning(string file, string code) => One<WarningItem>(JmaWeather.ParseWeatherXml(Fixture(file), code)).Warning;

    static string ReplaceFirst(string s, string from, string to)
    {
        var i = s.IndexOf(from, StringComparison.Ordinal);
        return i < 0 ? s : string.Concat(s.AsSpan(0, i), to, s.AsSpan(i + from.Length));
    }

    [GeneratedRegex("<URI>[^<]*</URI>")]
    private static partial Regex UriElement();

    [GeneratedRegex(@"<Name>レベル３大雨警報</Name>\s*<Code>03</Code>")]
    private static partial Regex RainWarning();

    [GeneratedRegex(@"<Name>やや多量の降灰</Name>(\s*)<Code>72</Code>")]
    private static partial Regex RatherHeavyAsh();

    static string Run(Func<List<Normalized>> f)
    {
        try
        {
            return NormalizedJson.Of(f());
        }
        catch (Exception e)
        {
            return new JsonObject { ["error"] = Fetching.Describe(e) }.ToJsonString();
        }
    }

    static string FeedJson(List<FeedEntry> entries) =>
        new JsonArray([.. entries.Select(e => (JsonNode)new JsonObject { ["id"] = e.Id, ["url"] = e.Url, ["updated"] = e.Updated, ["title"] = e.Title, ["code"] = e.Code })]).ToJsonString();

    const string TextShapes = """
<?xml version="1.0"?>
<Report xmlns="urn:x" xmlns:jmx_eb="urn:eb">
  <Control><Status> 通常 </Status></Control>
  <Head>
    <Title>  地震・津波に関するお知らせ  </Title>
    <ReportDateTime>2010-05-14T10:00:00+09:00</ReportDateTime>
    <EventID>  </EventID>
    <Headline><Text><![CDATA[  見出し&lt;  ]]></Text></Headline>
  </Head>
  <Body>
    <Text type="本文">
  一行目&amp;
  二行目　
</Text>
  </Body>
</Report>
""";

    const string InlineFeed = """
<?xml version="1.0" encoding="utf-8"?><feed xmlns="http://www.w3.org/2005/Atom">
<entry><title>a</title><id>urn:1</id><updated>2026-11-21T00:00:00Z</updated><link type="application/xml" href="https://example.invalid/data/20241014020000_0_VPFW60_370000.xml"/></entry>
<entry><title>b</title><id>urn:2</id><link href="https://example.invalid/x.xml"/><link href="https://example.invalid/y_VXSE53_z.xml"/></entry>
<entry><title>c</title><id> urn:3 </id></entry>
<entry><title>d</title></entry>
</feed>
""";

    /// <summary>golden の名前ごとに、Bun 版と同じ入力を作って読む</summary>
    static string Actual(string name)
    {
        if (name.StartsWith("jma/", StringComparison.Ordinal))
        {
            var file = name[4..];
            return Run(() => JmaXml.ParseJmaXml(Fixture(file), CodeOf(file)));
        }
        if (name.StartsWith("weather/", StringComparison.Ordinal))
        {
            var file = name[8..];
            return Run(() => JmaWeather.ParseWeatherXml(Fixture(file), CodeOf(file)));
        }
        return name switch
        {
            "typhoonprob" => Run(() => JmaWeather.ParseWeatherXml(Fixture("made-76_01_01_200630_VPTA50-4areas.xml"), "VPTA50")),
            "outlook-url" => Run(() => JmaWeather.ParseWeatherXml(Fixture("69_01_01_241031_VPFW60.xml"), "VPFW60", "https://example.invalid/data/20241014020000_0_VPFW60_370000.xml")),
            "longperiod-foreign-url" => Run(() => JmaXml.ParseJmaXml(UriElement().Replace(Fixture("78_01_01_240613_VXSE62.xml"), "<URI>https://example.com/x</URI>", 1), "VXSE62")),
            "warning-special" => Run(() => JmaWeather.ParseWeatherXml(RainWarning().Replace(Fixture("15_17_01_251222_VPWW55.xml"), "<Name>レベル５大雨特別警報</Name><Code>33</Code>"), "VPWW55")),
            "ash-cancel" => Run(() => JmaXml.ParseJmaXml(
                ReplaceFirst(RatherHeavyAsh().Replace(Fixture("66_01_02_210514_VFVO54.xml"), "<Name>多量の降灰</Name>$1<Code>73</Code>"), "<InfoType>発表</InfoType>", "<InfoType>取消</InfoType>"),
                "VFVO54")),
            "empty-report" => Run(() => JmaXml.ParseJmaXml(
                "<Report><Control><Status>通常</Status></Control><Head><ReportDateTime>2008-06-14T08:00:00+09:00</ReportDateTime></Head></Report>", "VXSE53")),
            "no-report" => Run(() => JmaXml.ParseJmaXml("<Feed/>", "VXSE53")),
            "no-time" => Run(() => JmaWeather.ParseWeatherXml("<Report><Head/></Report>", "VPOA50")),
            "text-shapes" => Run(() => JmaXml.ParseJmaXml(TextShapes, "VZSE40")),
            "feed/made-feed.xml" => FeedJson(JmaXml.ParseFeed(Fixture("made-feed.xml"))),
            "feed/inline" => FeedJson(JmaXml.ParseFeed(InlineFeed)),
            _ => throw new InvalidOperationException($"知らない golden {name}"),
        };
    }

    public static IEnumerable<object[]> GoldenNames => Golden.Names("jma");

    [TestMethod]
    [DynamicData(nameof(GoldenNames))]
    public void BunXML版と同じに読む(string name) => Golden.AssertSame("jma", name, Actual(name));

    [TestMethod]
    public void BunXMLの形_空白と文字のつなぎ方()
    {
        var doc = Jx.Parse("<R><a>  x  </a><b/><c k=\"1\">  </c><d>\n <e/>\n y\n</d><f x=\"l1\nl2\">t</f><g>a<![CDATA[<b>]]>&amp;c</g><h><i>1</i><i>2</i></h></R>");
        var r = Jmx.Child(doc, "R");
        Assert.AreEqual("  x  ", Jmx.Text(Jmx.Child(r, "a")));
        Assert.AreEqual("", Jmx.Text(Jmx.Child(r, "b")));
        Assert.IsTrue(Jmx.Child(r, "b")!.IsString);
        // 属性のある要素は空白だけの文字も持つ。子のある要素は空白だけの切れ目を外す
        Assert.AreEqual("  ", Jmx.Text(Jmx.Child(r, "c")));
        Assert.AreEqual("\n y\n", Jmx.Text(Jmx.Child(r, "d")));
        Assert.AreEqual("l1 l2", Jmx.Attr(Jmx.Child(r, "f"), "x"));
        Assert.AreEqual("a<b>&c", Jmx.Text(Jmx.Child(r, "g")));
        Assert.HasCount(2, Jmx.Children(Jmx.Child(r, "h"), "i"));
        Assert.AreEqual("2", Jmx.TextAt(Jmx.Children(Jmx.Child(r, "h"), "i")[1], "#text") ?? Jmx.Text(Jmx.Children(Jmx.Child(r, "h"), "i")[1]));
        // 全角の空白も JS の trim で落とす
        Assert.AreEqual("x", Jmx.TextAt(Jx.Parse("<R><a>\u3000x\u3000</a></R>"), "R/a"));
    }

    [TestMethod]
    public void 外部の実体は読まない()
    {
        var xml = "<!DOCTYPE R [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><R><a>&e;</a></R>";
        try
        {
            var a = Jmx.TextAt(Jx.Parse(xml), "R/a");
            Assert.IsNull(a);
        }
        catch (System.Xml.XmlException)
        {
            // 読めない電文として扱う
        }
    }

    [TestMethod]
    public void 震度と座標と数の部品()
    {
        Assert.AreEqual("6-", JmaXml.ReadIntensity("6-"));
        Assert.AreEqual("6-", JmaXml.ReadIntensity("震度６弱"));
        Assert.AreEqual("4", JmaXml.ReadIntensity("震度４"));
        Assert.AreEqual("5-?", JmaXml.ReadIntensity("震度５弱以上未入電"));
        Assert.IsNull(JmaXml.ReadIntensity("なし"));
        Assert.AreEqual((39d, 140.9, (double?)10), JmaXml.ReadCoordinate("+39.0+140.9-10000/"));
        Assert.AreEqual((-36.1, -72.6, (double?)null), JmaXml.ReadCoordinate("-36.1-072.6/"));
        Assert.AreEqual((35d, 135d, (double?)0), JmaXml.ReadCoordinate("+35.0+135.0+0/"));
        Assert.IsNull(JmaXml.ReadCoordinate(""));
        // 電文の数は空白だけなら値なしにし、0 にしない
        Assert.IsNull(Jmx.Num(" "));
        Assert.IsNull(Jmx.Num(""));
        Assert.IsNull(Jmx.Num(null));
        Assert.AreEqual(0d, Jmx.Num("0"));
        Assert.AreEqual(6.19, Jmx.Num("6.19"));
    }

    [TestMethod]
    public void 地震情報の種類と震度と震源()
    {
        var scale = Jma<QuakeItem>("32-35_01_01_100806_VXSE51.xml");
        Assert.AreEqual("20090811050711", scale.EventId);
        Assert.AreEqual("scale", scale.Report.Kind);
        Assert.AreEqual("6-", scale.Report.MaxInt);
        Assert.IsNull(scale.Report.Hypocenter);
        Assert.HasCount(37, scale.Report.Areas);

        var detail = Jma<QuakeItem>("32-35_06_04_240613_VXSE53.xml").Report;
        Assert.AreEqual("detail", detail.Kind);
        Assert.AreEqual(new Hypocenter { Name = "岩手県内陸南部", Lat = 39, Lon = 140.9, DepthKm = 10 }, detail.Hypocenter);
        Assert.AreEqual(new MaybeNull(7), detail.Magnitude);
        Assert.IsTrue(detail.Stations.Exists(s => s.Int == "5-?"));
        Assert.Contains("この地震による津波の心配はありません。", detail.Comments);

        Assert.AreEqual("training", Jma<QuakeItem>("32-35_01_03_240613_VXSE53.xml").Status);
        Assert.AreEqual("foreign", Jma<QuakeItem>("32-39_05_01_100831_VXSE53.xml").Report.Kind);
        var cancel = Jma<QuakeItem>("32-35_06_02_100915_VXSE52.xml").Report;
        Assert.AreEqual("取消", cancel.InfoType);
        Assert.AreEqual("update", Jma<QuakeItem>("32-35_03_02_240613_VXSE61.xml").Report.Kind);
    }

    [TestMethod]
    public void 津波は予報区と観測を読み沖合の観測には予報区が無い()
    {
        var t41 = Jma<TsunamiItem>("32-39_11_02_250206_VTSE41.xml").Report;
        var iwate = t41.Areas?.Find(a => a.Name == "岩手県");
        Assert.IsNotNull(iwate);
        Assert.AreEqual("major", iwate.Grade);
        Assert.AreEqual("巨大", iwate.MaxHeightText);
        Assert.AreSequenceEqual(["forecast", "major", "warning", "watch"], t41.Areas!.Select(a => a.Grade).Distinct().Order(StringComparer.Ordinal).ToList());
        var t52 = Jma<TsunamiItem>("61_11_01_250206_VTSE52.xml").Report;
        Assert.IsNull(t52.Areas);
        Assert.IsTrue(t52.Observations[0].Offshore);
        Assert.AreEqual("引き", t52.Observations[0].Initial);
    }

    [TestMethod]
    public void お知らせの本文と地震回数()
    {
        var nankai = Jma<AdvisoryItem>("74_01_01_200512_VYSE50.xml").Advisory;
        Assert.AreEqual("南海トラフ地震臨時情報（調査中）", nankai.Title);
        Assert.AreEqual("調査中", nankai.SerialName);
        Assert.Contains("評価検討会", nankai.Text);
        Assert.Contains("入電停止期間", Jma<AdvisoryItem>("42_01_01_100514_VZSE40.xml").Advisory.Text);
        var count = Jma<AdvisoryItem>("32-35_03_01_100514_VXSE60.xml").Advisory;
        Assert.IsNotNull(count.Counts);
        Assert.IsNotEmpty(count.Counts);
    }

    [TestMethod]
    public void 長周期地震動と電文の中のリンク()
    {
        var r = Jma<LongPeriodItem>("78_01_01_240613_VXSE62.xml").Report;
        Assert.AreEqual(1, r.Serial);
        Assert.AreEqual("3", r.MaxLg);
        Assert.AreEqual(4, r.Category);
        Assert.StartsWith("https://www.data.jma.go.jp/eew/data/ltpgm/", r.Url ?? "");
        var other = One<LongPeriodItem>(JmaXml.ParseJmaXml(UriElement().Replace(Fixture("78_01_01_240613_VXSE62.xml"), "<URI>https://example.com/x</URI>", 1), "VXSE62"));
        Assert.IsNull(other.Report.Url);
        Assert.Contains("VXSE62", JmaXml.WantedCodes);
    }

    [TestMethod]
    public void フィードは種別をリンクから取る()
    {
        var entries = JmaXml.ParseFeed(Fixture("made-feed.xml"));
        Assert.AreSequenceEqual(["VFSV50", "VXSE53", "VXSE52", "VXSE56"], entries.Select(e => e.Code).ToList());
        Assert.HasCount(3, entries.FindAll(e => JmaXml.WantedCodes.Contains(e.Code)));
    }

    [TestMethod]
    public void 火山の位置と警戒の段と降灰の範囲()
    {
        Assert.AreEqual((36.406, 138.523), JmaXml.ReadVolcanoCoordinate("+3624.38+13831.38+2568/"));
        Assert.AreEqual((36.4, 138.5), JmaXml.ReadVolcanoCoordinate("+36.4+138.5/"));
        Assert.IsNull(JmaXml.ReadVolcanoCoordinate(""));
        var poly = JmaXml.ReadAshPolygon("+31.59+130.64/+31.58+130.66/+31.57+130.64/");
        Assert.HasCount(4, poly);
        Assert.AreSequenceEqual(new[] { 130.64, 31.59 }, poly[0]);
        Assert.AreSequenceEqual(poly[0], poly[3]);
        Assert.IsEmpty(JmaXml.ReadAshPolygon("+31.59+130.64/+31.58+130.66/"));
        Assert.IsEmpty(JmaXml.ReadAshPolygon(null));
        var asama = Jma<VolcanoItem>("45_01_01_200522_VFVO50.xml");
        Assert.AreEqual(3, asama.Volcano.Volcanoes[0].Level);
        // 降灰予報でない火山の報には範囲を付けない
        Assert.IsNull(asama.Ash);
        Assert.IsNotNull(Jma<VolcanoItem>("66_01_02_210514_VFVO54.xml").Ash);
    }

    [TestMethod]
    public void 警報注意報は府県予報区ごとで解除は別に持つ()
    {
        var w = Warning("15_17_01_251222_VPWW55.xml", "VPWW55");
        Assert.AreEqual("VPWW55-320000", w.Id);
        Assert.AreEqual(new CodeName { Code = "320000", Name = "島根県" }, w.Office);
        Assert.HasCount(15, w.Areas);
        Assert.AreEqual(new WarningKind { Code = "03", Name = "レベル３大雨警報", Level = 3, Status = "継続" }, w.Areas[0].Kinds[0]);
        Assert.HasCount(1, w.Released);
        Assert.AreEqual("3252800", w.Released[0].Code);
        Assert.IsFalse(w.Areas.Exists(a => a.Code == "3252800"));
        Assert.AreEqual(4, Warnings.Top(Warning("15_16_01_241031_VPWW56.xml", "VPWW56")));
        Assert.IsTrue(Warning("15_16_07_250825_VPWW61.xml", "VPWW61").Areas.TrueForAll(a => a.Kinds.TrueForAll(k => k.Level == 2)));
    }

    [TestMethod]
    public void 気象の報の一連の情報と地域()
    {
        var rain = Info("18_03_01_190412_VPOA50.xml");
        Assert.AreEqual("rain-JPSP201903281834", rain.Series);
        Assert.AreSequenceEqual([new CodeName { Code = "016010", Name = "石狩地方" }, new CodeName { Code = "016030", Name = "後志地方" }], rain.Areas);
        Assert.AreEqual("線状降水帯発生", Info("82_01_01_260324_VPBS50.xml").KindName);
        // 記録雨だけの府県気象防災速報は記録的短時間大雨情報と二重なので取らない
        Assert.IsInstanceOfType<OtherItem>(JmaWeather.ParseWeatherXml(Fixture("82_01_02_250630_VPBS50.xml"), "VPBS50")[0]);
        var tornado = Info("19_08_03_250630_VPHW50.xml");
        Assert.AreEqual("tornado-110000", tornado.Series);
        Assert.AreEqual("2015-07-17T10:30:00+09:00", tornado.ValidUntil);
        var heat = Info("57_03_01_240401_VPFT50.xml");
        Assert.StartsWith("埼玉県では、今日（１１日）は", heat.Text ?? "");
        Assert.IsEmpty(heat.Areas);
        Assert.IsNull(heat.Stations);
    }

    [TestMethod]
    public void 洪水予報は段と観測所の水位と基準の水位()
    {
        var r = Info("16_09_01_260312_VXKOii.xml");
        Assert.AreEqual(3, r.Level);
        Assert.AreEqual("flood-890904000300", r.Series);
        Assert.AreEqual(0, Info("16_14_01_251222_VXKOii.xml").Level);
        var st = Info("16_14_01_251222_VXKOii.xml").Stations!;
        Assert.AreSequenceEqual(["上川沿", "置戸", "北見"], st.Select(s => s.Name).ToList());
        Assert.AreEqual(new RiverLevel { Time = "2025-11-02T14:50:00+09:00", Label = "現況", M = 6.19 }, st[0].Levels[0]);
        Assert.HasCount(5, st[0].Criteria);
        // 欠測は値が無い
        Assert.IsNull(r.Stations![0].Levels[6].M);
    }

    [TestMethod]
    public void 台風の実況と予報と確率()
    {
        var now = Info("10_04_07_170916_VPTW60.xml");
        Assert.AreEqual("typhoon-TC1725", now.Series);
        Assert.IsNotNull(now.Typhoon);
        Assert.AreEqual("TALIM", now.Typhoon.Name);
        Assert.AreEqual(965d, now.Typhoon.PressureHpa);
        Assert.IsEmpty(now.TyphoonForecasts!);
        var end = Info("10_04_08_170918_VPTW60.xml").Typhoon;
        Assert.IsNotNull(end);
        Assert.AreEqual("台風消滅（温帯低気圧化）", end.Remark);
        var fc = Info("10_04_03_170913_VPTW60.xml").TyphoonForecasts!;
        Assert.AreSequenceEqual([3, 6, 9, 12, 15, 18, 21, 24, 48, 72, 96, 120], fc.Select(f => f.Hours).ToList());
        Assert.IsNull(fc[11].StormWarning);
        var f96 = Info("10_03_01_171016_VPTW60.xml").TyphoonForecasts!.Find(f => f.Hours == 96);
        Assert.AreSequenceEqual([new CircleAxis { Direction = "南東", Km = 600 }, new CircleAxis { Direction = "北西", Km = 540 }], f96!.StormWarning!);

        var p = One<TyphoonProbItem>(JmaWeather.ParseWeatherXml(Fixture("made-76_01_01_200630_VPTA50-4areas.xml"), "VPTA50"));
        Assert.AreEqual("typhoon-TC2001", p.Probability.Series);
        Assert.AreSequenceEqual([24, 48, 72, 96, 120], p.Probability.DayHours);
        // どの時刻も 0% の地域は持たない
        Assert.AreSequenceEqual(["130011", "180022", "280011"], p.Probability.Areas.Keys.Order(StringComparer.Ordinal).ToList());
        Assert.AreEqual(29d, p.Probability.Areas["180022"].Steps.Max());
    }

    [TestMethod]
    public void 早期注意情報の府県予報区はフィードのファイル名から()
    {
        var o = One<OutlookItem>(JmaWeather.ParseWeatherXml(Fixture("69_01_01_241031_VPFW60.xml"), "VPFW60", "https://example.invalid/data/20241014020000_0_VPFW60_370000.xml"));
        Assert.AreEqual("VPFW60-370000", o.Outlook.Id);
        Assert.Contains("VPFD61", JmaWeather.WeatherSnapshotCodes);
        Assert.DoesNotContain("VPFD60", JmaWeather.WeatherCodes);
    }

    [TestMethod]
    public void 気象のフィードから取る種別()
    {
        foreach (var c in (string[])["VPWW55", "VPWW61", "VPOA50", "VXKO50", "VXKO89", "VPTW65", "VPZJ51", "VMCJ55", "VPAW51"])
            Assert.Contains(c, JmaWeather.WeatherCodes);
        foreach (var c in (string[])["VPWW53", "VPWW54", "VXWW50", "VPHW51", "VPNO50", "VPWS50", "VPZJ50", "VMCJ50"])
            Assert.DoesNotContain(c, JmaWeather.WeatherCodes);
    }

    [TestMethod]
    public void 状態をまるごと持つ種別は府県予報区ごとにいちばん新しいものだけ()
    {
        static FeedEntry E(string code, string name) => new(name, $"https://example.invalid/data/{name}", "", "", code);
        var kept = Sources.Jma.LatestSnapshots(
        [
            E("VPWW55", "20261114133106_0_VPWW55_471000.xml"),
            E("VPWW55", "20261114120000_0_VPWW55_471000.xml"),
            E("VPWW55", "20261114120000_0_VPWW55_320000.xml"),
            E("VPHW50", "20261114120000_0_VPHW50_110000.xml"),
            E("VPHW50", "20261114110000_0_VPHW50_110000.xml"),
        ], new HashSet<string> { "VPWW55" });
        Assert.AreSequenceEqual(
            ["20261114133106_0_VPWW55_471000.xml", "20261114120000_0_VPWW55_320000.xml", "20261114120000_0_VPHW50_110000.xml", "20261114110000_0_VPHW50_110000.xml"],
            kept.Select(e => e.Id).ToList());
    }
}
