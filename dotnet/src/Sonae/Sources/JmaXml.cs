using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Sonae.Model;

namespace Sonae.Sources;

// 気象庁防災情報 XML の電文を、正規化したモデルに読む (src/lib/server/sources/jma-xml.ts)。
// 仕様: 気象庁防災情報 XML フォーマット 技術資料 (https://xml.kishou.go.jp/tec_material.html)。
// Bun 版は Bun.XML.parse の compact の形 (属性も子も無い要素は文字列、ほかは `@属性`・`#text`・子の名前のキー、
// 同じ名前が並べば配列) をたどる。ここでは System.Xml で同じ形の木 (Jx) を組み、同じたどり方をする。

/// <summary>
/// Bun.XML.parse の compact の形の 1 つの値。属性も子も無い要素は文字列 (<see cref="Str"/>)、
/// ほかは属性・文字 (#text)・子 (名前の初めに出た順。同じ名前は 1 つの並びにまとめる) を持つ
/// </summary>
public sealed class Jx
{
    /// <summary>属性も子も無い要素の文字 (空の要素は "")。null ならオブジェクト</summary>
    public string? Str { get; init; }
    public List<(string Name, string Value)> Attrs { get; } = [];
    /// <summary>#text。子のある要素では、空白だけの切れ目を外してつないだもの。空なら null</summary>
    public string? Text { get; set; }
    public List<(string Name, List<Jx> Items)> Kids { get; } = [];

    public bool IsString => Str is not null;

    /// <summary>XML を読む。外部の DTD・実体は読まない (内部の実体は Bun と同じく開く)</summary>
    public static Jx Parse(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = null,
            MaxCharactersFromEntities = 1_000_000,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = false,
        };
        using var r = XmlReader.Create(new StringReader(xml), settings);
        var doc = new Jx();
        if (r.MoveToContent() != XmlNodeType.Element) return doc;
        doc.Add(r.Name, ReadElement(r, 0));
        while (r.Read())
        {
            // 根の後ろ (コメントなど) は読み流す。2 つ目の根は XmlReader が例外にする
        }
        return doc;
    }

    void Add(string name, Jx value)
    {
        foreach (var (n, items) in Kids)
            if (n == name)
            {
                items.Add(value);
                return;
            }
        Kids.Add((name, [value]));
    }

    static bool IsXmlSpace(string s)
    {
        foreach (var c in s)
            if (c is not (' ' or '\t' or '\n' or '\r')) return false;
        return true;
    }

    static Jx ReadElement(XmlReader r, int depth)
    {
        if (depth > 256) throw new XmlException("要素の入れ子が深すぎます");
        var attrs = new List<(string, string)>();
        if (r.MoveToFirstAttribute())
        {
            do attrs.Add((r.Name, r.Value));
            while (r.MoveToNextAttribute());
            r.MoveToElement();
        }
        var kids = new Jx();
        // 子の要素で区切った文字の切れ目
        var segments = new List<string>();
        var cur = new StringBuilder();
        if (!r.IsEmptyElement)
        {
            while (r.Read())
            {
                if (r.NodeType == XmlNodeType.Element)
                {
                    segments.Add(cur.ToString());
                    cur.Clear();
                    var name = r.Name;
                    kids.Add(name, ReadElement(r, depth + 1));
                }
                else if (r.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                    cur.Append(r.Value);
                else if (r.NodeType == XmlNodeType.EndElement)
                    break;
            }
        }
        segments.Add(cur.ToString());
        // 子のある要素は、空白だけの切れ目 (字下げ) を外す。子の無い要素は文字のまま
        var text = kids.Kids.Count > 0 ? string.Concat(segments.Where(s => !IsXmlSpace(s))) : string.Concat(segments);
        if (attrs.Count == 0 && kids.Kids.Count == 0) return new Jx { Str = text };
        var o = new Jx { Text = text.Length > 0 ? text : null };
        o.Attrs.AddRange(attrs);
        o.Kids.AddRange(kids.Kids);
        return o;
    }
}

/// <summary>Jx をたどる道具と、JS の文字・数の扱い (jma-xml.ts の first・child・at・text・attr・num)</summary>
public static partial class Jmx
{
    /// <summary>JS の空白 (trim・\s)。.NET の char.IsWhiteSpace と違い U+0085 を入れず U+FEFF を入れる</summary>
    public static bool IsJsSpace(char c) => c switch
    {
        '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00a0' or '\u1680' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff' => true,
        >= '\u2000' and <= '\u200a' => true,
        _ => false,
    };

    /// <summary>正規表現の JS の \s</summary>
    public const string Ws = "[\\t\\n\\v\\f\\r \\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff]";

    public static string Trim(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsJsSpace(s[a])) a++;
        while (b > a && IsJsSpace(s[b - 1])) b--;
        return s[a..b];
    }

    public static string TrimEnd(string s)
    {
        var b = s.Length;
        while (b > 0 && IsJsSpace(s[b - 1])) b--;
        return s[..b];
    }

    /// <summary>JS の Number(v)。undefined は NaN</summary>
    public static double Number(string? v) =>
        v is not null && JsNumber.TryParse(Trim(v), out var n) ? n : double.NaN;

    /// <summary>数の文字列を数に。空や読めないものは null (空白だけを 0 にしない)</summary>
    public static double? Num(string? v)
    {
        if (v is null || Trim(v).Length == 0) return null;
        var n = Number(v);
        return double.IsFinite(n) ? n : null;
    }

    /// <summary>JS の s.slice(0, n)</summary>
    public static string Head(string s, int n) => s.Length > n ? s[..n] : s;

    /// <summary>時刻の数字だけの 14 字 (`reportedAt.replace(/[^0-9]/g, "").slice(0, 14)`)</summary>
    public static string Digits14(string s)
    {
        var b = new StringBuilder();
        foreach (var c in s)
            if (c is >= '0' and <= '9') b.Append(c);
        return Head(b.ToString(), 14);
    }

    public static Jx? Child(Jx? v, string name)
    {
        if (v is null || v.IsString) return null;
        if (name == "#text") return v.Text is null ? null : new Jx { Str = v.Text };
        foreach (var (n, items) in v.Kids)
            if (n == name) return items[0];
        return null;
    }

    public static List<Jx> Children(Jx? v, string name)
    {
        if (v is null || v.IsString) return [];
        foreach (var (n, items) in v.Kids)
            if (n == name) return items;
        return [];
    }

    /// <summary>子をたどる (`a/b/c`)。途中が並びなら最初のものをたどる</summary>
    public static Jx? At(Jx? v, string path)
    {
        var cur = v;
        foreach (var name in path.Split('/')) cur = Child(cur, name);
        return cur;
    }

    public static string? Text(Jx? v) => v is null ? null : v.Str ?? v.Text;

    public static string? TextAt(Jx? v, string path)
    {
        var t = Text(At(v, path));
        if (t is null) return null;
        t = Trim(t);
        return t.Length == 0 ? null : t;
    }

    public static string? Attr(Jx? v, string name)
    {
        if (v is null || v.IsString) return null;
        var key = name;
        foreach (var (n, value) in v.Attrs)
            if (n == key) return value;
        return null;
    }

    /// <summary>子の名前と並び (Object.entries から属性と #text を外したもの)</summary>
    public static IEnumerable<(string Name, List<Jx> Items)> Entries(Jx? v) => v is null || v.IsString ? [] : v.Kids;

    /// <summary>子孫の要素を順にたどる (属性と文字は飛ばす)</summary>
    public static IEnumerable<(string Name, Jx Value)> Descendants(Jx? v)
    {
        foreach (var (name, items) in Entries(v))
            foreach (var c in items)
            {
                yield return (name, c);
                foreach (var d in Descendants(c)) yield return d;
            }
    }

    /// <summary>JS の Math.round</summary>
    public static double Round(double x) => Math.Floor(x + 0.5);

    public static double Parse(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
}

/// <summary>読めない形式の電文 (呼ぶ側が原文を残して記録する)</summary>
public sealed class JmaFormatException(string message) : Exception(message);

/// <summary>Atom のフィードの 1 件。Code は種別 (ファイル名の `_VXSE53_` の部分。読めなければ空)</summary>
public sealed record FeedEntry(string Id, string Url, string Updated, string Title, string Code);

/// <summary>地震・津波・火山・お知らせの電文を読む (jma-xml.ts)</summary>
public static partial class JmaXml
{
    public static readonly IReadOnlyDictionary<string, string> StatusOf = new Dictionary<string, string>
    {
        ["通常"] = "normal",
        ["訓練"] = "training",
        ["試験"] = "test",
    };

    public static string InfoTypeOf(string? v) => v == "取消" ? "取消" : v == "訂正" ? "訂正" : "発表";

    /// <summary>文字を XML の文字・属性の値に入れられるようにする (JSON から電文の XML に戻すとき)</summary>
    public static string EscapeXml(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    /// <summary>「震度６弱」や `6-`、「震度５弱以上未入電」を震度の階級に</summary>
    public static string? ReadIntensity(string? value)
    {
        if (value is null) return null;
        var v = Jmx.Trim(value);
        if (Intensity.Is(v)) return v;
        if (v.Contains("未入電", StringComparison.Ordinal)) return Intensity.Unreceived;
        var m = IntensityPattern().Match(v);
        if (!m.Success) return null;
        var i = "１２３４５６７".IndexOf(m.Groups[1].Value, StringComparison.Ordinal) + 1;
        var n = i > 0 ? i.ToString(CultureInfo.InvariantCulture) : m.Groups[1].Value;
        var s = m.Groups[2].Value == "弱" ? "-" : m.Groups[2].Value == "強" ? "+" : "";
        var o = n + s;
        return Intensity.Is(o) ? o : null;
    }

    [GeneratedRegex("震度([１-７1-7])([弱強]?)")]
    private static partial Regex IntensityPattern();

    /// <summary>
    /// `jmx_eb:Coordinate` (ISO 6709) の `+39.0+140.9-10000/` を緯度・経度・深さに。
    /// 深さはメートルで、下向きが負。`+0` は「ごく浅い」。深さが無ければ「深さ不明」。空なら震源不明
    /// </summary>
    public static (double Lat, double Lon, double? DepthKm)? ReadCoordinate(string? value)
    {
        var m = CoordinatePattern().Match(Jmx.Trim(value ?? ""));
        if (!m.Success) return null;
        double? depth = m.Groups[3].Success ? -Jmx.Parse(m.Groups[3].Value) / 1000 : null;
        return (Jmx.Parse(m.Groups[1].Value), Jmx.Parse(m.Groups[2].Value), depth is { } d ? Math.Max(0, d) : null);
    }

    [GeneratedRegex(@"^([+-][0-9]+(?:\.[0-9]+)?)([+-][0-9]+(?:\.[0-9]+)?)([+-][0-9]+)?/\z")]
    private static partial Regex CoordinatePattern();

    sealed record Earthquake(string? OriginTime, Hypocenter? Hypocenter, MaybeNull? Magnitude, string? MagnitudeText);

    static Earthquake ReadEarthquake(Jx? body)
    {
        var eq = Jmx.Child(body, "Earthquake");
        if (eq is null) return new(null, null, null, null);
        var area = Jmx.At(eq, "Hypocenter/Area");
        // 度分の座標 (type="震源位置（度分）") ではなく、度の座標を読む
        var coords = Jmx.Children(area, "jmx_eb:Coordinate");
        var coord = coords.Find(c => Jmx.Attr(c, "type") is null) ?? coords.FirstOrDefault();
        var name = Jmx.TextAt(area, "Name");
        Hypocenter? hypocenter = null;
        if (name is not null)
        {
            var c = ReadCoordinate(Jmx.Text(coord));
            hypocenter = new Hypocenter { Name = name, Lat = c?.Lat, Lon = c?.Lon, DepthKm = c?.DepthKm };
        }
        var mag = Jmx.Child(eq, "jmx_eb:Magnitude");
        var raw = Jmx.Text(mag);
        var n = raw is null ? double.NaN : Jmx.Number(raw);
        return new(
            Jmx.TextAt(eq, "OriginTime"),
            hypocenter,
            mag is null ? null : double.IsFinite(n) ? new MaybeNull(n) : MaybeNull.Null,
            Jmx.Attr(mag, "description"));
    }

    static (string? MaxInt, List<AreaIntensity> Areas, List<StationIntensity> Stations) ReadObservation(Jx? body)
    {
        var obs = Jmx.At(body, "Intensity/Observation");
        var areas = new List<AreaIntensity>();
        var stations = new List<StationIntensity>();
        foreach (var pref in Jmx.Children(obs, "Pref"))
        {
            var prefName = Jmx.TextAt(pref, "Name");
            foreach (var area in Jmx.Children(pref, "Area"))
            {
                var i = ReadIntensity(Jmx.TextAt(area, "MaxInt")) ?? ReadIntensity(Jmx.TextAt(area, "Condition"));
                var name = Jmx.TextAt(area, "Name");
                if (i is not null && name is not null)
                    areas.Add(new AreaIntensity { Code = Jmx.TextAt(area, "Code"), Name = name, Pref = prefName, Int = i });
                foreach (var city in Jmx.Children(area, "City"))
                    foreach (var st in Jmx.Children(city, "IntensityStation"))
                    {
                        var sInt = ReadIntensity(Jmx.TextAt(st, "Int"));
                        var sName = Jmx.TextAt(st, "Name");
                        if (sInt is not null && sName is not null)
                            stations.Add(new StationIntensity { Code = Jmx.TextAt(st, "Code"), Name = sName, Pref = prefName, Int = sInt });
                    }
            }
        }
        return (ReadIntensity(Jmx.TextAt(obs, "MaxInt")), areas, stations);
    }

    /// <summary>長周期地震動に関する観測情報の観測 (Body/Intensity/Observation。都道府県・地域・観測点の 3 段)</summary>
    static (string? MaxInt, string MaxLg, int? Category, List<AreaLongPeriod> Areas, List<StationLongPeriod> Stations) ReadLongPeriod(Jx? body)
    {
        var obs = Jmx.At(body, "Intensity/Observation");
        static string? Lg(string? v) => LgClass.Is(v) ? v : null;
        var areas = new List<AreaLongPeriod>();
        var stations = new List<StationLongPeriod>();
        foreach (var pref in Jmx.Children(obs, "Pref"))
        {
            var prefName = Jmx.TextAt(pref, "Name");
            foreach (var area in Jmx.Children(pref, "Area"))
            {
                var name = Jmx.TextAt(area, "Name");
                var areaLg = Lg(Jmx.TextAt(area, "MaxLgInt"));
                if (name is not null && areaLg is not null)
                    areas.Add(new AreaLongPeriod { Code = Jmx.TextAt(area, "Code"), Name = name, Pref = prefName, Lg = areaLg, MaxInt = ReadIntensity(Jmx.TextAt(area, "MaxInt")) });
                foreach (var st in Jmx.Children(area, "IntensityStation"))
                {
                    var sName = Jmx.TextAt(st, "Name");
                    var sLg = Lg(Jmx.TextAt(st, "LgInt"));
                    var sva = Jmx.Number(Jmx.TextAt(st, "Sva"));
                    if (sName is not null && sLg is not null)
                        stations.Add(new StationLongPeriod
                        {
                            Name = sName,
                            Pref = prefName,
                            Area = name,
                            Lg = sLg,
                            Int = ReadIntensity(Jmx.TextAt(st, "Int")),
                            Sva = double.IsFinite(sva) ? sva : null,
                        });
                }
            }
        }
        var category = Jmx.Number(Jmx.TextAt(obs, "LgCategory"));
        return (
            ReadIntensity(Jmx.TextAt(obs, "MaxInt")),
            Lg(Jmx.TextAt(obs, "MaxLgInt")) ?? "0",
            category is 1 or 2 or 3 or 4 ? (int)category : null,
            areas,
            stations);
    }

    static List<string> ReadComments(Jx? body)
    {
        var c = Jmx.Child(body, "Comments");
        var o = new List<string>();
        foreach (var name in (string[])["ForecastComment", "VarComment"])
            foreach (var el in Jmx.Children(c, name))
            {
                var t = Jmx.TextAt(el, "Text");
                if (t is not null) o.AddRange(t.Split('\n').Where(s => Jmx.Trim(s).Length > 0));
            }
        var free = Jmx.TextAt(c, "FreeFormComment");
        if (free is not null) o.Add(free);
        return o;
    }

    /// <summary>警報等情報要素／津波警報・注意報・予報 のコード。知らないコードは名前で見る</summary>
    public static string TsunamiGrade(string? code, string name)
    {
        switch (code)
        {
            case "52" or "53": return "major";
            case "51": return "warning";
            case "62": return "watch";
            case "71" or "72" or "73": return "forecast";
            case "00" or "50" or "60": return "none";
        }
        if (name.Contains("解除", StringComparison.Ordinal) || name.Contains("なし", StringComparison.Ordinal)) return "none";
        if (name.Contains("大津波警報", StringComparison.Ordinal)) return "major";
        if (name.Contains("津波警報", StringComparison.Ordinal)) return "warning";
        if (name.Contains("注意報", StringComparison.Ordinal)) return "watch";
        if (name.Contains("予報", StringComparison.Ordinal)) return "forecast";
        return "none";
    }

    static List<TsunamiArea>? ReadTsunamiForecast(Jx? body)
    {
        var fc = Jmx.At(body, "Tsunami/Forecast");
        if (fc is null) return null;
        var o = new List<TsunamiArea>();
        foreach (var item in Jmx.Children(fc, "Item"))
        {
            var name = Jmx.TextAt(item, "Area/Name");
            var kind = Jmx.At(item, "Category/Kind");
            var kindName = Jmx.TextAt(kind, "Name") ?? "";
            if (name is null) continue;
            var fh = Jmx.Child(item, "FirstHeight");
            var height = Jmx.At(item, "MaxHeight/jmx_eb:TsunamiHeight");
            var desc = Jmx.Attr(height, "description");
            o.Add(new TsunamiArea
            {
                Code = Jmx.TextAt(item, "Area/Code"),
                Name = name,
                Grade = TsunamiGrade(Jmx.TextAt(kind, "Code"), kindName),
                KindName = kindName,
                Immediate = Jmx.TextAt(fh, "Condition") == "ただちに津波来襲と予測" ? true : null,
                ArrivalTime = Jmx.TextAt(fh, "ArrivalTime"),
                Condition = Jmx.TextAt(fh, "Condition"),
                // 高さの説明が無いか空なら、条件 (「高い」など) に落とす
                MaxHeightText = string.IsNullOrEmpty(desc) ? Jmx.TextAt(item, "MaxHeight/Condition") : desc,
            });
        }
        return o;
    }

    static List<TsunamiObservation> ReadTsunamiObservation(Jx? body, bool offshore)
    {
        var obs = Jmx.At(body, "Tsunami/Observation");
        var o = new List<TsunamiObservation>();
        foreach (var item in Jmx.Children(obs, "Item"))
        {
            var area = Jmx.TextAt(item, "Area/Name");
            foreach (var st in Jmx.Children(item, "Station"))
            {
                var station = Jmx.TextAt(st, "Name");
                if (station is null) continue;
                var desc = Jmx.Attr(Jmx.At(st, "MaxHeight/jmx_eb:TsunamiHeight"), "description");
                o.Add(new TsunamiObservation
                {
                    Area = area,
                    Station = station,
                    Offshore = offshore,
                    ArrivalTime = Jmx.TextAt(st, "FirstHeight/ArrivalTime"),
                    Initial = Jmx.TextAt(st, "FirstHeight/Initial"),
                    MaxHeightText = string.IsNullOrEmpty(desc) ? null : desc,
                    Condition = Jmx.TextAt(st, "MaxHeight/Condition") ?? Jmx.TextAt(st, "FirstHeight/Condition"),
                });
            }
        }
        return o;
    }

    static readonly string[] QuakeCodes = ["VXSE51", "VXSE52", "VXSE53", "VXSE61"];
    static readonly string[] AdvisoryCodes = ["VYSE50", "VYSE51", "VYSE52", "VYSE60", "VZSE40", "VXSE56", "VXSE60"];

    /// <summary>地震回数に関する情報 (VXSE60) の期間ごとの回数と、次の発表の予定</summary>
    static (List<EarthquakeCount>? Counts, string? Next) ReadEarthquakeCount(Jx? body) => (
        [.. Jmx.Children(Jmx.Child(body, "EarthquakeCount"), "Item").Select(item => new EarthquakeCount
        {
            Type = Jmx.Attr(item, "type") ?? "",
            Start = Jmx.TextAt(item, "StartTime"),
            End = Jmx.TextAt(item, "EndTime"),
            Number = (int?)Jmx.Num(Jmx.TextAt(item, "Number")),
            Felt = (int?)Jmx.Num(Jmx.TextAt(item, "FeltNumber")),
        })],
        Jmx.TextAt(body, "NextAdvisory"));

    /// <summary>降灰予報 (定時・速報・詳細)</summary>
    static bool IsAshCode(string c) => c is "VFVO53" or "VFVO54" or "VFVO55";

    static readonly string[] AshTarget = ["降灰予報（対象火山）", "火山灰予報（対象火山）"];
    static readonly string[] AshCities = ["降灰予報（対象市町村等）", "火山灰予報（対象市町村等）"];

    /// <summary>
    /// 種別ごとの、対象の火山と対象の市町村等の VolcanoInfo の type。
    /// 降灰予報は令和 8 年 11 月の資料で「火山灰予報」に名前が変わる予定 (提供の時期は未定) なので、どちらも読む
    /// </summary>
    static readonly Dictionary<string, (string[] Target, string[] Cities)> VolcanoInfoTypes = new()
    {
        ["VFVO50"] = (["噴火警報・予報（対象火山）"], ["噴火警報・予報（対象市町村等）"]),
        ["VFVO51"] = (["火山の状況に関する解説情報（対象火山）"], []),
        ["VFVO52"] = (["噴火に関する火山観測報"], []),
        ["VFVO53"] = (AshTarget, AshCities),
        ["VFVO54"] = (AshTarget, AshCities),
        ["VFVO55"] = (AshTarget, AshCities),
        ["VFVO56"] = (["噴火速報"], ["噴火速報（対象市町村等）"]),
        ["VFVO60"] = (["推定噴煙流向報"], []),
    };

    /// <summary>
    /// 警戒の段 (噴火警戒レベル) を種類のコードから取る種別。ほかの種別の種類のコード (降灰予報の 06〜08・
    /// 観測報の 51 爆発・52 噴火など) は警報の種類ではないので段にしない
    /// </summary>
    static readonly HashSet<string> Leveled = ["VFVO50", "VFVO51", "VFVO56"];

    /// <summary>噴煙 (VolcanoObservation/ColorPlume)。電文の説明の文のまま</summary>
    static VolcanoPlume? ReadPlume(Jx? body)
    {
        var plume = Jmx.At(body, "VolcanoObservation/ColorPlume");
        if (plume is null) return null;
        string? Desc(string name)
        {
            var el = Jmx.Child(plume, name);
            return Jmx.Attr(el, "description") ?? Jmx.TextAt(el, "#text");
        }
        var o = new VolcanoPlume
        {
            Height = Desc("jmx_eb:PlumeHeightAboveCrater"),
            SeaLevel = Desc("jmx_eb:PlumeHeightAboveSeaLevel"),
            Direction = Desc("jmx_eb:PlumeDirection"),
        };
        return !string.IsNullOrEmpty(o.Height) || !string.IsNullOrEmpty(o.SeaLevel) || !string.IsNullOrEmpty(o.Direction) ? o : null;
    }

    /// <summary>
    /// 降灰予報の範囲の多角形 (`jmx_eb:Polygon`。`+31.5946+130.6400/+31.5902+130.6600/…/`) を [経度, 緯度] の並びに。
    /// 点は電文のまま (度)。閉じていなければ閉じる。点が 3 つに満たないものは捨てる
    /// </summary>
    public static List<double[]> ReadAshPolygon(string? value)
    {
        var pts = new List<double[]>();
        foreach (var s in (value ?? "").Split('/'))
        {
            var m = AshPointPattern().Match(Jmx.Trim(s));
            if (!m.Success) continue;
            var lat = Jmx.Parse(m.Groups[1].Value);
            var lon = Jmx.Parse(m.Groups[2].Value);
            if (double.IsFinite(lat) && double.IsFinite(lon)) pts.Add([lon, lat]);
        }
        if (pts.Count < 3) return [];
        var (a, z) = (pts[0], pts[^1]);
        if (a[0] != z[0] || a[1] != z[1]) pts.Add([a[0], a[1]]);
        return pts;
    }

    [GeneratedRegex(@"^([+-][0-9]+(?:\.[0-9]+)?)([+-][0-9]+(?:\.[0-9]+)?)")]
    private static partial Regex AshPointPattern();

    [GeneratedRegex(Jmx.Ws + "+")]
    private static partial Regex Spaces();

    /// <summary>降灰予報の範囲 (`Body/AshInfos/AshInfo`)。範囲が無ければ空</summary>
    static List<AshWindow> ReadAshWindows(Jx? body)
    {
        var o = new List<AshWindow>();
        foreach (var info in Jmx.Children(Jmx.Child(body, "AshInfos"), "AshInfo"))
        {
            var areas = new List<AshArea>();
            foreach (var item in Jmx.Children(info, "Item"))
            {
                var kind = Jmx.Child(item, "Kind");
                var name = Jmx.TextAt(kind, "Name");
                var prop = Jmx.Child(kind, "Property");
                var polygons = Jmx.Children(prop, "jmx_eb:Polygon").Select(p => ReadAshPolygon(Jmx.Text(p))).Where(p => p.Count > 0).ToList();
                if (name is null || polygons.Count == 0) continue;
                var size = Jmx.Child(prop, "Size");
                var dist = Jmx.Child(prop, "Distance");
                var sizeText = Jmx.Text(size) is { } st ? Jmx.Trim(st) : null;
                var distText = Jmx.Text(dist) is { } dt ? Jmx.Trim(dt) : null;
                var dir = Jmx.Child(prop, "jmx_eb:PlumeDirection");
                areas.Add(new AshArea
                {
                    Name = name,
                    Code = Jmx.TextAt(kind, "Code"),
                    Size = string.IsNullOrEmpty(sizeText) ? null : Jmx.Trim($"{sizeText} {Jmx.Attr(size, "unit") ?? ""}"),
                    Polygons = polygons,
                    Direction = Jmx.Attr(dir, "description") ?? Jmx.TextAt(dir, "#text"),
                    Distance = string.IsNullOrEmpty(distText) ? null : Jmx.Trim($"{distText} {Jmx.Attr(dist, "unit") ?? ""}"),
                });
            }
            if (areas.Count == 0) continue;
            var label = Jmx.Attr(info, "type") ?? "";
            if (label.StartsWith("予報", StringComparison.Ordinal)) label = label[2..];
            o.Add(new AshWindow
            {
                Label = Jmx.Trim(Spaces().Replace(label, "")),
                Start = Jmx.TextAt(info, "StartTime"),
                End = Jmx.TextAt(info, "EndTime"),
                Areas = areas,
            });
        }
        return o;
    }

    /// <summary>
    /// 火山の位置 (`+3624.38+13831.38+2568/`)。緯度・経度は「度分」(36 度 24.38 分) で、最後は標高 (m)。
    /// 度で書かれていても (小数点の前が 2〜3 桁) 読む
    /// </summary>
    public static (double Lat, double Lon)? ReadVolcanoCoordinate(string? value)
    {
        var m = VolcanoCoordinatePattern().Match(Jmx.Trim(value ?? ""));
        if (!m.Success) return null;
        static double Deg(string sign, string v, int degDigits)
        {
            var parts = v.Split('.');
            var i = parts[0];
            var frac = parts.Length > 1 ? parts[1] : null;
            var n = i.Length > degDigits
                ? Jmx.Parse(i[..^2]) + Jmx.Parse(i[^2..] + (string.IsNullOrEmpty(frac) ? "" : "." + frac)) / 60
                : Jmx.Parse(v);
            return (sign == "-" ? -1 : 1) * Jmx.Round(n * 1000) / 1000;
        }
        return (Deg(m.Groups[1].Value, m.Groups[2].Value, 2), Deg(m.Groups[3].Value, m.Groups[4].Value, 3));
    }

    [GeneratedRegex(@"^([+-])([0-9]+(?:\.[0-9]+)?)([+-])([0-9]+(?:\.[0-9]+)?)")]
    private static partial Regex VolcanoCoordinatePattern();

    sealed record VolcanoRead
    {
        public required List<VolcanoArea> Volcanoes { get; init; }
        public VolcanoWarning? Warning { get; init; }
        public required List<string> Cities { get; init; }
        public required List<string> CityCodes { get; init; }
        public List<VolcanoAsh>? Ash { get; init; }
        public string? EventTime { get; init; }
        public string? ContentHeadline { get; init; }
        public string? Activity { get; init; }
        public string? Prevention { get; init; }
        public string? NextAdvisory { get; init; }
        public string? Appendix { get; init; }
        public VolcanoPlume? Plume { get; init; }
        public string? Observation { get; init; }
    }

    static VolcanoRead ReadVolcano(Jx? body, string code)
    {
        var infos = Jmx.Children(body, "VolcanoInfo");
        Jx? OfType(string[] types) => infos.Find(i => types.Contains(Jmx.Attr(i, "type") ?? ""));
        var (targetTypes, cityTypes) = VolcanoInfoTypes[code];
        var target = OfType(targetTypes);
        var cityInfo = OfType(cityTypes);
        var leveled = Leveled.Contains(code);
        var volcanoes = new List<VolcanoArea>();
        foreach (var item in Jmx.Children(target, "Item"))
        {
            var kind = Jmx.Child(item, "Kind");
            var kindCode = Jmx.TextAt(kind, "Code");
            foreach (var area in Jmx.Children(Jmx.Child(item, "Areas"), "Area"))
            {
                var name = Jmx.TextAt(area, "Name");
                var areaCode = Jmx.TextAt(area, "Code");
                if (name is null || areaCode is null) continue;
                var pos = ReadVolcanoCoordinate(Jmx.Text(Jmx.Child(area, "Coordinate")));
                volcanoes.Add(new VolcanoArea
                {
                    Code = areaCode,
                    Name = name,
                    Lat = pos?.Lat,
                    Lon = pos?.Lon,
                    Kind = Jmx.TextAt(kind, "Name") ?? "",
                    KindCode = kindCode,
                    Condition = Jmx.TextAt(kind, "Condition"),
                    LastKind = Jmx.TextAt(item, "LastKind/Name"),
                    Level = leveled ? Volcanoes.Level(kindCode) : null,
                });
            }
        }
        var cityItems = Jmx.Children(cityInfo, "Item");
        static List<string> Names(Jx? item, string key) =>
            [.. Jmx.Children(Jmx.Child(item, "Areas"), "Area").Select(a => Jmx.TextAt(a, key)).OfType<string>()];
        var cities = cityItems.SelectMany(i => Names(i, "Name")).Distinct().ToList();
        var cityCodes = cityItems.SelectMany(i => Names(i, "Code")).Distinct().ToList();
        var wKind = Jmx.Child(cityItems.FirstOrDefault(), "Kind");
        var warningName = Jmx.TextAt(wKind, "Name");
        var content = Jmx.Child(body, "VolcanoInfoContent");
        return new VolcanoRead
        {
            Volcanoes = volcanoes,
            Warning = code == "VFVO50" && warningName is not null
                ? new VolcanoWarning { Name = warningName, Code = Jmx.TextAt(wKind, "Code"), Condition = Jmx.TextAt(wKind, "Condition") }
                : null,
            Cities = cities,
            CityCodes = cityCodes,
            Ash = IsAshCode(code)
                ? [.. cityItems.Select(item => (item, name: Jmx.TextAt(item, "Kind/Name"))).Where(x => x.name is not null)
                    .Select(x => new VolcanoAsh { Name = x.name!, Code = Jmx.TextAt(x.item, "Kind/Code"), Cities = Names(x.item, "Name"), CityCodes = Names(x.item, "Code") })]
                : null,
            EventTime = Jmx.TextAt(Jmx.At(target, "Item/EventTime"), "EventDateTime") ?? Jmx.TextAt(Jmx.At(body, "VolcanoObservation/EventTime"), "EventDateTime"),
            ContentHeadline = Jmx.TextAt(content, "VolcanoHeadline"),
            Activity = Jmx.TextAt(content, "VolcanoActivity"),
            Prevention = Jmx.TextAt(content, "VolcanoPrevention"),
            NextAdvisory = Jmx.TextAt(content, "NextAdvisory"),
            Appendix = Jmx.TextAt(content, "Appendix"),
            Plume = ReadPlume(body),
            Observation = Jmx.TextAt(body, "VolcanoObservation/OtherObservation"),
        };
    }

    /// <summary>フィードから取る電文の種別。知らない種別は取らない (帯域を使わない)</summary>
    public static readonly IReadOnlySet<string> WantedCodes = new HashSet<string>(
        [.. QuakeCodes, "VTSE41", "VTSE51", "VTSE52", .. AdvisoryCodes, "VXSE62", .. Volcanoes.Codes]);

    /// <summary>電文の根 (Report)・Control・Head・Body と、どの種別にも共通の値</summary>
    internal sealed record Envelope(Jx Report, Jx? Control, Jx? Head, Jx? Body, string Status, string ReportedAt);

    internal static Envelope Open(string xml)
    {
        var doc = Jx.Parse(xml);
        var report = Jmx.Child(doc, "Report");
        if (report is null || report.IsString) throw new JmaFormatException("Report 要素がありません");
        var control = Jmx.Child(report, "Control");
        var head = Jmx.Child(report, "Head");
        var body = Jmx.Child(report, "Body");
        var status = StatusOf.GetValueOrDefault(Jmx.TextAt(control, "Status") ?? "", "test");
        var reportedAt = Jmx.TextAt(head, "ReportDateTime") ?? throw new JmaFormatException("ReportDateTime がありません");
        return new(report, control, head, body, status, reportedAt);
    }

    /// <summary>
    /// 電文 1 通を読む。code は種別 (フィードのリンクのファイル名から取ったもの)。
    /// 読めない形式なら例外を投げる (呼ぶ側が原文を残して記録する)
    /// </summary>
    public static List<Normalized> ParseJmaXml(string xml, string code)
    {
        var (_, control, head, body, status, reportedAt) = Open(xml);
        var infoType = InfoTypeOf(Jmx.TextAt(head, "InfoType"));
        var headline = Jmx.TextAt(head, "Headline/Text");
        // 原因の地震が複数のとき、地震識別番号は空白で区切った並びで来る (xs:list)
        var eventIds = Spaces().Split(Jmx.TextAt(head, "EventID") ?? "").Where(s => s.Length > 0).ToList();
        var title = Jmx.TextAt(head, "Title") ?? Jmx.TextAt(control, "Title") ?? code;

        if (QuakeCodes.Contains(code))
        {
            var kind = code switch
            {
                "VXSE51" => "scale",
                "VXSE52" => "hypocenter",
                "VXSE61" => "update",
                _ => title.Contains("遠地", StringComparison.Ordinal) ? "foreign" : "detail",
            };
            var obs = ReadObservation(body);
            var eq = ReadEarthquake(body);
            var r = new QuakeReport
            {
                Kind = kind,
                Code = code,
                Source = "jma",
                InfoType = infoType,
                ReportedAt = reportedAt,
                Headline = headline,
                TargetTime = Jmx.TextAt(head, "TargetDateTime"),
                OriginTime = eq.OriginTime,
                Hypocenter = eq.Hypocenter,
                Magnitude = eq.Magnitude,
                MagnitudeText = eq.MagnitudeText,
                MaxInt = obs.MaxInt,
                Areas = obs.Areas,
                Stations = obs.Stations,
                Comments = ReadComments(body),
            };
            return [new QuakeItem(eventIds.FirstOrDefault(), status, r)];
        }

        if (code is "VTSE41" or "VTSE51" or "VTSE52")
            return
            [
                new TsunamiItem(new TsunamiReport
                {
                    Code = code,
                    Source = "jma",
                    EventIds = eventIds,
                    Status = status,
                    InfoType = infoType,
                    ReportedAt = reportedAt,
                    Headline = headline,
                    Areas = code == "VTSE52" ? null : ReadTsunamiForecast(body),
                    Observations = ReadTsunamiObservation(body, code == "VTSE52"),
                }),
            ];

        if (AdvisoryCodes.Contains(code))
        {
            var info = Jmx.Child(body, "EarthquakeInfo");
            var eventId = eventIds.FirstOrDefault() ?? reportedAt;
            var counts = code == "VXSE60" ? ReadEarthquakeCount(body) : default;
            return
            [
                new AdvisoryItem(new Advisory
                {
                    Id = $"{code}-{eventId}",
                    Code = code,
                    EventId = eventId,
                    Title = title,
                    SerialName = Jmx.TextAt(info, "InfoSerial/Name"),
                    Status = status,
                    InfoType = infoType,
                    ReportedAt = reportedAt,
                    Headline = headline ?? "",
                    // 地震回数に関する情報は、本文の代わりに付加文がある
                    Text = Jmx.TextAt(info, "Text") ?? Jmx.TextAt(body, "Text") ?? Jmx.TextAt(body, "Comments/FreeFormComment") ?? "",
                    Counts = counts.Counts,
                    Next = counts.Next,
                    Cancelled = false,
                    UpdatedAt = "",
                }),
            ];
        }

        if (code == "VXSE62")
        {
            var eventId = eventIds.FirstOrDefault() ?? throw new JmaFormatException("EventID がありません");
            var serial = Jmx.Number(Jmx.TextAt(head, "Serial"));
            var eq = ReadEarthquake(body);
            var lp = ReadLongPeriod(body);
            return
            [
                new LongPeriodItem(new LongPeriodReport
                {
                    EventId = eventId,
                    Status = status,
                    InfoType = infoType,
                    ReportedAt = reportedAt,
                    Serial = double.IsFinite(serial) && serial > 0 ? (int)serial : null,
                    Headline = headline,
                    OriginTime = eq.OriginTime,
                    Hypocenter = eq.Hypocenter,
                    Magnitude = eq.Magnitude,
                    MagnitudeText = eq.MagnitudeText,
                    MaxInt = lp.MaxInt,
                    MaxLg = lp.MaxLg,
                    Category = lp.Category,
                    Areas = lp.Areas,
                    Stations = lp.Stations,
                    Url = JmaUrl(Jmx.TextAt(body, "Comments/URI")),
                }),
            ];
        }

        if (Volcanoes.Codes.Contains(code))
        {
            var v = ReadVolcano(body, code);
            var joined = string.Join("-", v.Volcanoes.Select(a => a.Code));
            var eventId = eventIds.FirstOrDefault() is { Length: > 0 } e ? e : joined.Length > 0 ? joined : reportedAt;
            var volcano = new Volcano
            {
                Id = $"{code}-{eventId}-{Jmx.Digits14(reportedAt)}",
                Code = code,
                EventId = eventId,
                Status = status,
                InfoType = infoType,
                ReportedAt = reportedAt,
                EventTime = v.EventTime,
                // 「火山名 浅間山 噴火警報（火口周辺）」の前置きと空白 (全角の空白も \s に入る) を詰める
                Title = Jmx.Trim(Spaces().Replace(VolcanoNamePrefix().Replace(title, "", 1), " ")),
                Headline = headline ?? v.ContentHeadline ?? "",
                Volcanoes = v.Volcanoes,
                Warning = v.Warning,
                Cities = v.Cities,
                CityCodes = v.CityCodes,
                Activity = v.Activity,
                Prevention = v.Prevention,
                NextAdvisory = v.NextAdvisory,
                Appendix = v.Appendix,
                ValidUntil = Jmx.TextAt(head, "ValidDateTime"),
                Ash = v.Ash,
                Plume = v.Plume,
                Observation = v.Observation,
                Cancelled = false,
                UpdatedAt = "",
            };
            return [new VolcanoItem(volcano, IsAshCode(code) ? ReadAshWindows(body) : null)];
        }

        return [new OtherItem(code)];
    }

    [GeneratedRegex("^火山名" + Jmx.Ws + "+")]
    private static partial Regex VolcanoNamePrefix();

    /// <summary>高頻度・長期フィード (Atom) を読む。新しい順に並んでいる</summary>
    public static List<FeedEntry> ParseFeed(string xml)
    {
        var feed = Jmx.Child(Jx.Parse(xml), "feed");
        var o = new List<FeedEntry>();
        foreach (var e in Jmx.Children(feed, "entry"))
        {
            var id = Jmx.TextAt(e, "id");
            var url = Jmx.Attr(Jmx.Children(e, "link").FirstOrDefault(), "href") ?? id;
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(url)) continue;
            var m = FeedCodePattern().Match(url);
            o.Add(new FeedEntry(id, url, Jmx.TextAt(e, "updated") ?? "", Jmx.TextAt(e, "title") ?? "", m.Success ? m.Groups[1].Value : ""));
        }
        return o;
    }

    [GeneratedRegex(@"_([A-Z]{4}[0-9]{2})_[^/]*\.xml\z")]
    private static partial Regex FeedCodePattern();

    /// <summary>電文の中のリンクは、気象庁のサイトのものだけを使う (画面でリンクにするため)</summary>
    static string? JmaUrl(string? v)
    {
        if (string.IsNullOrEmpty(v) || !Uri.TryCreate(v, UriKind.Absolute, out var u)) return null;
        return u.Scheme == "https" && (u.Host == "www.data.jma.go.jp" || u.Host == "www.jma.go.jp") ? u.AbsoluteUri : null;
    }
}
