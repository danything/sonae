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
}
