using Sonae.Slices;
using static Sonae.Tests.SliceGoldenTests;

namespace Sonae.Tests;

/// <summary>
/// ヘッダーの検索欄・dock・下のタブ・「出典と注意」の slice を golden (Golden/html.json の search/・dock/・tabbar/・about/) と比べる。
/// dock と下のタブの外の箱は Page.cshtml にあるので、試験で同じ箱に入れて比べる
/// </summary>
[TestClass]
public sealed class HeaderSliceGoldenTests
{
    const string DockBox = "<div class=\"dock\" role=\"toolbar\" aria-label=\"出す種類と、地図に出しているもの\">";
    const string TabbarBox = "<nav class=\"tabbar\" aria-label=\"画面の切り替え\">";

    static IEnumerable<object[]> Of(string prefix) =>
        Golden.Names("html").Where(n => ((string)n[0]).StartsWith(prefix, StringComparison.Ordinal));

    public static IEnumerable<object[]> Docks => Of("dock/");
    public static IEnumerable<object[]> Tabbars => Of("tabbar/");
    public static IEnumerable<object[]> Abouts => Of("about/");

    static readonly User Trusted = new("trusted-network", "家のネットワーク");

    static PageModel Model(PageView? view, User? user) => new(new WebAssets(), user, "{}") { View = view };

    [TestMethod]
    public async Task 検索欄をgoldenと同じに描く() =>
        AssertSameHtml("search/h", await Markup.Render(SearchField.Create("places-h")));

    [TestMethod]
    [DynamicData(nameof(Docks))]
    public async Task dockをgoldenと同じに描く(string name) =>
        AssertSameHtml(name, $"{DockBox}{await Markup.Render(Dock.Create(Model(ViewOf(name["dock/".Length..]), Trusted)))}</div>");

    [TestMethod]
    [DynamicData(nameof(Tabbars))]
    public async Task 下のタブをgoldenと同じに描く(string name)
    {
        var rest = name["tabbar/".Length..];
        var model = rest switch
        {
            "user-none" => Model(null, null),
            "user-trusted" => Model(null, Trusted),
            "user-oidc" => Model(null, new User("u1", "山田")),
            _ => Model(ViewOf(rest), Trusted),
        };
        AssertSameHtml(name, $"{TabbarBox}{await Markup.Render(Tabbar.Create(model))}</nav>");
    }

    [TestMethod]
    [DynamicData(nameof(Abouts))]
    public async Task 出典と注意をgoldenと同じに描く(string name) =>
        AssertSameHtml(name, await Markup.Render(About.Create(Model(ViewOf(name["about/".Length..]), Trusted))));

    [TestMethod]
    public async Task 受信の状態の型は値を持たずbindの印だけ()
    {
        var html = await Markup.Render(StatusList.Create(null));
        Assert.DoesNotContain("data-key", html);
        Assert.Contains("data-list=\"statusRows\"", html);
        Assert.Contains("<template data-tpl=\"relay\">", html);
        // 値が無ければ、画面への配信の行だけ
        Assert.AreEqual(
            """
            <dl class="side-list status" data-testid="status">
              <div class="side-item static">
                <dt>
                  "画面への配信"
                  <span class="via">
                    "SSE"
                <dd class="bad side-sub">
                  "再接続しています"
            """.ReplaceLineEndings("\n"),
            HtmlNormal.Of(html));
    }
}
