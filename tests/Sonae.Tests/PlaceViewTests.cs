using Sonae.Model;

namespace Sonae.Tests;

/// <summary>登録した地域が 2 つ以上のときの一覧 (警報級の可能性の行と、隠すほかの府県の解説)</summary>
[TestClass]
public sealed class PlaceViewTests
{
    const string Home = "1310100,130000,130010";
    const string Office = "3920100,390000,390010";

    static WarningOutlook Outlook(string office, string name, string ichiji, string kind) => new()
    {
        Id = $"VPFW60-{office}",
        Code = "VPFW60",
        Office = new() { Code = office, Name = name },
        Status = "normal",
        ReportedAt = "2026-12-22T17:00:00+09:00",
        Title = "",
        Dates = ["2026-12-22", "2026-12-24"],
        Areas = [new() { Code = ichiji, Name = "", Kinds = [new() { Name = kind, Days = [new() { Date = "2026-12-22", Rank = "高" }, new() { Date = "2026-12-24", Rank = "中" }] }] }],
        UpdatedAt = "2026-12-22T08:00:00Z",
    };

    /// <summary>府県の気象情報 (「すべて」では、登録した地域のものだけを出す)</summary>
    static WeatherInfo Note(string office) => new()
    {
        Id = $"note-{office}",
        Kind = "note",
        Code = "VPFJ51",
        Series = office,
        Status = "normal",
        InfoType = "発表",
        ReportedAt = "2026-12-23T08:00:00+09:00",
        Title = "府県気象情報",
        Headline = "",
        Areas = [new() { Code = office, Name = "" }],
        Cancelled = false,
        UpdatedAt = "2026-12-22T23:00:00Z",
    };

    static PageView Of(string only, string? home, params string[] places) => Views.Of(new ViewInput
    {
        Quakes = [],
        Tsunamis = [],
        Eews = [],
        EewHistory = [],
        Training = false,
        Volcanoes = [],
        Advisories = [],
        ForeignQuakes = [],
        LongPeriods = [],
        Warnings = [],
        WeatherInfos = [Note("130000"), Note("390000"), Note("270000")],
        Outlooks = [Outlook("130000", "東京都", "130010", "雨"), Outlook("390000", "高知県", "390010", "風")],
        Query = [],
        Client = ClientPrefs.Split([
            .. only.Length > 0 ? [new KeyValuePair<string, string>("only", only)] : Array.Empty<KeyValuePair<string, string>>(),
            .. home is null ? Array.Empty<KeyValuePair<string, string>>() : [new("home", home)],
            .. places.Select(p => new KeyValuePair<string, string>("place", p)),
        ]).Client,
        Now = Sources.Time.Parse("2026-12-23T09:00:00+09:00"),
    });

    static string[] Lines(PageView v) => [.. (v.Outlooks ?? []).Select(o => $"{o.Label}|{o.Text}|{o.Href}")];

    [TestMethod]
    public void 警報級の可能性は地域ごとに並び過ぎた日は出さない()
    {
        var lines = Lines(Of("", Home, Office));
        Assert.HasCount(2, lines);
        Assert.StartsWith("住んでいる地域の警報級の可能性|", lines[0]);
        Assert.StartsWith("登録した地域の警報級の可能性|", lines[1]);
        Assert.Contains("雨 中", lines[0]);
        Assert.Contains("風 中", lines[1]);
        Assert.Contains("130000", lines[0]);
        Assert.Contains("390000", lines[1]);
        foreach (var l in lines) Assert.DoesNotContain("高、", l);
        foreach (var l in lines) Assert.DoesNotContain(" 高", l);
    }

    [TestMethod]
    public void 同じ区域の地域は1行で名前は画面が当てる()
    {
        Assert.HasCount(1, Lines(Of("", Home, "1310400,130000,130010")));
        // 名前は受け取らない。画面は key (府県予報区,一次細分区域) で当てる (src/web/page/client.ts の nameOutlooks)
        var lines = Of("", null, Office, "1310100,130000,130010").Outlooks!;
        Assert.AreSequenceEqual(["390000,390010", "130000,130010"], lines.Select(o => o.Key));
        foreach (var l in lines) Assert.AreEqual("登録した地域の警報級の可能性", l.Label);
    }

    [TestMethod]
    public void 可能性の無い地域は飛ばし気象を出していなければ出さない()
    {
        Assert.HasCount(1, Lines(Of("", "2710000,270000,270010", Office)));
        Assert.HasCount(2, Lines(Of("weather", Home, Office)));
        Assert.IsNull(Of("quake", Home, Office).Outlooks);
    }

    [TestMethod]
    public void 隠すほかの府県の解説は登録した全部の地域で見る()
    {
        Assert.AreEqual(0, Of("", null).Counts["all"]);
        Assert.AreEqual(1, Of("", Home).Counts["all"]);
        Assert.AreEqual(2, Of("", Home, Office).Counts["all"]);
        Assert.AreEqual(3, Of("", Home, Office).Counts["weather"]);
    }
}
