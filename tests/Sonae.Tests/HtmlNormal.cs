using System.Net;
using System.Text.RegularExpressions;

namespace Sonae.Tests;

/// <summary>
/// HTML の断片を比べられる形にする (Bun 版との画面の突き合わせ (b79f8f1 の dotnet/compare/ui/ui.ts) の DOM の正規化と同じ決まり)。
/// 描き方の印 (コメント・Svelte の svelte-* と .NET 版の c-* のクラス・bind の印・&lt;template&gt;) を外し、属性とクラスを並べ、
/// style を「名前: 値」の並びに、字は実体参照を戻して空白を詰める (空白だけの字は消す)。属性の無い &lt;span data-text&gt; と
/// `display: contents` だけの &lt;div&gt; は包みとして外す。
/// 1 行に 1 つ、深さで字下げする
/// </summary>
public static partial class HtmlNormal
{
    static readonly HashSet<string> Void = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"];

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"<(/?)([a-zA-Z][a-zA-Z0-9-]*)((?:\s+[^\s=>/]+(?:\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]+))?)*)\s*(/?)>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"([^\s=>/]+)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+)))?")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"^data-(sveltekit-|mount$|slot$|reset$|dialog-open$|theme-mode$|menu$|text$|set$|list$|key$|tpl$|if$|on$|action$|html$|part$|unplaced$)")]
    private static partial Regex Mark();

    [GeneratedRegex(@"^(svelte-[a-z0-9]+|c-[a-z0-9-]+)$")]
    private static partial Regex MarkClass();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();

    [GeneratedRegex(@" id=""((menu|places)-[^""]*?)(?:-trigger|-box)?""")]
    private static partial Regex AutoId();

    /// <summary>
    /// 自動で振る id (メニューの menu-*・検索の候補の places-*。A は Svelte の uid、B は部品ごとの名前) を、出た順の番号 (menu-#1 など) に
    /// 置き換える。その id を指すもの (aria-controls・popovertarget・anchor-name の --menu-* など) も同じに (ui.ts の autoIds)
    /// </summary>
    static string AutoIds(string dom)
    {
        var map = new Dictionary<string, string>();
        var count = new Dictionary<string, int>();
        foreach (Match m in AutoId().Matches(dom))
        {
            var (id, kind) = (m.Groups[1].Value, m.Groups[2].Value);
            if (map.ContainsKey(id)) continue;
            count[kind] = count.GetValueOrDefault(kind) + 1;
            map[id] = $"{kind}-#{count[kind]}";
        }
        if (map.Count == 0) return dom;
        var keys = string.Join("|", map.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape));
        return Regex.Replace(dom, $@"(^|[^\w-]|--)({keys})(?![A-Za-z0-9_])", m => m.Groups[1].Value + map[m.Groups[2].Value], RegexOptions.Multiline);
    }

    public static string Of(string html)
    {
        html = Comment().Replace(html, "");
        var lines = new List<string>();
        // 開いた要素ごとに、行に出したか (包みとして外したものは出さない)
        var open = new Stack<(string Tag, bool Shown)>();
        var depth = 0;
        var template = 0;
        var at = 0;
        foreach (Match m in Tag().Matches(html))
        {
            if (template == 0) Text(html[at..m.Index]);
            at = m.Index + m.Length;
            var closing = m.Groups[1].Value == "/";
            var tag = m.Groups[2].Value.ToLowerInvariant();
            if (tag == "template")
            {
                template += closing ? -1 : 1;
                continue;
            }
            if (template > 0) continue;
            if (closing)
            {
                while (open.Count > 0)
                {
                    var (t, shown) = open.Pop();
                    if (shown) depth--;
                    if (t == tag) break;
                }
                continue;
            }
            var attrs = new List<string>();
            var text = false;
            foreach (Match a in Attribute().Matches(m.Groups[3].Value))
            {
                var name = a.Groups[1].Value.ToLowerInvariant();
                var value = WebUtility.HtmlDecode(a.Groups[2].Success ? a.Groups[2].Value : a.Groups[3].Success ? a.Groups[3].Value : a.Groups[4].Value);
                if (name == "data-text") text = true;
                if (Mark().IsMatch(name)) continue;
                if (name == "class")
                {
                    value = string.Join(" ", value.Split(' ', '\t', '\n', '\r', '\f').Where(c => c.Length > 0 && !MarkClass().IsMatch(c)).Order(StringComparer.Ordinal));
                    if (value.Length == 0) continue;
                }
                if (name == "style")
                {
                    value = string.Join(" ", value.Split(';').Select(d => d.Trim()).Where(d => d.Length > 0)
                        .Select(d => d.IndexOf(':') is var i and > 0 ? $"{d[..i].Trim()}: {d[(i + 1)..].Trim()};" : $"{d};"));
                    if (value.Length == 0) continue;
                }
                attrs.Add($"{name}=\"{value}\"");
            }
            attrs.Sort(StringComparer.Ordinal);
            // 見た目に効かない包み (.NET 版の一覧の data-list の入れ物の `display: contents` の箱) も外す (ui.ts の domOf と同じ)
            var bare = (tag == "span" && text && attrs.Count == 0) || (tag == "div" && attrs is ["style=\"display: contents;\""]);
            var self = Void.Contains(tag) || m.Groups[4].Value == "/";
            if (!bare) lines.Add($"{new string(' ', depth * 2)}<{tag}{(attrs.Count > 0 ? " " + string.Join(" ", attrs) : "")}>");
            if (self) continue;
            open.Push((tag, !bare));
            if (!bare) depth++;
        }
        if (template == 0) Text(html[at..]);
        return AutoIds(string.Join("\n", lines));

        void Text(string raw)
        {
            var t = Space().Replace(WebUtility.HtmlDecode(raw), " ").Trim();
            if (t.Length > 0) lines.Add($"{new string(' ', depth * 2)}\"{t}\"");
        }
    }
}
