using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>保存 (通知の判定は NotifyGoldenTests)</summary>
[TestClass]
public sealed partial class StoreTests
{
    /// <summary>一時ディレクトリの DB と、進められる時計</summary>
    sealed class Mem : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), $"sonae-store-{Guid.NewGuid():N}");
        readonly Database db;
        double t;
        public Store Store { get; }

        public Mem(string start = "2026-11-13T00:00:00.000Z")
        {
            t = Time.Parse(start);
            db = new Database(new Settings { DataDir = dir });
            Store = new Store(db, () => Time.Iso((long)t));
        }

        public void Advance(double ms) => t += ms;

        public void Dispose()
        {
            db.Dispose();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    static JsonObject Json(string path) => JsonNode.Parse(Golden.Fixture(path))!.AsObject();
    static JsonElement Element(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();

    /// <summary>JsonObject を写して、指定の値で上書きする ({ ...v, ...over })</summary>
    static JsonObject With(JsonObject v, params (string Key, JsonNode? Value)[] over)
    {
        var o = v.DeepClone().AsObject();
        foreach (var (k, x) in over) o[k] = x?.DeepClone();
        return o;
    }

    [GeneratedRegex(@"_([A-Z]{4}[0-9]{2})\.xml\z")]
    private static partial Regex CodePattern();

    static Incoming Jma(string file)
    {
        var body = Golden.Fixture($"jma/{file}");
        var code = CodePattern().Match(file).Groups[1].Value;
        return new Incoming { Source = "jma", Key = file, Code = code, Body = body, Items = JmaXml.ParseJmaXml(body, code) };
    }

    static Incoming P2p(JsonObject value, string id) => new()
    {
        Source = "p2p",
        Key = id,
        Code = value["code"]!.ToJsonString(),
        Body = value.ToJsonString(),
        Items = P2pJson.Parse(Element(value)),
    };

    static Incoming Wolfx(JsonObject value)
    {
        var m = WolfxJson.Parse(Element(value));
        Assert.AreEqual("eew", m.Type);
        Assert.IsNotNull(m.Report);
        return new Incoming { Source = "wolfx", Key = m.Key!, Code = "jma_eew", Items = [new EewItem(m.Report)] };
    }

    static T Data<T>(SonaeEvent? e)
    {
        Assert.IsNotNull(e, "イベントが返っていません");
        var v = Model.Json.Read<T>(e.Data);
        Assert.IsNotNull(v);
        return v;
    }

    static T First<T>(List<SonaeEvent> events) => Data<T>(events.FirstOrDefault());

    static T NN<T>(T? v) where T : class
    {
        Assert.IsNotNull(v);
        return v;
    }

    static double? Mag(Quake q)
    {
        Assert.IsNotNull(q.Magnitude);
        return q.Magnitude.Value.Value;
    }

    // --- 緊急地震速報 ---

    static readonly JsonObject Forecast = Json("wolfx/made-forecast.json");
    static readonly JsonObject Warning = Json("wolfx/made-warning.json");
    static readonly JsonObject P2pWarning = With(Json("p2p/spec-556.json"), ("id", "p2p-1"));
    static JsonObject P2pWarning2() => With(P2pWarning, ("issue", With(P2pWarning["issue"]!.AsObject(), ("serial", "2"))));

    [TestMethod]
    public void 報数が大きいものだけを採りP2Pの警報は報数に関わらず情報源を足す()
    {
        using var m = new Mem();
        Assert.HasCount(1, m.Store.Ingest(Wolfx(Forecast)));
        var w = First<Eew>(m.Store.Ingest(Wolfx(Warning)));
        Assert.AreEqual("warning", w.Kind);
        Assert.AreEqual(2, w.Serial);
        // P2P の警報の報数は数え方が違うので比べず、情報源に足す
        var both = First<Eew>(m.Store.Ingest(P2p(P2pWarning, "p2p-1")));
        Assert.AreEqual(2, both.Serial);
        Assert.IsEmpty(m.Store.Ingest(P2p(P2pWarning2(), "p2p-2")));
        Assert.AreSequenceEqual(new[] { "wolfx", "p2p" }, both.Sources);
        Assert.AreSequenceEqual(new[] { "上川地方北部" }, both.WarnAreas);
    }

    [TestMethod]
    public void Wolfxの警報が先に地域を持ち同じ地域のP2Pが後から来ても地域は変わらない()
    {
        using var m = new Mem();
        var w = First<Eew>(m.Store.Ingest(Wolfx(Warning)));
        Assert.AreSequenceEqual(new[] { "上川地方北部" }, w.WarnAreas);
        var both = First<Eew>(m.Store.Ingest(P2p(P2pWarning2(), "p2p-2")));
        Assert.AreSequenceEqual(new[] { "wolfx", "p2p" }, both.Sources);
        Assert.AreSequenceEqual(w.WarnAreas, both.WarnAreas);
        Assert.AreEqual(w.Kind, both.Kind);
    }

    [TestMethod]
    public void 同じ電文を二度受けても一度だけ()
    {
        using var m = new Mem();
        m.Store.Ingest(Wolfx(Warning));
        Assert.IsEmpty(m.Store.Ingest(Wolfx(Warning)));
    }

    [TestMethod]
    public void 報数の逆転は後のものを捨てる()
    {
        using var m = new Mem();
        m.Store.Ingest(Wolfx(Warning));
        Assert.IsEmpty(m.Store.Ingest(Wolfx(Forecast)));
        Assert.AreEqual(2, NN(m.Store.Eew("20220811005302")).Serial);
    }

    [TestMethod]
    public void 一度出た警報は予報として来た続報でも警報のまま()
    {
        using var m = new Mem();
        m.Store.Ingest(Wolfx(Warning));
        m.Store.Ingest(Wolfx(With(Forecast, ("Serial", 3))));
        Assert.AreEqual("warning", NN(m.Store.Eew("20220811005302")).Kind);
        Assert.AreEqual(3, NN(m.Store.Eew("20220811005302")).Serial);
    }

    [TestMethod]
    public void 取消を受けたらその地震の速報はそこで終わり()
    {
        using var m = new Mem();
        m.Store.Ingest(Wolfx(Warning));
        var c = First<Eew>(m.Store.Ingest(Wolfx(With(Warning, ("Serial", 3), ("isCancel", true)))));
        Assert.IsTrue(c.Cancelled);
        Assert.IsEmpty(m.Store.Ingest(Wolfx(With(Warning, ("Serial", 4)))));
    }

    [TestMethod]
    public void 訓練が本番と同じ地震識別番号で来ても混ぜない()
    {
        using var m = new Mem();
        m.Store.Ingest(Wolfx(Forecast));
        m.Store.Ingest(Wolfx(With(Warning, ("Serial", 5), ("isTraining", true))));
        Assert.AreEqual("forecast", NN(m.Store.Eew("20220811005302")).Kind);
        Assert.AreEqual(5, NN(m.Store.Eew("20220811005302", "training")).Serial);
    }

    [TestMethod]
    public void 訓練は保存するが一覧には既定で出さない()
    {
        using var m = new Mem();
        m.Store.Ingest(Wolfx(With(Warning, ("isTraining", true))));
        Assert.IsEmpty(m.Store.Eews());
        Assert.HasCount(1, m.Store.Eews(20, true));
    }

    // --- 地震情報 ---

    [TestMethod]
    public void 震度速報に同じ地震識別番号の震源要素更新を重ねる()
    {
        using var m = new Mem();
        m.Store.Ingest(Jma("32-35_01_01_100806_VXSE51.xml"));
        var q = First<Quake>(m.Store.Ingest(Jma("32-35_03_02_240613_VXSE61.xml")));
        Assert.AreEqual("20090811050711", q.Id);
        Assert.AreEqual("6-", q.MaxInt);
        Assert.AreEqual("駿河湾", NN(q.Hypocenter).Name);
        Assert.AreEqual(6.5, Mag(q));
        Assert.HasCount(2, q.Reports);
    }

    [TestMethod]
    public void 取消は一連の情報だけを取り消し全部消えたら地震ごと取消()
    {
        using var m = new Mem();
        m.Store.Ingest(Jma("32-35_06_01_240613_VXSE52.xml"));
        m.Store.Ingest(Jma("32-35_06_04_240613_VXSE53.xml"));
        var a = First<Quake>(m.Store.Ingest(Jma("32-35_06_02_100915_VXSE52.xml")));
        Assert.IsFalse(a.Cancelled);
        Assert.AreEqual("6+", a.MaxInt);
        var b = First<Quake>(m.Store.Ingest(Jma("32-35_06_06_100915_VXSE53.xml")));
        Assert.IsTrue(b.Cancelled);
    }

    /// <summary>岩手・宮城内陸地震の P2P の 551 (仕様書の例を、気象庁のサンプル電文の地震に書き換えたもの)</summary>
    static Incoming P2pIwate()
    {
        var v = Json("p2p/spec-551.json");
        v["issue"] = new JsonObject { ["source"] = "気象庁", ["time"] = "2008/06/14 08:50:00", ["type"] = "ScaleAndDestination", ["correct"] = "None" };
        v["earthquake"] = With(v["earthquake"]!.AsObject(),
            ("time", "2008/06/14 08:43:00"),
            ("hypocenter", new JsonObject { ["name"] = "岩手県内陸南部", ["latitude"] = 39.1, ["longitude"] = 140.9, ["depth"] = 10, ["magnitude"] = 6.9 }),
            ("maxScale", 60));
        return P2p(v, "p2p-q");
    }

    /// <summary>P2P の 551 の震度速報 (震源は無い。名前は空、深さ・M は -1)</summary>
    static Incoming P2pScaleOnly()
    {
        var v = Json("p2p/spec-551.json");
        v["issue"] = new JsonObject { ["source"] = "気象庁", ["time"] = "2008/06/14 08:45:00", ["type"] = "ScalePrompt", ["correct"] = "None" };
        v["earthquake"] = With(v["earthquake"]!.AsObject(),
            ("time", "2008/06/14 08:43:00"),
            ("hypocenter", new JsonObject { ["name"] = "", ["latitude"] = -200, ["longitude"] = -200, ["depth"] = -1, ["magnitude"] = -1 }),
            ("maxScale", 60));
        v["points"] = new JsonArray(new JsonObject { ["addr"] = "岩手県内陸南部", ["isArea"] = true, ["pref"] = "岩手県", ["scale"] = 60 });
        return P2p(v, "p2p-scale");
    }

    /// <summary>Wolfx の地震情報の一覧のうち岩手・宮城内陸地震の行 (古い順に返る並びの最後)</summary>
    static Incoming WolfxIwate(string magnitude = "7.0", string receivedAt = "2008-06-14T08:52:00+09:00")
    {
        var v = Json("wolfx/made-eqlist.json");
        v["No1"] = With(v["No1"]!.AsObject(), ("magnitude", magnitude));
        var row = WolfxJson.ParseEqlist(Element(v), receivedAt).LastOrDefault();
        Assert.IsNotNull(row, "行が無い");
        return new Incoming { Source = "wolfx", Key = row.Key, Code = "jma_eqlist", Items = [row.Item] };
    }

    static Incoming QuakeXml() => Jma("32-35_06_04_240613_VXSE53.xml");

    [TestMethod]
    public void P2Pで先に受けたら仮に出しXMLが来たら置き換える()
    {
        using var m = new Mem();
        var first = First<Quake>(m.Store.Ingest(P2pIwate()));
        Assert.IsTrue(first.Provisional);
        Assert.AreEqual(6.9, Mag(first));
        var q = First<Quake>(m.Store.Ingest(QuakeXml()));
        Assert.AreEqual(first.Id, q.Id);
        Assert.AreEqual("20080614084350", q.EventId);
        Assert.IsFalse(q.Provisional);
        Assert.AreEqual(7, Mag(q));
        Assert.AreSequenceEqual(new[] { "p2p", "jma" }, q.Sources);
        Assert.HasCount(1, m.Store.Quakes());
    }

    public static IEnumerable<object[]> Orders =>
    [
        ["wolfx,p2p,xml"], ["wolfx,xml,p2p"], ["p2p,wolfx,xml"], ["p2p,xml,wolfx"], ["xml,wolfx,p2p"], ["xml,p2p,wolfx"],
    ];

    static Incoming Step(string s) => s switch
    {
        "wolfx" => WolfxIwate(),
        "p2p" => P2pIwate(),
        "scale" => P2pScaleOnly(),
        _ => QuakeXml(),
    };

    [TestMethod]
    [DynamicData(nameof(Orders))]
    public void Wolfxの一覧とP2PとXMLはどの順でも1つの地震にまとめXMLが来たらXMLの姿(string order)
    {
        using var m = new Mem();
        var events = order.Split(',').SelectMany(s => m.Store.Ingest(Step(s))).ToList();
        var quakes = m.Store.Quakes();
        Assert.HasCount(1, quakes);
        var q = quakes[0];
        Assert.AreSequenceEqual(new[] { q.Id }, events.Select(e => Data<Quake>(e).Id).Distinct().ToArray());
        Assert.AreEqual("20080614084350", q.EventId);
        Assert.IsFalse(q.Provisional);
        Assert.AreEqual(7, Mag(q));
        Assert.IsNotEmpty(q.Areas);
        Assert.AreSequenceEqual(new[] { "jma", "p2p", "wolfx" }, q.Sources.Order(StringComparer.Ordinal).ToArray());
    }

    [TestMethod]
    public void Wolfxだけなら仮の姿を出しP2Pが来たらP2PをXMLが来たらXMLを正とする()
    {
        using var m = new Mem();
        var a = First<Quake>(m.Store.Ingest(WolfxIwate("7.0")));
        Assert.AreEqual("20080614084350", a.Id);
        Assert.IsTrue(a.Provisional);
        Assert.AreEqual(7, Mag(a));
        Assert.AreEqual("6+", a.MaxInt);
        Assert.AreEqual("岩手県内陸南部", NN(a.Hypocenter).Name);
        Assert.AreSequenceEqual(new[] { "wolfx" }, a.Sources);
        var b = First<Quake>(m.Store.Ingest(P2pIwate()));
        Assert.IsTrue(b.Provisional);
        Assert.AreEqual(6.9, Mag(b));
        // P2P があるうちは、Wolfx の続報で姿を変えない
        const string later = "2008-06-14T08:54:00+09:00";
        Assert.AreEqual(6.9, Mag(First<Quake>(m.Store.Ingest(WolfxIwate("7.1", later)))));
        var d = First<Quake>(m.Store.Ingest(QuakeXml()));
        Assert.IsFalse(d.Provisional);
        Assert.AreEqual(7, Mag(d));
        // 中身の同じ一覧の行をもう一度受けても、何も変わらない
        Assert.IsEmpty(m.Store.Ingest(WolfxIwate("7.1", later)));
        Assert.HasCount(1, m.Store.Quakes());
    }

    [TestMethod]
    [DataRow("scale,wolfx,xml")]
    [DataRow("wolfx,scale,xml")]
    public void P2Pが震度速報だけなら震源とMと深さだけをWolfxから補い出典に残す(string order)
    {
        using var m = new Mem();
        var steps = order.Split(',');
        foreach (var s in steps[..2]) m.Store.Ingest(Step(s));
        var quakes = m.Store.Quakes();
        Assert.HasCount(1, quakes);
        var q = quakes[0];
        Assert.IsTrue(q.Provisional);
        Assert.AreEqual("岩手県内陸南部", NN(q.Hypocenter).Name);
        Assert.AreEqual(10, NN(q.Hypocenter).DepthKm);
        Assert.AreEqual(7, Mag(q));
        Assert.AreEqual("wolfx", q.HypocenterSource);
        // 震度は P2P のまま (Wolfx には地域ごとの震度が無い)
        Assert.AreEqual("6+", q.MaxInt);
        Assert.AreSequenceEqual(new[] { new AreaIntensity { Name = "岩手県内陸南部", Pref = "岩手県", Int = "6+" } }, q.Areas);
        // XML が来たら XML だけの姿になり、補った印は消える
        m.Store.Ingest(Step(steps[2]));
        var done = m.Store.Quakes();
        Assert.HasCount(1, done);
        Assert.IsFalse(done[0].Provisional);
        Assert.IsNull(done[0].HypocenterSource);
    }

    [TestMethod]
    public void P2Pに震源があればWolfxの震源は使わない()
    {
        using var m = new Mem();
        m.Store.Ingest(WolfxIwate("7.1"));
        m.Store.Ingest(P2pIwate());
        var q = m.Store.Quakes()[0];
        Assert.AreEqual(6.9, Mag(q));
        Assert.IsNull(q.HypocenterSource);
    }

    [TestMethod]
    public void 訓練の電文は別の地震として持ち一覧には出さない()
    {
        using var m = new Mem();
        m.Store.Ingest(Jma("32-35_01_03_240613_VXSE53.xml"));
        Assert.IsEmpty(m.Store.Quakes());
        Assert.AreSequenceEqual(new[] { "training" }, m.Store.Db.Use(c => Sql.Texts(c, "SELECT status FROM quakes")));
    }

    // --- 津波 ---

    [TestMethod]
    public void VTSE41は予報区をまるごと置き換えVTSE52は沖合の観測を足す()
    {
        using var m = new Mem();
        var t1 = First<Tsunami>(m.Store.Ingest(Jma("32-39_11_02_250206_VTSE41.xml")));
        Assert.IsFalse(t1.Ended);
        Assert.Contains(x => x.Grade == "major", t1.Areas);
        var t2 = First<Tsunami>(m.Store.Ingest(Jma("61_11_01_250206_VTSE52.xml")));
        Assert.IsTrue(t2.Observations.All(o => o.Offshore));
        Assert.AreSequenceEqual(t1.Areas, t2.Areas);
        var t3 = First<Tsunami>(m.Store.Ingest(Jma("32-39_11_13_250206_VTSE41.xml")));
        Assert.AreEqual(t1.Id, t3.Id);
        Assert.IsTrue(t3.Areas.All(x => x.Grade == "forecast"));
        Assert.IsFalse(t3.Ended);
    }

    static Incoming P2pTsunami(string time, string key) =>
        P2p(With(Json("p2p/spec-552.json"), ("issue", new JsonObject { ["source"] = "気象庁", ["time"] = time, ["type"] = "Focus" })), key);

    [TestMethod]
    public void P2Pで先に受けた津波にXMLを重ねXMLの後のP2Pは捨てる()
    {
        using var m = new Mem();
        var a = First<Tsunami>(m.Store.Ingest(P2pTsunami("2011/03/11 14:49:30", "p2p-t1")));
        Assert.IsTrue(a.Provisional);
        var b = First<Tsunami>(m.Store.Ingest(Jma("32-39_11_02_250206_VTSE41.xml")));
        Assert.AreEqual(a.Id, b.Id);
        Assert.IsFalse(b.Provisional);
        Assert.IsEmpty(m.Store.Ingest(P2pTsunami("2011/03/11 15:00:00", "p2p-t2")));
    }

    static Incoming WolfxTsunami(params (string Key, JsonNode? Value)[] over)
    {
        var t = WolfxJson.ParseTsunami(Element(With(Json("wolfx/made-tsunami.json"), over))).FirstOrDefault();
        Assert.IsNotNull(t, "津波が無い");
        return new Incoming { Source = "wolfx", Key = t.Key, Code = "jma_tsunami", Items = [t.Item] };
    }

    static JsonObject TsunamiReport(string id, string time) =>
        With(Json("wolfx/made-tsunami.json")["report"]!.AsObject(), ("id", id), ("time", time));

    static JsonArray IwateForecast() => [new JsonObject { ["code"] = "210", ["name"] = "岩手県", ["level"] = "forecast", ["kind"] = "71" }];

    [TestMethod]
    public void Wolfxの津波が先なら速報として出しXMLが来たら置き換えXMLの後のWolfxは捨てる()
    {
        using var m = new Mem();
        var t1 = First<Tsunami>(m.Store.Ingest(WolfxTsunami()));
        Assert.AreEqual("20110311144640", t1.Id);
        Assert.IsTrue(t1.Provisional);
        Assert.AreSequenceEqual(new[] { "wolfx" }, t1.Sources);
        Assert.IsFalse(t1.Ended);
        Assert.Contains(x => x.Grade == "major", t1.Areas);
        var b = First<Tsunami>(m.Store.Ingest(Jma("32-39_11_02_250206_VTSE41.xml")));
        Assert.AreEqual(t1.Id, b.Id);
        Assert.IsFalse(b.Provisional);
        Assert.AreSequenceEqual(new[] { "wolfx", "jma" }, b.Sources);
        Assert.IsEmpty(m.Store.Ingest(WolfxTsunami(("report", TsunamiReport("later", "2011-03-11T06:00:00.000Z")))));
    }

    /// <summary>P2P につながらない間も、Wolfx と気象庁の XML で動き続ける (docs/design.md の 2.1)</summary>
    [TestMethod]
    public void P2Pが無くても地震の一覧と津波と地域ごとの震度は欠けない()
    {
        (Quake Early, Quake Quake, Tsunami Forecast, Tsunami Tsunami) Run(bool p2p)
        {
            using var m = new Mem();
            m.Store.Ingest(WolfxIwate());
            if (p2p) m.Store.Ingest(P2pIwate());
            var early = m.Store.Quakes().Single();
            m.Store.Ingest(QuakeXml());
            var quake = m.Store.Quakes().Single();
            var first = First<Tsunami>(m.Store.Ingest(WolfxTsunami()));
            if (p2p) m.Store.Ingest(P2pTsunami("2011/03/11 14:49:30", "p2p-t1"));
            var tsunami = First<Tsunami>(m.Store.Ingest(Jma("32-39_11_02_250206_VTSE41.xml")));
            return (early, quake, first, tsunami);
        }
        var a = Run(false);
        // XML が届くまでは、Wolfx の震源と最大震度・津波の予報区を出す
        Assert.AreEqual("岩手県内陸南部", NN(a.Early.Hypocenter).Name);
        Assert.AreEqual("6+", a.Early.MaxInt);
        Assert.IsNotEmpty(a.Forecast.Areas);
        Assert.IsNotEmpty(a.Quake.Areas);
        // 届いた後は、P2P も受けたときと、出典と P2P の報のほかは同じ
        var b = Run(true);
        static string Rest(Quake q) => Model.Json.Write(q with { Sources = [], Reports = [.. q.Reports.Where(r => r.Source != "p2p")] });
        Assert.AreEqual(Rest(b.Quake), Rest(a.Quake));
        Assert.AreEqual(Model.Json.Write(b.Tsunami with { Sources = [] }), Model.Json.Write(a.Tsunami with { Sources = [] }));
        // 震度速報は、XML だけで地域ごとの震度が出る
        using var scale = new Mem();
        Assert.IsNotEmpty(First<Quake>(scale.Store.Ingest(Jma("32-35_01_01_100806_VXSE51.xml"))).Areas);
    }

    [TestMethod]
    public void Wolfxの津波の同じ報の送り直しは採らず新しい報は採る()
    {
        using var m = new Mem();
        m.Store.Ingest(WolfxTsunami());
        // 同じ報で予報区が変わって見えても、同じ時刻の報は採らない
        Assert.IsEmpty(m.Store.Ingest(WolfxTsunami(("areas", IwateForecast()))));
        var n = First<Tsunami>(m.Store.Ingest(WolfxTsunami(("report", TsunamiReport("newer", "2011-03-11T06:00:00.000Z")), ("areas", IwateForecast()))));
        Assert.HasCount(1, n.Areas);
        Assert.IsTrue(n.Provisional);
    }

    [TestMethod]
    public void 同じ時刻ならP2PはWolfxの上に重ねWolfxはP2Pの上に重ねない()
    {
        using (var first = new Mem())
        {
            first.Store.Ingest(WolfxTsunami());
            var b = First<Tsunami>(first.Store.Ingest(P2pTsunami("2011/03/11 14:49:00", "p2p-w1")));
            Assert.AreSequenceEqual(new[] { "wolfx", "p2p" }, b.Sources);
            Assert.IsTrue(b.Provisional);
        }
        using var second = new Mem();
        second.Store.Ingest(P2pTsunami("2011/03/11 14:49:00", "p2p-w2"));
        Assert.IsEmpty(second.Store.Ingest(WolfxTsunami()));
    }

    [TestMethod]
    public void P2Pだけの津波を結ぶのは2日以内で日本時間の書き方の時刻でも時刻で比べる()
    {
        using var m = new Mem();
        // 3/11 03:00 (日本時間) は、3/13 06:00 (日本時間) から見ると 2 日と 3 時間前。字のままだと窓に入ってしまう
        var a = First<Tsunami>(m.Store.Ingest(P2pTsunami("2011/03/11 03:00:00", "p2p-t1")));
        var b = First<Tsunami>(m.Store.Ingest(P2pTsunami("2011/03/13 06:00:00", "p2p-t2")));
        Assert.AreNotEqual(a.Id, b.Id);
        // 2 日以内なら結ぶ
        var c = First<Tsunami>(m.Store.Ingest(P2pTsunami("2011/03/13 07:00:00", "p2p-t3")));
        Assert.AreEqual(b.Id, c.Id);
    }

    [TestMethod]
    public void P2PだけのP2P津波はnormalで番号の無い訓練の津波はidで分ける()
    {
        using var m = new Mem();
        var a = First<Tsunami>(m.Store.Ingest(P2pTsunami("2011/03/11 14:49:30", "p2p-t1")));
        Assert.AreEqual("normal", a.Status);
        Assert.AreEqual("p2p-20110311144930", a.Id);
        // 地震識別番号の無い訓練の津波 (いまは P2P から来ないが、来たら本番と混ぜない)
        var items = P2pTsunami("2011/03/11 15:49:30", "x").Items
            .Select(i => i is TsunamiItem t ? new TsunamiItem(t.Report with { Status = "training" }) : i).ToList();
        var b = First<Tsunami>(m.Store.Ingest(new Incoming { Source = "p2p", Key = "p2p-t2", Code = "552", Body = "{}", Items = items }));
        Assert.AreEqual("p2p-20110311154930-training", b.Id);
        Assert.AreSequenceEqual(new[] { a.Id }, m.Store.Tsunamis().Select(t => t.Id).ToArray());
    }

    [TestMethod]
    public void 津波の取消()
    {
        using var m = new Mem();
        Assert.IsTrue(First<Tsunami>(m.Store.Ingest(Jma("38-39_03_01_210805_VTSE41.xml"))).Cancelled);
    }

    // --- お知らせ ---

    [TestMethod]
    public void お知らせは種別ごとに並ぶ()
    {
        using var m = new Mem();
        m.Store.Ingest(Jma("74_01_01_200512_VYSE50.xml"));
        m.Store.Ingest(Jma("42_01_01_100514_VZSE40.xml"));
        Assert.AreSequenceEqual(new[] { "VYSE50", "VZSE40" }, m.Store.Advisories().Select(a => a.Code).Order(StringComparer.Ordinal).ToArray());
    }

    static List<Incoming> Special() =>
        [.. WolfxJson.ParseSpecialEq(Element(Json("wolfx/made-special-eq.json")))
            .Select(k => new Incoming { Source = "wolfx", Key = k.Key, Code = "jma_special_eq", Items = [k.Item] })];

    [TestMethod]
    public void 臨時情報はWolfxが先ならWolfxの報を出し気象庁XMLの同じ報が来たら置き換える()
    {
        using var m = new Mem();
        var vyse50 = Special()[0];
        var a = First<Advisory>(m.Store.Ingest(vyse50));
        Assert.AreEqual("VYSE50-20200512162000", a.Id);
        Assert.AreEqual("wolfx", a.Source);
        Assert.AreEqual("調査中", a.SerialName);
        Assert.AreEqual("", a.Headline);
        var b = First<Advisory>(m.Store.Ingest(Jma("74_01_01_200512_VYSE50.xml")));
        Assert.IsNull(b.Source);
        Assert.Contains("調査を開始しました", b.Headline);
        Assert.HasCount(1, m.Store.Advisories());
        // XML の後に Wolfx の同じ報が来ても置き換えない
        Assert.IsEmpty(m.Store.Ingest(vyse50 with { Key = "again" }));
    }

    [TestMethod]
    public void 気象庁XMLが先ならWolfxの同じ臨時情報は捨てる()
    {
        using var m = new Mem();
        m.Store.Ingest(Jma("74_01_01_200512_VYSE50.xml"));
        Assert.IsEmpty(m.Store.Ingest(Special()[0]));
        Assert.IsNull(m.Store.Advisories()[0].Source);
    }

    [TestMethod]
    public void 定例の解説VYSE52も一覧に出す()
    {
        using var m = new Mem();
        Assert.AreEqual("VYSE52", First<Advisory>(m.Store.Ingest(Special()[1])).Code);
    }

    // --- イベント・原文 ---

    [TestMethod]
    public void eventsは通し番号でLastEventIDより後を古い順に返す()
    {
        using var m = new Mem();
        m.Store.Ingest(Jma("32-35_01_01_100806_VXSE51.xml"));
        m.Store.Ingest(Jma("32-35_03_02_240613_VXSE61.xml"));
        m.Store.Ingest(Jma("74_01_01_200512_VYSE50.xml"));
        Assert.AreEqual(3, m.Store.LastSeq());
        Assert.AreSequenceEqual(new[] { "2:quake", "3:advisory" }, m.Store.EventsAfter(1).Select(e => $"{e.Seq}:{e.Type}").ToArray());
    }

    [TestMethod]
    public void 古い原文は捨てるが鍵は残して取り直さない()
    {
        using var m = new Mem();
        m.Store.Ingest(Jma("32-35_01_01_100806_VXSE51.xml"));
        m.Advance(31d * 24 * 60 * 60 * 1000);
        Assert.AreEqual(1, m.Store.Prune());
        Assert.IsTrue(m.Store.Seen("jma", "32-35_01_01_100806_VXSE51.xml"));
    }

    // --- 長周期地震動 ---

    static Incoming Lp(string body, string key) =>
        new() { Source = "jma", Key = key, Code = "VXSE62", Body = body, Items = JmaXml.ParseJmaXml(body, "VXSE62") };

    static string ReplaceFirst(string s, string from, string to)
    {
        var i = s.IndexOf(from, StringComparison.Ordinal);
        return i < 0 ? s : string.Concat(s.AsSpan(0, i), to, s.AsSpan(i + from.Length));
    }

    [GeneratedRegex(@"<Body[\s\S]*</Body>")]
    private static partial Regex BodyElement();

    [TestMethod]
    public void 長周期地震動は地震識別番号で持ち新しい報で置き換え古い報は捨て取消は中身を残して印を付ける()
    {
        using var m = new Mem();
        var xml = Golden.Fixture("jma/78_01_01_240613_VXSE62.xml");
        var first = m.Store.Ingest(Lp(xml, "a"));
        Assert.AreEqual("longperiod", NN(first.FirstOrDefault()).Type);
        Assert.AreEqual("20201121023300", First<LongPeriod>(first).Id);

        var later = ReplaceFirst(ReplaceFirst(xml, "<ReportDateTime>2020-11-21T02:33:10+09:00", "<ReportDateTime>2020-11-21T02:43:10+09:00"),
            "<Serial>1</Serial>", "<Serial>2</Serial>");
        Assert.AreEqual(2, First<LongPeriod>(m.Store.Ingest(Lp(later, "b"))).Serial);
        // 後から届いた古い報 (第 1 報) は捨てる
        Assert.IsEmpty(m.Store.Ingest(Lp(xml, "c")));

        var cancel = BodyElement().Replace(
            ReplaceFirst(ReplaceFirst(later, "<ReportDateTime>2020-11-21T02:43:10+09:00", "<ReportDateTime>2020-11-21T02:53:10+09:00"),
                "<InfoType>発表</InfoType>", "<InfoType>取消</InfoType>"), "<Body></Body>", 1);
        var lp = First<LongPeriod>(m.Store.Ingest(Lp(cancel, "d")));
        Assert.IsTrue(lp.Cancelled);
        Assert.AreEqual("3", lp.MaxLg);
        Assert.HasCount(1, m.Store.LongPeriods());
        Assert.IsTrue(NN(m.Store.LongPeriod("20201121023300")).Cancelled);
    }

    [TestMethod]
    public void 長周期地震動は地震識別番号と状態で引く()
    {
        using var m = new Mem();
        m.Store.Ingest(Jma("78_01_01_240613_VXSE62.xml"));
        Assert.AreEqual("3", NN(m.Store.LongPeriodOf("20201121023300", "normal")).MaxLg);
        Assert.IsNull(m.Store.LongPeriodOf("20201121023300", "training"));
    }
}
