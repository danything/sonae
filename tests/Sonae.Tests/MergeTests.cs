using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>新旧の判定</summary>
[TestClass]
public sealed class MergeTests
{
    const string Origin = "2026-11-13T12:00:30+09:00";
    static string At(double deltaMs) => Time.Iso((long)(Time.Parse(Origin) + deltaMs));
    static AreaIntensity Area(string name) => new() { Name = name, Int = "3" };

    static Quake Quake(List<AreaIntensity>? areas = null, string? originTime = Origin) => new()
    {
        Id = "q",
        Status = "normal",
        OriginTime = originTime,
        Areas = areas ?? [Area("石川県能登")],
        Stations = [],
        Comments = [],
        Foreign = false,
        Cancelled = false,
        Provisional = false,
        Sources = [],
        Reports = [],
        UpdatedAt = "",
    };

    static QuakeReport Report(List<AreaIntensity> areas, string? originTime = null, string? targetTime = null) => new()
    {
        Kind = "scale",
        Source = "jma",
        InfoType = "発表",
        ReportedAt = Origin,
        OriginTime = originTime,
        TargetTime = targetTime,
        Areas = areas,
        Stations = [],
        Comments = [],
    };

    [TestMethod]
    public void 時刻の差の上限は90秒()
    {
        double window = Merge.LinkWindowMs;
        Assert.AreEqual(90_000d, window);
    }

    [TestMethod]
    public void 時刻の差が90秒以内なら結び超えたら結ばない()
    {
        List<AreaIntensity> areas = [Area("石川県能登")];
        foreach (var d in new double[] { 0, 89_000, 90_000, -90_000 })
            Assert.IsTrue(Merge.SameQuakeByTime(Quake(), Report(areas, At(d))), $"{d}");
        foreach (var d in new double[] { 90_001, -90_001, 5 * 60_000 })
            Assert.IsFalse(Merge.SameQuakeByTime(Quake(), Report(areas, At(d))), $"{d}");
    }

    [TestMethod]
    public void 震度速報は発生の時刻が無いのでTargetDateTimeで比べる()
    {
        // 12:00:30 に発生、検知の時刻は分に切り捨てて 12:00:00 (30 秒前に見える)
        var r = Report([Area("石川県能登")], targetTime: "2026-11-13T12:00:00+09:00");
        Assert.IsTrue(Merge.SameQuakeByTime(Quake(), r));
        // 発生の時刻があれば、そちらを使う
        Assert.IsFalse(Merge.SameQuakeByTime(Quake(), r with { OriginTime = At(10 * 60_000) }));
    }

    [TestMethod]
    public void 震度の地域が1つでも重なれば結び重ならなければ結ばない()
    {
        var q = Quake([Area("石川県能登"), Area("富山県東部")]);
        Assert.IsTrue(Merge.SameQuakeByTime(q, Report([Area("富山県東部"), Area("新潟県上越")], Origin)));
        Assert.IsFalse(Merge.SameQuakeByTime(q, Report([Area("福島県浜通り")], Origin)));
    }

    [TestMethod]
    public void どちらかに地域が無ければ時刻だけで結ぶ()
    {
        Assert.IsTrue(Merge.SameQuakeByTime(Quake([]), Report([Area("x")], Origin)));
        Assert.IsTrue(Merge.SameQuakeByTime(Quake(), Report([], Origin)));
        Assert.IsFalse(Merge.SameQuakeByTime(Quake(), Report([], At(91_000))));
    }

    [TestMethod]
    public void 時刻が分からなければ結ばない()
    {
        Assert.IsFalse(Merge.SameQuakeByTime(Quake(), Report([])));
        Assert.IsFalse(Merge.SameQuakeByTime(Quake(originTime: null), Report([], Origin)));
    }

    const string Now = "2026-11-29T00:00:10Z";

    static EewReport R(string source = "wolfx", int serial = 1, string? maxInt = null, bool? maxIntOver = null,
        List<PredictedArea>? areaInts = null, bool? warningTelegram = null) => new()
        {
            Source = source,
            EventId = "20261129000000",
            Serial = serial,
            IssuedAt = "2026-11-29T00:00:05Z",
            Kind = "warning",
            Final = false,
            Cancelled = false,
            Status = "normal",
            Assumed = false,
            WarnAreas = ["上川地方北部"],
            MaxInt = maxInt,
            MaxIntOver = maxIntOver,
            AreaInts = areaInts,
            WarningTelegram = warningTelegram,
        };

    static PredictedArea P(string name, string upper, string? lower = null, bool? over = null) =>
        new() { Name = name, Upper = upper, Lower = lower, Over = over };

    [TestMethod]
    public void 緊急地震速報は新しい報数の値を採る()
    {
        var prev = Merge.Eew(null, R(maxInt: "5-", areaInts: [P("上川地方北部", "5-")]), Now);
        Assert.IsNotNull(prev);
        var next = Merge.Eew(prev, R(serial: 2, maxInt: "6-", maxIntOver: true, areaInts: [P("上川地方北部", "6-", over: true)]), Now);
        Assert.IsNotNull(next);
        Assert.AreEqual("6-", next.MaxInt);
        Assert.IsTrue(next.MaxIntOver);
        Assert.AreSequenceEqual(new[] { P("上川地方北部", "6-", over: true) }, next.AreaInts!);
    }

    [TestMethod]
    public void P2Pだけなら続報の値に替えほかの源の報とは報数を比べない()
    {
        var p2p = R("p2p", maxInt: "5-", warningTelegram: true) with { IssuedAt = "2026-11-29T00:00:08Z" };
        var next = Merge.Eew(Merge.Eew(null, p2p, Now), p2p with { Serial = 2, MaxInt = "6-", Magnitude = 6.1 }, Now)!;
        Assert.AreEqual("6-", next.MaxInt);
        Assert.AreEqual(6.1, next.Magnitude);
        Assert.IsNull(Merge.Eew(next, p2p, Now));

        // 予報の第 5 報の後の警報の第 1 報。時刻も警報のものにする
        var up = Merge.Eew(Merge.Eew(null, R(serial: 5) with { Kind = "forecast", WarnAreas = [] }, Now), p2p, Now)!;
        Assert.AreEqual("warning", up.Kind);
        Assert.AreEqual(5, up.Serial);
        Assert.AreEqual(p2p.IssuedAt, up.IssuedAt);
        Assert.AreSequenceEqual(new[] { "上川地方北部" }, up.WarnAreas);
    }

    [TestMethod]
    public void 同じ報数を別の情報源から受けたらWolfxの値を採りP2Pは予測震度がまだ無いときだけ埋める()
    {
        var p2p = Merge.Eew(null, R("p2p", maxInt: "5-", areaInts: [P("上川地方北部", "5-", "4")]), Now);
        Assert.IsNotNull(p2p);
        List<PredictedArea> wolfxAreas = [P("上川地方北部", "5-", "4"), P("宗谷地方北部", "4", "3")];
        var both = Merge.Eew(p2p, R(maxInt: "5+", areaInts: wolfxAreas), "2026-11-29T00:00:11Z");
        Assert.IsNotNull(both);
        // P2P の最大予測震度は警報の地域から出した近似なので、Wolfx の電文の値で置き換える。地域も Wolfx のもの
        Assert.AreEqual("5+", both.MaxInt);
        Assert.AreSequenceEqual(wolfxAreas, both.AreaInts!);
        Assert.AreEqual("2026-11-29T00:00:11Z", both.UpdatedAt);
        // 同じ値をもう一度受けても、変わっていない (並びは中身で比べる)
        Assert.IsNull(Merge.Eew(both, R(maxInt: "5+", areaInts: [.. wolfxAreas.Select(a => a with { })]), Now));
        // あとから P2P が来ても、Wolfx の値を残す
        Assert.IsNull(Merge.Eew(both, R("p2p", maxInt: "5-", areaInts: [P("上川地方北部", "5-", "4")]), Now));

        // Wolfx に最大予測震度だけがあって地域が無ければ、P2P の地域の並びは残す
        var onlyMax = Merge.Eew(p2p, R(maxInt: "5+"), Now);
        Assert.IsNotNull(onlyMax);
        Assert.AreEqual("5+", onlyMax.MaxInt);
        Assert.AreSequenceEqual(new[] { P("上川地方北部", "5-", "4") }, onlyMax.AreaInts!);

        // 予測震度の無い報を先に受けたら、後の報で埋める (変わったとして返す)
        var bare = Merge.Eew(null, R(), Now);
        Assert.IsNotNull(bare);
        var filled = Merge.Eew(bare, R("p2p", maxInt: "5-", areaInts: [P("上川地方北部", "5-")]), Now);
        Assert.IsNotNull(filled);
        Assert.AreEqual("5-", filled.MaxInt);
        Assert.HasCount(1, filled.AreaInts!);

        // AXIS の予報の電文は Wolfx と同じく電文の値なので P2P の近似を置き換える。警報の電文は置き換えない
        List<PredictedArea> axisAreas = [P("上川地方北部", "5+", "5-"), P("宗谷地方北部", "4", "3")];
        var axis = Merge.Eew(p2p, R("axis", maxInt: "5+", areaInts: axisAreas), Now);
        Assert.IsNotNull(axis);
        Assert.AreEqual("5+", axis.MaxInt);
        Assert.AreSequenceEqual(axisAreas, axis.AreaInts!);
        var axisWarning = Merge.Eew(p2p, R("axis", maxInt: "5+", areaInts: [P("上川地方北部", "5+", "5-")], warningTelegram: true), Now);
        Assert.IsNotNull(axisWarning);
        Assert.AreEqual("5-", axisWarning.MaxInt);

        // Wolfx の最大予測震度だけを先に受けていたら、後の P2P の地域の並びでは埋めない (違う報の値を混ぜない)
        var wolfxMax = Merge.Eew(null, R(maxInt: "5+"), Now);
        Assert.IsNotNull(wolfxMax);
        Assert.IsNull(Merge.Eew(wolfxMax, R("p2p", maxInt: "5-", areaInts: [P("上川地方北部", "5-")]), Now)?.AreaInts);
    }
}
