using Sonae.Model;

namespace Sonae.Tests;

/// <summary>画面の字の書き方とモデルの関数 (Format.cs。src/lib/model.ts・format.ts・view.ts のうちサーバーも使うもの)</summary>
[TestClass]
public sealed class FormatTests
{
    [TestMethod]
    public void 震度は5弱と字で書く()
    {
        Assert.AreEqual("5弱", Intensity.Label("5-"));
        Assert.AreEqual("6強", Intensity.Label("6+"));
        Assert.AreEqual("5弱以上未入電", Intensity.Label("5-?"));
        Assert.AreEqual("7", Intensity.Label("7"));
    }

    [TestMethod]
    public void 未入電は5弱と同じ順位に数える()
    {
        Assert.AreEqual(Intensity.Rank("5-"), Intensity.Rank(Intensity.Unreceived));
        Assert.IsGreaterThan(Intensity.Rank("4"), Intensity.Rank("5-"));
        Assert.IsTrue(Intensity.Is("6+"));
        Assert.IsFalse(Intensity.Is("5-?"));
        Assert.IsFalse(Intensity.Is(null));
    }

    [TestMethod]
    public void 警報注意報の段はコードの番台で決まる()
    {
        // 30 番台は特別警報、40 番台は危険警報、01〜09 は警報、10〜29 は注意報、00 は解除
        Assert.AreEqual(5, Warnings.Level("33"));
        Assert.AreEqual(4, Warnings.Level("45"));
        Assert.AreEqual(3, Warnings.Level("03"));
        Assert.AreEqual(2, Warnings.Level("10"));
        Assert.AreEqual(2, Warnings.Level("29"));
        Assert.AreEqual(0, Warnings.Level("00"));
        Assert.AreEqual(0, Warnings.Level("50"));
        Assert.AreEqual(0, Warnings.Level(null));
        Assert.AreEqual(0, Warnings.Level(""));
        Assert.AreEqual(0, Warnings.Level("1.5"));
        Assert.AreEqual(0, Warnings.Level("x"));
    }

    [TestMethod]
    public void 指定河川洪水予報の段()
    {
        Assert.AreEqual(5, Warnings.FloodLevel("51"));
        Assert.AreEqual(4, Warnings.FloodLevel("42"));
        Assert.AreEqual(3, Warnings.FloodLevel("31"));
        Assert.AreEqual(2, Warnings.FloodLevel("21"));
        Assert.AreEqual(0, Warnings.FloodLevel("10"));
        Assert.AreEqual(0, Warnings.FloodLevel(null));
    }

    [TestMethod]
    public void 噴火警報の種類のコードから警戒の段()
    {
        Assert.AreEqual(1, Volcanoes.Level("11"));
        Assert.AreEqual(3, Volcanoes.Level("36"));
        Assert.AreEqual(5, Volcanoes.Level("25"));
        Assert.IsNull(Volcanoes.Level("99"));
        Assert.IsNull(Volcanoes.Level(null));
        Assert.IsTrue(Volcanoes.IsHeavyAsh(new VolcanoAsh { Name = "x", Code = "73", Cities = [], CityCodes = [] }));
        Assert.IsTrue(Volcanoes.IsHeavyAsh(new VolcanoAsh { Name = "多量の降灰", Cities = [], CityCodes = [] }));
        Assert.IsFalse(Volcanoes.IsHeavyAsh(new VolcanoAsh { Name = "やや多量の降灰", Code = "72", Cities = [], CityCodes = [] }));
    }

    static WeatherInfo Info(string kind, string? kindName = null, string? validUntil = null) => new()
    {
        Id = "i",
        Series = "s",
        Code = "VPBS50",
        Kind = kind,
        KindName = kindName,
        Status = "normal",
        InfoType = "発表",
        ReportedAt = "2026-11-28T00:00:00Z",
        Title = "",
        Headline = "",
        ValidUntil = validUntil,
        Areas = [],
        Cancelled = false,
        UpdatedAt = "",
    };

    [TestMethod]
    public void 知らせる府県気象防災速報は線状降水帯か短時間大雪()
    {
        Assert.IsTrue(Warnings.IsNotifiedBosai(Info("bosai", "記録的短時間大雨・線状降水帯発生")));
        Assert.IsTrue(Warnings.IsNotifiedBosai(Info("bosai", "短時間大雪")));
        Assert.IsFalse(Warnings.IsNotifiedBosai(Info("bosai", "記録的短時間大雨")));
        Assert.IsFalse(Warnings.IsNotifiedBosai(Info("bosai")));
        Assert.IsFalse(Warnings.IsNotifiedBosai(Info("tornado", "線状降水帯発生")));
    }

    [TestMethod]
    public void 竜巻注意情報の有効期限は期限の無いものは過ぎない()
    {
        var at = Sources.Time.Parse("2026-11-28T01:00:00Z");
        Assert.IsTrue(Warnings.IsExpired(Info("tornado", validUntil: "2026-11-28T00:59:59Z"), at));
        Assert.IsFalse(Warnings.IsExpired(Info("tornado", validUntil: "2026-11-28T01:00:00Z"), at));
        Assert.IsFalse(Warnings.IsExpired(Info("tornado"), at));
    }

    static ForeignReport F(string source, string id, string time, double lat, double lon, double? mag, bool? tsunami = null) =>
        new() { Source = source, SourceId = id, OriginTime = time, Lat = lat, Lon = lon, Magnitude = mag, Place = source, Tsunami = tsunami };

    [TestMethod]
    public void 海外の地震は時刻60秒と震央150kmとM1点0の近さでまとめる()
    {
        static bool Same(ForeignReport a, ForeignReport b) =>
            Foreign.Same(a.OriginTime, a.Lat, a.Lon, a.Magnitude, b.OriginTime, b.Lat, b.Lon, b.Magnitude);
        var a = F("usgs", "1", "2026-11-13T00:00:00Z", 0, 0, 6.0);
        Assert.IsTrue(Same(a, F("emsc", "2", "2026-11-13T00:01:00Z", 1, 0, 7.0)));
        Assert.IsFalse(Same(a, F("emsc", "2", "2026-11-13T00:01:01Z", 0, 0, 6.0)));
        // 緯度 1.5 度は約 167 km
        Assert.IsFalse(Same(a, F("emsc", "2", "2026-11-13T00:00:00Z", 1.5, 0, 6.0)));
        Assert.IsFalse(Same(a, F("emsc", "2", "2026-11-13T00:00:00Z", 0, 0, 7.1)));
        // どちらかに M が無ければ見ない
        Assert.IsTrue(Same(a, F("emsc", "2", "2026-11-13T00:00:00Z", 0, 0, null)));
        // 読めない時刻は結ばない
        Assert.IsFalse(Same(a, F("emsc", "2", "壊れた", 0, 0, 6.0)));
        Assert.AreEqual(111.19, Foreign.DistanceKm(0, 0, 1, 0), 0.01);
    }

    [TestMethod]
    public void 海外の地震のいまの姿は機関の順で先のものから採る()
    {
        var q = Foreign.FromReports("emsc-2", [
            F("emsc", "2", "2026-11-13T00:00:01Z", 1, 1, 6.1, tsunami: true),
            F("usgs", "1", "2026-11-13T00:00:00Z", 0, 0, 6.0),
            F("cwa", "3", "2026-11-13T00:00:02Z", 2, 2, 6.2),
        ], "now");
        Assert.AreEqual("emsc-2", q.Id);
        Assert.AreEqual("cwa", q.Place);
        Assert.AreEqual(6.2, q.Magnitude);
        Assert.IsTrue(q.Tsunami);
        Assert.AreSequenceEqual(new[] { "cwa", "usgs", "emsc" }, q.Reports.Select(r => r.Source).ToArray());
        Assert.AreEqual("now", q.UpdatedAt);
        Assert.ThrowsExactly<InvalidOperationException>(() => Foreign.FromReports("x", [], "now"));
    }

    [TestMethod]
    public void 表に無い値の名前は値のまま出す()
    {
        Assert.AreEqual("x", Tsunamis.GradeLabel("x"));
        Assert.AreEqual("1", Weathers.LevelLabel(1));
        Assert.AreEqual("x", Weathers.InfoLabel("x"));
        Assert.AreEqual("x", Format.KindLabel("x"));
        Assert.AreEqual("x", Format.ForeignSourceShort("x"));
        Assert.AreEqual("9", Format.LgWords("9"));
        Assert.AreEqual("VPWW99", Format.WarningPhenomenon("VPWW99"));
        Assert.AreEqual("VFVO99", Format.VolcanoLabel("VFVO99"));
        Assert.AreEqual("x", Format.SourceName("x"));
    }

    static SourceStatus Src(string id, string state = "connected", string since = "2026-11-28T00:00:00.000Z", string? lastSeenAt = null, string? reason = null) =>
        new() { Id = id, State = state, Since = since, LastSeenAt = lastSeenAt, Reason = reason };

    [TestMethod]
    public void 受信の状態の1行は受信中なら最後に受けた時刻でオフなら理由()
    {
        Assert.AreEqual("受信中・11/13 23:41:07", Format.SourceStateText(Src("jma", lastSeenAt: "2026-11-13T14:41:07Z")));
        Assert.AreEqual("再接続中", Format.SourceStateText(Src("p2p", "retrying")));
        Assert.AreEqual("オフ (授権碼がありません)", Format.SourceStateText(Src("cwa", "off", reason: "授権碼がありません")));
    }

    [TestMethod]
    public void つなぎ方の一言()
    {
        static string Poll(double ms) => Format.TransportText(new() { Kind = "poll", EveryMs = ms });
        Assert.AreEqual("WebSocket", Format.TransportText(new() { Kind = "websocket" }));
        Assert.AreEqual("SSE", Format.TransportText(new() { Kind = "sse" }));
        Assert.AreEqual("1 分ごとに取得", Poll(60_000));
        Assert.AreEqual("30 分ごとに取得", Poll(30 * 60_000));
        Assert.AreEqual("1 日ごとに取得", Poll(24 * 60 * 60_000));
        Assert.AreEqual("90 秒ごとに取得", Poll(90_000));
        Assert.AreEqual("", Format.TransportText(null));
    }

    [TestMethod]
    public void 設定で切ってある情報源は問題にしない()
    {
        Assert.IsFalse(Format.SourceInTrouble(Src("jma")));
        Assert.IsFalse(Format.SourceInTrouble(Src("cwa", "off")));
        Assert.IsTrue(Format.SourceInTrouble(Src("wolfx", "stopped")));
        Assert.IsTrue(Format.SourceInTrouble(Src("usgs", "connecting")));
    }

    [TestMethod]
    public void 一覧の先頭に受けられていない情報源を書く()
    {
        var now = Sources.Time.Parse("2026-11-28T01:10:00.000Z");
        Assert.IsNull(Format.ReceiveGapText([Src("jma"), Src("p2p"), Src("cwa", "off")], now));
        // 地図だけの源 (trem) と、起こしてすぐの「接続中」(wolfx) は出さない
        Assert.AreEqual("気象庁 防災情報 XML (11/28 10:04 から)・USGS (米国地質調査所) (11/28 10:00 から)", Format.ReceiveGapText(
        [
            Src("jma", "retrying", lastSeenAt: "2026-11-28T01:04:00.000Z"),
            Src("p2p"),
            Src("trem", "retrying"),
            Src("wolfx", "connecting", "2026-11-28T01:09:30.000Z"),
            Src("usgs", "connecting", "2026-11-28T01:00:00.000Z"),
        ], now));
    }

    [TestMethod]
    public void 中継の源の様子の一言()
    {
        Assert.AreEqual("まだ読んでいません", Format.RelayStateText(new("jmatile", "idle")));
        Assert.AreEqual("取得できています・11/28 10:00:00", Format.RelayStateText(new("jmatile", "ok", LastOkAt: "2026-11-28T01:00:00.000Z")));
        Assert.AreEqual("取れません (11/28 10:05 から)・古いものを出しています", Format.RelayStateText(
            new("jmatile", "failing", "2026-11-28T01:05:00.000Z", "2026-11-28T01:00:00.000Z", StaleAt: "2026-11-28T01:06:00.000Z")));
        Assert.AreEqual("混んでいるので控えています (11/28 10:12:00 まで)", Format.RelayStateText(
            new("gsi", "blocked", "2026-11-28T01:05:00.000Z", RetryAt: "2026-11-28T01:12:00.000Z")));
    }

    [TestMethod]
    public void 緊急地震速報の箱にある震源の行は無いものを中黒でつながない()
    {
        var e = new Eew
        {
            EventId = "x",
            Serial = 1,
            IssuedAt = "",
            Kind = "forecast",
            Final = false,
            Cancelled = false,
            Status = "normal",
            Assumed = false,
            WarnAreas = [],
            Sources = [],
            UpdatedAt = "",
        };
        var h = new Hypocenter { Name = "石川県能登地方", DepthKm = 10 };
        Assert.AreEqual("震源 石川県能登地方・深さ 約 10 km・M5.6", Format.EewSourceLine(e with { Hypocenter = h, Magnitude = 5.6 }));
        Assert.AreEqual("震源 石川県能登地方・深さ 約 10 km", Format.EewSourceLine(e with { Hypocenter = h, Magnitude = null }));
        Assert.AreEqual("M5.6", Format.EewSourceLine(e with { Hypocenter = null, Magnitude = 5.6 }));
        Assert.AreEqual("", Format.EewSourceLine(e with { Hypocenter = null, Magnitude = null }));
    }

    [TestMethod]
    public void 訓練と試験の緊急地震速報は本物と取り違えない文を出す()
    {
        Assert.AreEqual("", Format.EewDrillNote("normal"));
        Assert.AreEqual("訓練の緊急地震速報です。実際の地震ではありません。", Format.EewDrillNote("training"));
        Assert.AreEqual("試験の緊急地震速報です。実際の地震ではありません。", Format.EewDrillNote("test"));
    }

    [TestMethod]
    public void 一覧の行の水位は基準観測所の実況だけ()
    {
        static RiverStation S(string name, bool isBase, double? m) => new()
        {
            Name = name,
            Code = name,
            Base = isBase,
            Levels = [new() { Time = "2025-11-02T14:50:00+09:00", Label = "現況", M = m }],
            Criteria = [],
        };
        Assert.AreEqual("上川沿 6.19 m (14:50)", Format.FloodStationsText(
            Info("flood") with { Stations = [S("上川沿", true, 6.19), S("北見", false, 54.7), S("妙見橋", true, null)] }));
        Assert.AreEqual("", Format.FloodStationsText(Info("flood")));
        Assert.AreEqual("5.30 m", Format.WaterLevelText(5.3));
        Assert.AreEqual("—", Format.WaterLevelText(null));
    }

    [TestMethod]
    public void 地域ごとの予測震度は範囲ごとにまとめ強いほうから並べる()
    {
        static PredictedArea A(string name, string upper, string? lower = null, bool? over = null) =>
            new() { Name = name, Upper = upper, Lower = lower, Over = over };
        var groups = Format.PredictedGroups(
        [
            A("宗谷地方北部", "4", "3"),
            A("上川地方北部", "5-", "4"),
            A("留萌地方中北部", "4", "3"),
            A("上川地方南部", "5-", over: true),
            A("網走地方", "5-"),
            A("網走地方", "5-"),
        ]);
        Assert.AreSequenceEqual(new[]
        {
            "震度5弱程度以上: 上川地方南部",
            "震度5弱程度: 網走地方",
            "震度4から5弱程度: 上川地方北部",
            "震度3から4程度: 宗谷地方北部、留萌地方中北部",
        }, groups.Select(g => $"{g.Text}: {string.Join("、", g.Names)}").ToArray());
        Assert.IsEmpty(Format.PredictedGroups([]));
    }
}
