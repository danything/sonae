using Sonae.Slices;

namespace Sonae.Tests;

/// <summary>
/// Razor の slice を Bun 版の .svelte と突き合わせる。golden (dotnet/compare/golden/html.ts) は view と同じ場合を svelte/server で描いた HTML。
/// 両方を HtmlNormal に通して比べる (docker 無しで速く回す。画面全体は dotnet/compare/ui/ で)
/// </summary>
[TestClass]
public sealed class SliceGoldenTests
{
    const string Group = "html";

    public static IEnumerable<object[]> Rows => Golden.Names(Group).Where(n => ((string)n[0]).StartsWith("row/", StringComparison.Ordinal));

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
    public async Task 一覧の行をBun版と同じに描く(string name)
    {
        var rest = name["row/".Length..];
        var i = rest.IndexOf('#', StringComparison.Ordinal);
        var key = rest[(i + 1)..];
        var row = ViewOf(rest[..i]).Timeline.SelectMany(t => t.Rows ?? []).Last(r => r.Key == key); // 同じ鍵の行が 2 つある場合 (訓練の重ね) は、golden と同じく後のもの
        AssertSameHtml(name, await Markup.Render(Row.Create(new RowSlot(row))));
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
