using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Slices;

namespace Sonae.Tests;

/// <summary>
/// 地点ごとの到達時刻・猶予の秒数・カウントダウンを出さない (docs/design.md の 5 章「P 波・S 波の広がりの円」。気象庁の回答、2026-12-21)。
/// API で配る緊急地震速報に到達時刻の項目が無いことと、地図の見方の円の説明に秒数が無いことを見る
/// </summary>
[TestClass]
public sealed partial class EewNoArrivalTests
{
    [GeneratedRegex("arriv|eta$|countdown|remain|grace|travel|wave", RegexOptions.IgnoreCase)]
    private static partial Regex ArrivalName();

    [TestMethod]
    [DataRow(typeof(Eew))]
    [DataRow(typeof(Hypocenter))]
    [DataRow(typeof(PredictedArea))]
    public void 緊急地震速報に到達時刻の項目が無い(Type type)
    {
        foreach (var p in type.GetProperties())
            Assert.DoesNotMatchRegex(ArrivalName(), p.Name, $"{type.Name}.{p.Name}");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task 揺れの広がりの説明は到達時刻を示さないと書き秒数を出さない(bool open)
    {
        var html = await Markup.Render(About.Create(new PageModel(new WebAssets(), null, "{}") { Public = open }));
        var dd = Regex.Match(html, @"<dt>緊急地震速報の揺れの広がり \(目安\)</dt>\s*<dd>([^<]*)</dd>");
        Assert.IsTrue(dd.Success);
        Assert.Contains("到達時刻や揺れの強さを示すものではありません", dd.Groups[1].Value);
        Assert.DoesNotMatchRegex(@"\d+\s*秒", dd.Groups[1].Value);
    }
}
