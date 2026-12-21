using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using Sonae.Model;
using static Sonae.Sources.ForeignJs;

namespace Sonae.Sources;

/// <summary>
/// 米国の太平洋津波警報センター (PTWC) の Atom フィード (ptwc.ts)。いちばん新しい電報 1 つが載っている。
/// 60 秒ごとに取る (NWS は再試行を 1 分あけるよう求めている)。電報 1 つを「お知らせ」(code は PTWC) にし、
/// 本文 (英文の電報) は取得せず、フィードの要約 (種類・地域・規模・位置) とリンクだけを持つ。
/// 米国の参考の情報で、日本の津波の警報・注意報は気象庁が出す。知らせない。
/// public domain。NWS のロゴは商標なので使わない。政府の公式の発表のように見せない
/// </summary>
public static partial class Ptwc
{
    public const string Feed = "https://www.tsunami.gov/events/xml/PHEBAtom.xml";

    static readonly Dictionary<string, string> Entities = new()
    {
        ["amp"] = "&",
        ["lt"] = "<",
        ["gt"] = ">",
        ["quot"] = "\"",
        ["apos"] = "'",
        ["nbsp"] = "\u00a0",
    };

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BrPattern();

    [GeneratedRegex("<[^<>]*>")]
    private static partial Regex TagPattern();

    [GeneratedRegex("&(#x[0-9a-f]+|#[0-9]+|[a-z]+);", RegexOptions.IgnoreCase)]
    private static partial Regex EntityPattern();

    [GeneratedRegex("[ \t]+")]
    private static partial Regex BlankPattern();

    [GeneratedRegex(@"^([A-Za-z/ ]+):" + Space + @"*([^\n\r\u2028\u2029]*)\z")]
    private static partial Regex FieldPattern();

    [GeneratedRegex(@"^https://www\.tsunami\.gov/[^\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff""<>]*\z")]
    private static partial Regex LinkPattern();

    /// <summary>数値の文字参照 (<c>#65</c>・<c>#x41</c>) を字に。読めない値は null</summary>
    static string? CodePoint(string e)
    {
        var hex = e.Length > 1 && e[1] is 'x' or 'X';
        var digits = (hex ? e[2..] : e[1..]).TrimStart('0');
        if (digits.Length > 8) return null;
        var n = digits == "" ? 0 : long.Parse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture);
        if (n is <= 0 or > 0x10ffff) return null;
        // サロゲートの値も 1 字にする (JS の String.fromCodePoint と同じ)
        return n is >= 0xd800 and <= 0xdfff ? ((char)n).ToString() : char.ConvertFromUtf32((int)n);
    }

    /// <summary>
    /// タグを外し、実体参照を戻し、空白を詰める。画面には字として出す (HTML としては出さない) ので、
    /// タグは外せるまで繰り返し外し、残った山括弧も消す
    /// </summary>
    static string Plain(string html)
    {
        var s = BrPattern().Replace(html, "\n");
        for (var prev = ""; prev != s;)
        {
            prev = s;
            s = TagPattern().Replace(s, "");
        }
        s = s.Replace("<", "", StringComparison.Ordinal).Replace(">", "", StringComparison.Ordinal);
        s = EntityPattern().Replace(s, m =>
        {
            var e = m.Groups[1].Value;
            return e.StartsWith('#') ? CodePoint(e) ?? m.Value : Entities.GetValueOrDefault(e.ToLowerInvariant()) ?? m.Value;
        });
        return Trim(BlankPattern().Replace(s, " "));
    }

    /// <summary>名前 (前置きつき) の最初の要素の中身 (XML のまま)</summary>
    static string? Tag(XmlNode node, string name) => Named(node, name).FirstOrDefault()?.InnerXml;

    /// <summary>名前 (前置きつき) の子孫の要素 (文書の順)</summary>
    static IEnumerable<XmlElement> Named(XmlNode node, string name)
    {
        foreach (XmlNode c in node.ChildNodes)
        {
            if (c is not XmlElement e) continue;
            if (e.Name == name) yield return e;
            foreach (var d in Named(e, name)) yield return d;
        }
    }

    /// <summary>要約の「項目: 値」を読む</summary>
    static Dictionary<string, string> Fields(string summary)
    {
        var o = new Dictionary<string, string>();
        foreach (var line in Plain(summary).Split('\n'))
        {
            var m = FieldPattern().Match(Trim(line));
            if (m.Success) o[Trim(m.Groups[1].Value)] = Trim(m.Groups[2].Value);
        }
        return o;
    }

    /// <summary>フィードを読む。電報が無ければ空。Atom でなければ例外 (その回を捨てる)</summary>
    public static List<Incoming> Parse(string xml)
    {
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using (var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            doc.Load(reader);
        if (doc.DocumentElement is not { LocalName: "feed" } feed) throw new FormatException("Atom のフィードではありません");
        var bulletin = Plain(Tag(doc, "title") ?? "");
        // いちばん新しい電報 1 つだけが載る。仮に幾つも載っても、先頭 (新しいもの) だけを採る
        if (Named(feed, "entry").FirstOrDefault() is not { } entry) return [];
        var id = Plain(Tag(entry, "id") ?? "");
        var updated = Plain(Tag(entry, "updated") ?? "");
        var updatedMs = Time.Parse(updated);
        if (id == "" || !double.IsFinite(updatedMs)) return [];
        var f = Fields(Tag(entry, "summary") ?? "");
        var region = Plain(Tag(entry, "title") ?? "");
        string? link = null;
        foreach (var l in Named(entry, "link"))
            if (l.GetAttribute("rel") == "alternate" && l.GetAttribute("href") is { Length: > 0 } href)
            {
                link = href;
                break;
            }
        var lat = Plain(Tag(entry, "geo:lat") ?? "");
        var lon = Plain(Tag(entry, "geo:long") ?? "");
        string[] lines =
        [
            region != "" ? $"地域: {region}" : "",
            f.GetValueOrDefault("Preliminary Magnitude") is { Length: > 0 } mag ? $"規模 (速報): {mag}" : "",
            lat != "" && lon != "" ? $"震央: 緯度 {lat}・経度 {lon}" : "",
            f.GetValueOrDefault("Note") is { Length: > 0 } note ? $"注記: {note}" : "",
        ];
        if (link is not null && link.StartsWith("http:", StringComparison.Ordinal)) link = "https:" + link[5..];
        var advisory = new Advisory
        {
            Id = $"PTWC-{(id.StartsWith("urn:uuid:", StringComparison.Ordinal) ? id[9..] : id)}",
            Code = "PTWC",
            Source = "ptwc",
            EventId = id,
            Title = "PTWC (米国) の津波の情報",
            SerialName = f.GetValueOrDefault("Category"),
            Status = "normal",
            InfoType = "発表",
            ReportedAt = Iso(updatedMs),
            Headline = bulletin,
            Text = string.Join("\n", lines.Where(s => s != "")),
            // 画面にリンクとして出すので、tsunami.gov の https だけを採る
            Url = link is not null && LinkPattern().IsMatch(link) ? link : null,
            UpdatedAt = "",
            Cancelled = false,
        };
        return
        [
            new Incoming { Source = "ptwc", Key = id, Code = "atom", Body = RawEntry(xml) ?? entry.OuterXml, Items = [new AdvisoryItem(advisory)] },
        ];
    }

    [GeneratedRegex("<entry[^>]*>[\\s\\S]*?</entry>")]
    private static partial Regex EntryPattern();

    /// <summary>原文に残す電報 (受けた字のまま)</summary>
    static string? RawEntry(string xml) => EntryPattern().Match(xml) is { Success: true } m ? m.Value : null;

    public static PollSource Source(ISourceContext ctx, HttpClient http, Func<PollOptions, PollOptions>? with = null)
    {
        var o = new PollOptions
        {
            Id = "ptwc",
            Url = Feed,
            IntervalMs = 60_000,
            MinIntervalMs = 60_000,
            Parse = (text, _, _) => Task.FromResult(Parse(text)),
            Http = http,
        };
        return new PollSource(ctx, with is null ? o : with(o));
    }
}
