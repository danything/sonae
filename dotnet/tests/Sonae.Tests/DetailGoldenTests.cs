using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Slices;

namespace Sonae.Tests;

/// <summary>
/// 詳しい内容 (Views.Detail と Slices/Detail/*.cshtml) を Bun 版の .svelte と突き合わせる。golden (dotnet/compare/golden/html.ts) は
/// Store の golden の読み出しと足した材料 (detail-input) の選べるもの全部を、+page.svelte の `{#if v.selected}` の写し (Detail.svelte) で描いた HTML。
/// 名前は "detail/&lt;材料&gt;|&lt;query&gt;" (いま出ている緊急地震速報の形は後ろに "|active")
/// </summary>
[TestClass]
public sealed partial class DetailGoldenTests
{
    public static IEnumerable<object[]> Names => Golden.Names("html").Where(n => ((string)n[0]).StartsWith("detail/", StringComparison.Ordinal));

    static List<T> Items<T>(JsonNode reads, string key) =>
        [.. (reads[key]?.AsArray() ?? []).Select(n => Json.Read<T>(n!.ToJsonString()) ?? throw new InvalidOperationException(key))];

    /// <summary>golden の場合の詳しい内容の値 (detail-lib.ts の detailProps と同じ材料)</summary>
    public static DetailView? ViewOf(string name)
    {
        var parts = name["detail/".Length..].Split('|');
        var (store, query, active) = (parts[0], parts[1], parts.Length > 2 && parts[2] == "active");
        var c = store.StartsWith("synth/", StringComparison.Ordinal) ? Golden.Expected("detail-input", store)! : Golden.Expected("store", store)!;
        var reads = c["reads"]!;
        var eews = Items<Eew>(reads, "eews");
        var quakes = Items<Quake>(reads, "quakes");
        var tsunamis = Items<Tsunami>(reads, "tsunamis");
        var volcanoes = Items<Volcano>(reads, "volcanoes");
        var advisories = Items<Advisory>(reads, "advisories");
        var foreign = Items<ForeignQuake>(reads, "foreignQuakes");
        var longPeriods = Items<LongPeriod>(reads, "longPeriods");
        var warnings = Items<WeatherWarning>(reads, "currentWarnings");
        var infos = Items<WeatherInfo>(reads, "weatherInfos");
        var input = new ViewInput
        {
            Quakes = quakes,
            Tsunamis = tsunamis,
            Eews = eews,
            EewHistory = eews,
            Training = false,
            Volcanoes = volcanoes,
            Advisories = advisories,
            ForeignQuakes = foreign,
            LongPeriods = longPeriods,
            Warnings = [.. warnings.Where(w => w.Areas.Count > 0).Select(w => w with { Released = [] })],
            WeatherInfos = infos,
            Query = WebUrl.ParseQuery(query),
            Now = Sources.Time.Parse((string)c["now"]!),
        };
        return Views.Detail(input, new DetailSources
        {
            Quake = id => quakes.FirstOrDefault(x => x.Id == id),
            LongPeriod = q => q.EventId is { Length: > 0 } ev ? longPeriods.FirstOrDefault(x => x.EventId == ev && x.Status == q.Status) : null,
            Tsunami = id => tsunamis.FirstOrDefault(x => x.Id == id),
            Eew = id => eews.FirstOrDefault(x => x.EventId == id),
            Volcano = id => volcanoes.FirstOrDefault(x => x.Id == id),
            Foreign = id => foreign.FirstOrDefault(x => x.Id == id),
            Advisory = id => advisories.FirstOrDefault(x => x.Id == id),
            WeatherInfo = id => infos.FirstOrDefault(x => x.Id == id),
            Lifted = code => PageRoutes.LiftedOfficeOf([.. warnings.Where(w => w.Office.Code == code)]),
            Outlooks = Items<WarningOutlook>(reads, "outlooks"),
            Active = _ => active,
        });
    }

    [TestMethod]
    [DynamicData(nameof(Names))]
    public async Task 詳しい内容をBun版と同じに描く(string name)
    {
        var view = ViewOf(name);
        Assert.IsNotNull(view);
        var html = await Markup.Render(Sonae.Slices.Details.Pane.Create(view));
        SliceGoldenTests.AssertSameHtml(name, html);
        // 字の間の空白 (行の中の要素の間) も同じか
        Assert.AreEqual(Spacing((string)Golden.Expected("html", name)!), Spacing(html), $"{name} の空白\n実際の HTML: {html}");
    }

    [TestMethod]
    public void 選んでいなければ詳しい内容は無い()
    {
        var html = Golden.Names("html").Select(n => (string)n[0]).First(n => n.StartsWith("detail/jma-all|", StringComparison.Ordinal));
        Assert.IsNotNull(ViewOf(html));
        Assert.IsNull(ViewOf("detail/jma-all|"));
    }

    [TestMethod]
    public void 空白の見方は塊の要素の際の空白を無視し行の中の空白を比べる()
    {
        Assert.AreEqual(Spacing("<div>\n  <p> a <b>x</b> y</p>\n</div>"), Spacing("<div><p>a <b>x</b> y</p></div>"));
        Assert.AreNotEqual(Spacing("<p>a <b>x</b></p>"), Spacing("<p>a<b>x</b></p>"));
        Assert.AreEqual(Spacing("<p><span>x</span> y</p>"), Spacing("<p><span><span data-text=\"n\">x</span></span> y</p>"));
    }

    static readonly HashSet<string> Block =
        ["div", "section", "header", "footer", "p", "h1", "h2", "h3", "ul", "ol", "li", "dl", "dt", "dd", "table", "thead", "tbody", "tr", "th", "td"];

    [GeneratedRegex(@"<!--.*?-->|<template\b.*?</template>", RegexOptions.Singleline)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<(/?)([a-zA-Z][a-zA-Z0-9-]*)[^>]*>|[^<]+")]
    private static partial Regex Token();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@"^<span\s+data-text=""[^""]*""\s*>$")]
    private static partial Regex TextOnly();

    /// <summary>
    /// 描いたときに見える空白の形 (タグは名前だけ、字は空白を 1 つに詰める)。塊の要素の際の空白は描かれないので外す。
    /// HtmlNormal は空白だけの字を消すので、行の中の要素の間の空白 (「取消」と「速報」のバッジの間など) はこちらで比べる
    /// </summary>
    static string Spacing(string html)
    {
        var tokens = new List<(bool Tag, string Text)>();
        // 属性が data-text だけの <span> は包みとして外す (HtmlNormal と同じ)
        var spans = new Stack<bool>();
        foreach (Match m in Token().Matches(Hidden().Replace(html, "")))
        {
            if (m.Groups[2].Value.Equals("span", StringComparison.OrdinalIgnoreCase))
            {
                bool wrap;
                if (m.Groups[1].Value == "/") wrap = spans.Count > 0 && spans.Pop();
                else spans.Push(wrap = TextOnly().IsMatch(m.Value));
                if (wrap) continue;
            }
            tokens.Add(m.Groups[2].Success
                ? (true, $"<{m.Groups[1].Value}{m.Groups[2].Value.ToLowerInvariant()}>")
                : (false, Space().Replace(WebUtility.HtmlDecode(m.Value), " ")));
        }
        bool IsBlock(int i) => i >= 0 && i < tokens.Count && tokens[i].Tag && Block.Contains(tokens[i].Text.Trim('<', '>', '/'));
        var out_ = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var (tag, text) = tokens[i];
            if (!tag)
            {
                // 隣り合う字 (コメントを外した跡) はつなぐ
                while (i + 1 < tokens.Count && !tokens[i + 1].Tag) text = Space().Replace(text + tokens[++i].Text, " ");
                if (IsBlock(i - CountBack(tokens, i))) text = text.TrimStart();
                if (IsBlock(i + 1)) text = text.TrimEnd();
                if (text.Length == 0) continue;
            }
            out_.Add(text);
        }
        return string.Join("|", out_);

        // つないだ字の始まりの 1 つ前を見るための幅
        static int CountBack(List<(bool Tag, string Text)> t, int i)
        {
            var n = 1;
            while (i - n >= 0 && !t[i - n].Tag) n++;
            return n;
        }
    }
}
