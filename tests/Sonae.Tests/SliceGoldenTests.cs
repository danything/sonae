using Sonae.Slices;

namespace Sonae.Tests;

/// <summary>
/// Razor の slice を golden (Golden/html.json の row/・list/・calendar/) と比べる。golden は view と同じ場合を Svelte で描いた HTML。
/// 両方を HtmlNormal に通して比べる (docker 無しで速く回す)
/// </summary>
[TestClass]
public sealed class SliceGoldenTests
{
    const string Group = "html";

    public static IEnumerable<object[]> Rows => Golden.Names(Group).Where(n => ((string)n[0]).StartsWith("row/", StringComparison.Ordinal));

    public static IEnumerable<object[]> Lists => Golden.Names(Group).Where(n => ((string)n[0]).StartsWith("list/", StringComparison.Ordinal));

    public static IEnumerable<object[]> Calendars => Golden.Names(Group).Where(n => ((string)n[0]).StartsWith("calendar/", StringComparison.Ordinal));

    static readonly Dictionary<string, PageView> Cache = [];
    static readonly Lock Gate = new();

    /// <summary>view の golden の場合の画面の値 (場合ごとに 1 回だけ作る)</summary>
    public static PageView ViewOf(string name)
    {
        lock (Gate)
        {
            if (!Cache.TryGetValue(name, out var v)) Cache[name] = v = Views.Of(ViewKit.Input(name));
            return v;
        }
    }

    /// <summary>golden と同じ HTML か (正規化して比べる)</summary>
    public static void AssertSameHtml(string name, string actual)
    {
        var expected = (string)Golden.Expected(Group, name)!;
        Assert.AreEqual(HtmlNormal.Of(expected), HtmlNormal.Of(actual), $"{name}\n実際の HTML: {actual}");
    }

    [TestMethod]
    [DynamicData(nameof(Rows))]
    public async Task 一覧の行をgoldenと同じに描く(string name)
    {
        var rest = name["row/".Length..];
        var i = rest.IndexOf('#', StringComparison.Ordinal);
        var key = rest[(i + 1)..];
        var row = ViewOf(rest[..i]).Timeline.SelectMany(t => t.Rows ?? []).Last(r => r.Key == key); // 同じ鍵の行が 2 つある場合 (訓練の重ね) は、golden と同じく後のもの
        AssertSameHtml(name, await Markup.Render(Row.Create(new RowSlot(row))));
    }

    /// <summary>Svelte の自動の id (menu-s1・places-s2) を、slice の決まった id に置き換える</summary>
    static string Ids(string html) =>
        System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(html, "menu-s[0-9]+", "menu-cal"), "places-s[0-9]+", "places-list");

    [TestMethod]
    [DynamicData(nameof(Lists))]
    public async Task 一覧の列をgoldenと同じに描く(string name)
    {
        var expected = Ids((string)Golden.Expected(Group, name)!);
        var model = new PageModel(new WebAssets(), null, "{}") { View = ViewOf(name["list/".Length..]) };
        var actual = await Markup.Render(List.Create(model));
        // golden は list-col の箱ごと描くので、中身だけを比べる
        const string Col = "<div class=\"list-col\">";
        var inner = expected[(expected.IndexOf(Col, StringComparison.Ordinal) + Col.Length)..expected.LastIndexOf("</div>", StringComparison.Ordinal)];
        Assert.AreEqual(HtmlNormal.Of(inner), HtmlNormal.Of(actual), $"{name}\n実際の HTML: {actual}");
    }

    [TestMethod]
    [DynamicData(nameof(Calendars))]
    public async Task カレンダーの初めの姿をgoldenと同じに描く(string name)
    {
        var calendar = ViewOf(name["calendar/".Length..]).Calendar;
        Assert.IsNotNull(calendar);
        AssertSameHtml(name, await Markup.Render(Calendar.Create(calendar)));
    }

    [TestMethod]
    public async Task 一覧の列の型は値を持たない()
    {
        var html = await Markup.Render(List.Create(new PageModel(new WebAssets(), null, "{}") { View = ViewOf("weather-all") }));
        // 型 (<template>) の中には字も data-key も無い。値は template の外にだけ
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, "<template[^>]*>(.*?)</template>", System.Text.RegularExpressions.RegexOptions.Singleline))
            Assert.DoesNotContain("data-key", m.Groups[1].Value, m.Value);
        Assert.Contains("data-list=\"timeline\"", html);
        Assert.Contains("<template data-if=\"listing\" data-on>", html);
    }

    [TestMethod]
    public async Task 先に出す型の上の1行は届く詳しい内容と同じ()
    {
        var html = await Markup.Render(List.Create(new PageModel(new WebAssets(), null, "{}") { View = ViewOf("weather-all") }));
        var peek = System.Text.RegularExpressions.Regex.Match(html, "<template data-peek>(.*?)</template>", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
        static string Bar(string s) => s[..(s.IndexOf("</button></div>", StringComparison.Ordinal) + "</button></div>".Length)].Trim();
        Assert.AreEqual(Bar(await Markup.Render(Sonae.Slices.Details.Pane.Create(new DetailView("/", new NoneDetail())))), Bar(peek));
        Assert.Contains("<h1 id=\"detail-title\"></h1>", peek);
    }

    [TestMethod]
    public async Task 行の型は値を持たずbindの印だけ()
    {
        var html = await Markup.Render(Row.Create(new RowSlot(null)));
        Assert.DoesNotContain("data-key", html);
        Assert.DoesNotContain("data-on", html);
        Assert.Contains("data-set=\"href:href aria-current:current\"", html);
        // 値の無い型を正規化すると、字も style も無い行の骨組みになる
        Assert.AreEqual(
            """
            <li>
              <a class="item row" data-testid="row">
                <span class="lead">
                <span class="row-body">
                  <span class="title-line">
                    <span class="num t-time">
                    <span class="row-name">
                  <span class="row-meta">
            """.ReplaceLineEndings("\n"),
            HtmlNormal.Of(html));
    }

    [TestMethod]
    public void 正規化は描き方の印を外す()
    {
        Assert.AreEqual(
            "<p class=\"a b\" style=\"color: red; background: x;\">\n  \"字 & 字\"\n  \"中\"",
            HtmlNormal.Of("<!--[--><p class=\"b svelte-x1 a c-row\" data-key=\"k\" style=\"color:red;background: x\">字 &amp;\n 字<template data-if=\"x\"><b>外</b></template><span data-text=\"t\">中</span></p>"));
    }
}
