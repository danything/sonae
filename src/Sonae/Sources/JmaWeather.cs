using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>
/// 気象庁防災情報 XML の気象の電文 (随時 extra.xml・その他 other.xml・定時 regular.xml のフィード) を、正規化したモデルに読む
/// (src/lib/server/sources/jma-weather.ts。docs/design.md の 2.8)。読み方の部品は JmaXml と同じ。
/// 仕様: 技術資料の解説資料 (気象警報・注意報 (Ｒ０６)、記録的短時間大雨情報、気象解説情報形式、竜巻注意情報、
/// 指定河川洪水予報、一般報 (熱中症警戒アラート)、台風解析・予報情報電文 (新形式))
/// </summary>
public static partial class JmaWeather
{
    /// <summary>
    /// 報ごとの情報の種別。土砂災害警戒情報 (VXWW50) は「レベル４土砂災害危険警報」として VPWW56 に入り、
    /// VXWW50 は経過措置の電文 (令和 10 年度に廃止予定) なので取らない (二重になる)
    /// </summary>
    static string? InfoKindOf(string code)
    {
        if (code == "VPOA50") return "rain";
        if (code == "VPBS50") return "bosai";
        if (code == "VPHW50") return "tornado";
        if (code == "VPFT50") return "heat";
        if (FloodCode().IsMatch(code)) return "flood";
        if (TyphoonCode().IsMatch(code)) return "typhoon";
        // 気象解説情報は新しい形式 (VPxJ51) だけ。前の形式 (VPZJ50・VPCJ50・VPFJ50) は同じ中身で、令和 10 年度に廃止の予定
        if (code is "VPZJ51" or "VPCJ51" or "VPFJ51") return "commentary";
        // 潮位も新しい形式 (VMCJ53〜55) だけ。前の形式の潮位情報 (VMCJ50〜52) は令和 10 年度に廃止の予定
        if (TideCode().IsMatch(code)) return "tide";
        if (code is "VPZI50" or "VPCI50") return "climate";
        if (code == "VPAW51") return "earlyClimate";
        return null;
    }

    [GeneratedRegex(@"^VXKO(5[0-9]|[6-8][0-9])\z")]
    private static partial Regex FloodCode();

    [GeneratedRegex(@"^VPTW6[0-5]\z")]
    private static partial Regex TyphoonCode();

    [GeneratedRegex(@"^VMCJ5[3-5]\z")]
    private static partial Regex TideCode();

    [GeneratedRegex(@"^VPTA5[0-5]\z")]
    private static partial Regex ProbabilityCode();

    static List<string> Lines(string? s) =>
        [.. (s ?? "").Split('\n').Select(Jmx.TrimEnd).Where(l => Jmx.Trim(l).Length > 0)];

    static IEnumerable<(string Name, List<Jx> Items)> Parts(Jx? prop) => Jmx.Entries(prop).Where(e => e.Name.EndsWith("Part", StringComparison.Ordinal));

    /// <summary>
    /// 1 つの地域・地点の、時刻 (refID) の値。値の部品 (`…Part`) に文 (Sentence) があればそれを、
    /// 無ければ要素の説明の文 (description) を「、」でつなぐ。「値なし」は出さない
    /// </summary>
    static string ValueAt(Jx? item, string refId)
    {
        var o = new List<string>();
        foreach (var kind in Jmx.Children(item, "Kind"))
            foreach (var prop in Jmx.Children(kind, "Property"))
                foreach (var (_, part) in Parts(prop))
                    foreach (var p in part)
                    {
                        var hits = Jmx.Descendants(p).Where(x => Jmx.Attr(x.Value, "refID") == refId).ToList();
                        if (hits.Count == 0) continue;
                        if (Jmx.TextAt(p, "Sentence") is { } sentence)
                        {
                            o.Add(sentence);
                            continue;
                        }
                        foreach (var (_, el) in hits)
                        {
                            // 満潮・干潮の時刻のように、時刻 (refID) の付いた並び (Sequence) が文を持つもの
                            if (Jmx.TextAt(el, "Sentence") is { } s)
                            {
                                o.Add(s);
                                continue;
                            }
                            if (Jmx.Attr(el, "condition") == "値なし") continue;
                            var d = Jmx.Attr(el, "description") ?? (Jmx.Text(el) is { } t ? Jmx.Trim(t) : null);
                            if (!string.IsNullOrEmpty(d)) o.Add(d);
                        }
                    }
        return string.Join("、", o);
    }

    /// <summary>地域か地点の名前 (`Area/Name`・`Station/Name`)</summary>
    static string? PlaceOf(Jx? item) =>
        Jmx.TextAt(item, "Area/Name") ?? Jmx.TextAt(item, "Station/Name") ??
        string.Join("、", Jmx.Children(Jmx.Child(item, "Areas"), "Area").Select(a => Jmx.TextAt(a, "Name")).OfType<string>());

    /// <summary>
    /// 解説の情報の本文を節に分けて読む (気象解説情報形式・天候情報・早期天候情報)。電文の文を言い換えず、順もそのまま。
    /// - 文だけの節は、Property の Type か Text の type を見出しにする
    /// - 時系列の節は、時刻ごとの解説の文の下に、地域・地点ごとの値を、全角の空白で字下げして「地域 値」で並べる
    /// </summary>
    static List<WeatherSection> ReadSections(Jx? body)
    {
        var o = new List<WeatherSection>();
        void Push(string title, List<string> add)
        {
            if (add.Count == 0) return;
            if (o.Count > 0 && o[^1].Title == title) o[^1].Lines.AddRange(add);
            else o.Add(new WeatherSection { Title = title, Lines = [.. add] });
        }
        foreach (var infos in Jmx.Children(body, "MeteorologicalInfos"))
        {
            var infosType = Jmx.Attr(infos, "type") ?? "";
            foreach (var mi in Jmx.Children(infos, "MeteorologicalInfo"))
                foreach (var item in Jmx.Children(mi, "Item"))
                {
                    var place = PlaceOf(item);
                    foreach (var kind in Jmx.Children(item, "Kind"))
                        foreach (var prop in Jmx.Children(kind, "Property"))
                        {
                            var type = Jmx.TextAt(prop, "Type") ?? infosType;
                            // 天候情報の本文は Text の type (概況・今後の見通し・防災事項) を見出しにする。ほかは Type
                            // (「副振動の実況」) を見出しにする。気象要素 (表の名前) の文は解説の文と重なるので出さない
                            foreach (var t in Jmx.Children(prop, "Text"))
                            {
                                var label = Jmx.Attr(t, "type");
                                if (type != "本文" && label == "気象要素") continue;
                                var title = type == "本文" ? (!string.IsNullOrEmpty(label) && label != "本文" ? label : infosType) : type;
                                Push(title, Lines(Jmx.Text(t)));
                            }
                            // 地点ごとの観測の文 (潮位の気象解説情報の「１９日１２時２０分ごろ 約８０センチ」)
                            if (!string.IsNullOrEmpty(place))
                                foreach (var (name, part) in Parts(prop))
                                    if (name != "ClimateValuesPart")
                                        foreach (var p in part)
                                            if (Jmx.TextAt(p, "Sentence") is { } s)
                                                Push(type, [$"　{place}　{s}"]);
                            // 早期天候情報の「かなりの高温」などの文
                            foreach (var (name, el) in Jmx.Descendants(prop))
                                if (name == "jmx_eb:Text") Push(type, Lines(Jmx.Text(el)));
                            // 天候情報の地点ごとの値 (平均気温・降水量と平年差・平年比)
                            var values = Jmx.Children(prop, "ClimateValuesPart").SelectMany(p => Jmx.Descendants(p).SelectMany(x =>
                            {
                                var v = Jmx.Text(x.Value) is { } tx ? Jmx.Trim(tx) : null;
                                var ty = Jmx.Attr(x.Value, "type");
                                return !string.IsNullOrEmpty(v) && !string.IsNullOrEmpty(ty) ? [$"{ty} {v}{Jmx.Attr(x.Value, "unit") ?? ""}"] : Array.Empty<string>();
                            })).ToList();
                            if (values.Count > 0 && !string.IsNullOrEmpty(place)) Push(type, [$"　{place}　{string.Join("、", values)}"]);
                        }
                }
            foreach (var tsi in Jmx.Children(infos, "TimeSeriesInfo"))
            {
                var ids = Jmx.Children(Jmx.Child(tsi, "TimeDefines"), "TimeDefine")
                    .Select(d => (Id: Jmx.Attr(d, "timeId") ?? "", Name: Jmx.TextAt(d, "Name"))).ToList();
                var items = Jmx.Children(tsi, "Item");
                List<string> Texts(string type, string? @ref = null) =>
                    [.. items.SelectMany(item => Jmx.Children(Jmx.Child(Jmx.Child(item, "Kind"), "Property"), "Text")
                        .SelectMany(t => Jmx.Attr(t, "type") == type && (@ref is null || Jmx.Attr(t, "refID") == @ref) ? Lines(Jmx.Text(t)) : []))];
                var head = items.FirstOrDefault();
                var title = Texts("気象要素").FirstOrDefault() ?? Jmx.TextAt(head, "Kind/Property/Type") ?? infosType;
                var add = Texts("解説");
                var places = items.Where(i => !string.IsNullOrEmpty(PlaceOf(i))).ToList();
                foreach (var d in ids)
                {
                    var comment = Texts("時系列解説", d.Id);
                    var values = places.SelectMany(i =>
                    {
                        var v = ValueAt(i, d.Id);
                        return v.Length > 0 ? [$"　{PlaceOf(i)}　{v}"] : Array.Empty<string>();
                    }).ToList();
                    if (comment.Count == 0 && values.Count == 0) continue;
                    if (comment.Count > 0) add.AddRange(comment);
                    else if (!string.IsNullOrEmpty(d.Name)) add.Add(d.Name);
                    add.AddRange(values);
                    add.AddRange(Texts("時系列補足", d.Id));
                }
                add.AddRange(Texts("補足"));
                Push(title, add);
            }
        }
        return o;
    }

    static IEnumerable<string> Range(string prefix, int from, int to) => Enumerable.Range(from, to - from + 1).Select(i => $"{prefix}{i}");

    /// <summary>早期注意情報 (警報級の可能性)。定時のフィード (regular.xml) に載る</summary>
    static readonly string[] OutlookCodes = ["VPFD61", "VPFW60"];

    /// <summary>気象のフィードから取る種別</summary>
    public static readonly IReadOnlySet<string> WeatherCodes = new HashSet<string>(
    [
        .. Warnings.Codes, "VPOA50", "VPBS50", "VPHW50", "VPFT50", .. Range("VXKO", 50, 89), .. Range("VPTW", 60, 65),
        "VPZJ51", "VPCJ51", "VPFJ51", "VMCJ53", "VMCJ54", "VMCJ55", "VPZI50", "VPCI50", "VPAW51", .. OutlookCodes, .. Range("VPTA", 50, 55),
    ]);

    /// <summary>その時点の状態をまるごと持つ種別 (府県予報区ごとに、いちばん新しい電文だけを取る)</summary>
    public static readonly IReadOnlySet<string> WeatherSnapshotCodes = new HashSet<string>([.. Warnings.Codes, .. OutlookCodes]);

    /// <summary>Item の中の Kind (1 つの Item に幾つも並ぶことがある。その他の注意報など)</summary>
    static (List<WarningKind> Active, List<WarningKind> Released) ReadKinds(Jx? item)
    {
        var active = new List<WarningKind>();
        var released = new List<WarningKind>();
        foreach (var kind in Jmx.Children(item, "Kind"))
        {
            var code = Jmx.TextAt(kind, "Code");
            var name = Jmx.TextAt(kind, "Name");
            var status = Jmx.TextAt(kind, "Status") ?? "";
            // 「発表警報・注意報はなし」は Name と Code が無い
            if (code is null || name is null) continue;
            var k = new WarningKind { Code = code, Name = name, Level = Warnings.Level(code), Status = status };
            if (status == "解除") released.Add(k);
            else if (k.Level > 0) active.Add(k);
        }
        return (active, released);
    }

    static (List<CodeName> Offices, List<WarningArea> Areas, List<WarningArea> Released) ReadWarning(Jx? body)
    {
        var warnings = Jmx.Children(body, "Warning");
        Jx? OfType(string t) => warnings.Find(w => Jmx.Attr(w, "type") == $"気象警報・注意報（{t}）");
        var offices = new List<CodeName>();
        foreach (var item in Jmx.Children(OfType("府県予報区等"), "Item"))
            if (Jmx.TextAt(item, "Area/Code") is { } code && Jmx.TextAt(item, "Area/Name") is { } name)
                offices.Add(new CodeName { Code = code, Name = name });
        // 同じ市町村等が幾つかの Item に分かれて来ても、1 つにまとめる
        var areas = new List<WarningArea>();
        var released = new List<WarningArea>();
        static void Add(List<WarningArea> m, string code, string name, List<WarningKind> kinds)
        {
            if (kinds.Count == 0) return;
            var a = m.Find(x => x.Code == code);
            if (a is null)
            {
                a = new WarningArea { Code = code, Name = name, Kinds = [] };
                m.Add(a);
            }
            foreach (var k in kinds)
                if (!a.Kinds.Exists(x => x.Code == k.Code)) a.Kinds.Add(k);
        }
        foreach (var item in Jmx.Children(OfType("市町村等"), "Item"))
        {
            var code = Jmx.TextAt(item, "Area/Code");
            var name = Jmx.TextAt(item, "Area/Name");
            if (code is null || name is null) continue;
            var k = ReadKinds(item);
            Add(areas, code, name, k.Active);
            Add(released, code, name, k.Released);
        }
        return (offices, areas, released);
    }

    /// <summary>Headline/Information の地域 (Areas/Area の Code と Name)。「なし」の Kind の地域は入れない。同じコードは 1 つにまとめる</summary>
    static List<CodeName> HeadlineAreas(Jx? head)
    {
        var o = new List<CodeName>();
        foreach (var info in Jmx.Children(Jmx.Child(head, "Headline"), "Information"))
            foreach (var item in Jmx.Children(info, "Item"))
            {
                if (Jmx.TextAt(item, "Kind/Condition") == "なし") continue;
                foreach (var a in Jmx.Children(Jmx.Child(item, "Areas"), "Area"))
                    if (Jmx.TextAt(a, "Code") is { } code && Jmx.TextAt(a, "Name") is { } name && !o.Exists(x => x.Code == code))
                        o.Add(new CodeName { Code = code, Name = name });
            }
        return o;
    }

    static int OutlookRank(string? r) => r == "高" ? 2 : r == "中" ? 1 : 0;

    /// <summary>
    /// 早期注意情報 (警報級の可能性) の地域ごとの、現象ごと・日ごとの段。時間帯 (明日までは 6 時間ごと) は
    /// 日本時間の暦日にまとめ、その日のいちばん高い段を採る。高・中だけを持ち、「なし」と値なしは持たない
    /// </summary>
    static List<OutlookArea> ReadOutlook(Jx? body)
    {
        var o = new List<OutlookArea>();
        foreach (var infos in Jmx.Children(body, "MeteorologicalInfos"))
            foreach (var tsi in Jmx.Children(infos, "TimeSeriesInfo"))
            {
                // 時刻は +09:00 で来るので、先頭の 10 字が日本時間の日付
                var dates = new Dictionary<string, string>();
                foreach (var d in Jmx.Children(Jmx.Child(tsi, "TimeDefines"), "TimeDefine"))
                    dates[Jmx.Attr(d, "timeId") ?? ""] = Jmx.Head(Jmx.TextAt(d, "DateTime") ?? "", 10);
                foreach (var item in Jmx.Children(tsi, "Item"))
                {
                    var code = Jmx.TextAt(item, "Area/Code");
                    var name = Jmx.TextAt(item, "Area/Name");
                    if (code is null || name is null) continue;
                    var kinds = new List<OutlookKind>();
                    foreach (var kind in Jmx.Children(item, "Kind"))
                    {
                        var prop = Jmx.Child(kind, "Property");
                        var type = Jmx.TextAt(prop, "Type") ?? "";
                        var best = new List<(string Date, string Rank)>();
                        foreach (var r in Jmx.Children(Jmx.Child(prop, "PossibilityRankOfWarningPart"), "jmx_eb:PossibilityRankOfWarning"))
                        {
                            var rank = Jmx.Text(r) is { } t ? Jmx.Trim(t) : null;
                            var date = dates.GetValueOrDefault(Jmx.Attr(r, "refID") ?? "");
                            if ((rank != "高" && rank != "中") || string.IsNullOrEmpty(date)) continue;
                            var i = best.FindIndex(b => b.Date == date);
                            if (i < 0) best.Add((date, rank));
                            else if (OutlookRank(rank) > OutlookRank(best[i].Rank)) best[i] = (date, rank);
                        }
                        if (best.Count > 0)
                            kinds.Add(new OutlookKind
                            {
                                Name = type.EndsWith("の警報級の可能性", StringComparison.Ordinal) ? type[..^"の警報級の可能性".Length] : type,
                                Days = [.. best.OrderBy(b => b.Date, StringComparer.Ordinal).Select(b => new OutlookDay { Date = b.Date, Rank = b.Rank })],
                            });
                    }
                    o.Add(new OutlookArea { Code = code, Name = name, Kinds = kinds });
                }
            }
        return o;
    }

    /// <summary>
    /// 指定河川洪水予報の水位観測所ごとの実況と予想の水位 (解説資料の「水位・流量情報」)。
    /// 基準観測所は Warning の Item の Stations にある観測所 (主文で名前の出るもの)。
    /// 基準の水位は AdditionalInfo の FloodForecastAddition の Criteria (有効のものだけ)
    /// </summary>
    static List<RiverStation> ReadStations(Jx? body)
    {
        var baseCodes = Jmx.Children(Jmx.Children(body, "Warning").Find(w => Jmx.Attr(w, "type") == "指定河川洪水予報"), "Item")
            .SelectMany(i => Jmx.Children(Jmx.Child(i, "Stations"), "Station"))
            .Select(s => Jmx.TextAt(s, "Code")).OfType<string>().ToHashSet();
        var criteria = new Dictionary<string, List<RiverCriterion>>();
        foreach (var part in Jmx.Children(Jmx.At(body, "AdditionalInfo/FloodForecastAddition"), "HydrometricStationPart"))
        {
            if (Jmx.TextAt(part, "Area/Code") is not { } code) continue;
            criteria[code] = [.. Jmx.Children(Jmx.Child(part, "Criteria"), "jmx_eb:WaterLevel").SelectMany(w =>
                Jmx.Attr(w, "type") is { Length: > 0 } name && Jmx.Num(Jmx.Text(w)) is { } m && Jmx.Attr(w, "condition") != "無効"
                    ? [new RiverCriterion { Name = name, M = m }]
                    : Array.Empty<RiverCriterion>())];
        }
        var o = new List<RiverStation>();
        foreach (var info in Jmx.Children(body, "MeteorologicalInfos"))
        {
            if (Jmx.Attr(info, "type") != "水位・流量情報") continue;
            foreach (var series in Jmx.Children(info, "TimeSeriesInfo"))
            {
                var times = new Dictionary<string, (string Time, string Label)>();
                foreach (var d in Jmx.Children(Jmx.Child(series, "TimeDefines"), "TimeDefine"))
                    if (Jmx.Attr(d, "timeId") is { Length: > 0 } id && Jmx.TextAt(d, "DateTime") is { } time)
                        times[id] = (time, Jmx.TextAt(d, "Name") ?? "");
                foreach (var item in Jmx.Children(series, "Item"))
                {
                    var code = Jmx.TextAt(item, "Station/Code");
                    var name = Jmx.TextAt(item, "Station/Name");
                    if (code is null || name is null || o.Exists(s => s.Code == code)) continue;
                    var levels = new List<RiverLevel>();
                    foreach (var kind in Jmx.Children(item, "Kind"))
                    {
                        var prop = Jmx.Child(kind, "Property");
                        if (Jmx.TextAt(prop, "Type") != "水位") continue;
                        foreach (var w in Jmx.Children(Jmx.Child(prop, "WaterLevelPart"), "jmx_eb:WaterLevel"))
                        {
                            if (Jmx.Attr(w, "type") != "水位") continue;
                            if (!times.TryGetValue(Jmx.Attr(w, "refID") ?? "", out var t)) continue;
                            var m = Jmx.Attr(w, "unit") == "m" ? Jmx.Num(Jmx.Text(w)) : null;
                            levels.Add(new RiverLevel { Time = t.Time, Label = t.Label, M = m });
                        }
                    }
                    if (levels.Count == 0) continue;
                    o.Add(new RiverStation
                    {
                        Name = name,
                        Code = code,
                        Location = Jmx.TextAt(item, "Station/Location"),
                        Base = baseCodes.Contains(code),
                        Levels = levels,
                        Criteria = criteria.GetValueOrDefault(code) ?? [],
                    });
                }
            }
        }
        // 基準観測所を先に (ほかは電文の順のまま)
        return [.. o.Where(s => s.Base), .. o.Where(s => !s.Base)];
    }

    /// <summary>フィードのリンクの `_<種別>_<6 桁>.xml` (末尾) の 6 桁</summary>
    static string? OfficeOfUrl(string url, string code)
    {
        var tail = $"_{code}_";
        if (url.Length < tail.Length + 10 || !url.EndsWith(".xml", StringComparison.Ordinal)) return null;
        var start = url.Length - 4 - 6;
        if (!url.AsSpan(start - tail.Length, tail.Length).SequenceEqual(tail)) return null;
        var digits = url.Substring(start, 6);
        return digits.All(c => c is >= '0' and <= '9') ? digits : null;
    }

    [GeneratedRegex("早期注意情報[^\\n\\r\\u2028\\u2029]*\\z")]
    private static partial Regex OutlookTitleTail();

    /// <summary>
    /// 電文 1 通を読む。code は種別 (フィードのリンクのファイル名から取ったもの)。url はフィードのリンク
    /// (早期注意情報の府県予報区のコードがファイル名の後ろにある)。読めない形式なら例外を投げる
    /// </summary>
    public static List<Normalized> ParseWeatherXml(string xml, string code, string? url = null)
    {
        var (_, control, head, body, status, reportedAt) = JmaXml.Open(xml);
        var headline = Jmx.TextAt(head, "Headline/Text") ?? "";
        var title = Jmx.TextAt(head, "Title") ?? Jmx.TextAt(control, "Title") ?? code;
        var suffix = status == "normal" ? "" : $"-{status}";

        if (Warnings.Codes.Contains(code))
        {
            var w = ReadWarning(body);
            var office = w.Offices.FirstOrDefault() ?? throw new JmaFormatException("府県予報区がありません");
            return
            [
                new WarningItem(new WeatherWarning
                {
                    Id = $"{code}-{office.Code}{suffix}",
                    Code = code,
                    Office = office,
                    Status = status,
                    // R06 には取消が無い (発表と訂正だけ)。訂正も置き換え
                    InfoType = Jmx.TextAt(head, "InfoType") == "訂正" ? "訂正" : "発表",
                    ReportedAt = reportedAt,
                    Title = title,
                    Headline = headline,
                    Areas = w.Areas,
                    Released = w.Released,
                    UpdatedAt = "",
                }),
            ];
        }

        if (OutlookCodes.Contains(code))
        {
            var areas = ReadOutlook(body);
            // 府県予報区のコードはフィードのファイル名の後ろ (`_VPFD61_130000.xml`)。無ければ (fixture など) 最初の地域
            var officeCode = (url is null ? null : OfficeOfUrl(url, code)) ?? areas.FirstOrDefault()?.Code;
            if (string.IsNullOrEmpty(officeCode)) throw new JmaFormatException("府県予報区がありません");
            // 「香川県早期注意情報（明後日まで）」の前の部分
            var officeName = OutlookTitleTail().Replace(title, "", 1);
            return
            [
                new OutlookItem(new WarningOutlook
                {
                    Id = $"{code}-{officeCode}{suffix}",
                    Code = code,
                    Office = new CodeName { Code = officeCode, Name = officeName.Length > 0 ? officeName : officeCode },
                    Status = status,
                    ReportedAt = reportedAt,
                    Title = title,
                    // 時刻は +09:00 で来るので、先頭の 10 字が日本時間の日付
                    Dates = [.. Jmx.Descendants(body).Where(x => x.Name == "TimeDefine")
                        .Select(x => Jmx.Head(Jmx.TextAt(x.Value, "DateTime") ?? "", 10)).Where(d => d.Length > 0)
                        .Distinct().Order(StringComparer.Ordinal)],
                    Areas = areas,
                    UpdatedAt = "",
                }),
            ];
        }

        // 台風の暴風域に入る確率。一覧には並べず、台風の詳しい内容に出す (docs/design.md の 2.8)
        if (ProbabilityCode().IsMatch(code))
        {
            var (p, eventId) = JmaTyphoon.ReadTyphoonProbability(head, body, status, reportedAt);
            if (string.IsNullOrEmpty(eventId)) throw new JmaFormatException("EventID がありません");
            return [new TyphoonProbItem(JmaXml.InfoTypeOf(Jmx.TextAt(head, "InfoType")), p with { Series = $"typhoon-{eventId}{suffix}" })];
        }

        if (InfoKindOf(code) is not { } kind) return [new OtherItem(code)];

        var eventIdText = Jmx.TextAt(head, "EventID");
        var hAreas = HeadlineAreas(head);
        // 一連の情報の鍵。記録的短時間大雨情報・府県気象防災速報の EventID は「第 1 号の日時_当該号の日時」
        // なので前半だけ。竜巻注意情報は EventID が空なので、発表細分 (府県予報区) のコードで分ける
        var key = kind is "rain" or "bosai" ? eventIdText?.Split('_')[0] : kind == "tornado" ? hAreas.FirstOrDefault()?.Code : eventIdText;
        // 鍵が取れない報は、ほかの報と結ばない (取消・訂正で関係のない報に触らない)
        var series = string.IsNullOrEmpty(key) ? $"{code}{Jmx.Digits14(reportedAt)}" : key;
        var firstKind = Jmx.At(head, "Headline/Information/Item/Kind");
        var tags = string.Join("・", Jmx.Children(Jmx.Child(head, "Headline"), "Information")
            .Where(i => Jmx.Attr(i, "type") == "情報タグ")
            .SelectMany(i => Jmx.Children(i, "Item"))
            .Select(i => Jmx.TextAt(i, "Kind/Condition")).OfType<string>());
        var note = Warnings.NoteKinds.Contains(kind);
        // 府県気象防災速報・気象解説情報・潮位の気象解説情報は情報タグ、早期天候情報は条件の文
        var kindName = kind is "bosai" or "commentary" or "tide"
            ? (tags.Length > 0 ? tags : null)
            : kind == "earlyClimate" ? Jmx.TextAt(firstKind, "Condition")
            : kind == "climate" ? null
            : Jmx.TextAt(firstKind, "Name");
        // 府県気象防災速報の「記録雨」は記録的短時間大雨情報 (VPOA50) と同じ中身 (経過措置の間は両方が出る)。
        // 二重に並べないよう、記録雨だけの速報は取らない。取消は情報タグが無くても取る
        if (kind == "bosai" && Jmx.TextAt(head, "InfoType") != "取消" && (kindName is null || kindName == "記録雨"))
            return [new OtherItem(code)];
        List<CodeName> infoAreas = hAreas;
        // 天候情報は見出しに地域が無く、本文の対象の地域 (TargetArea) だけ
        if (hAreas.Count == 0 && kind == "climate")
        {
            var a = Jmx.Child(body, "TargetArea");
            infoAreas = Jmx.TextAt(a, "Code") is { } c && Jmx.TextAt(a, "Name") is { } n ? [new CodeName { Code = c, Name = n }] : [];
        }
        var info = new WeatherInfo
        {
            Id = $"{code}-{series}-{Jmx.Digits14(reportedAt)}{suffix}",
            Kind = kind,
            Code = code,
            Series = $"{kind}-{series}{suffix}",
            Status = status,
            InfoType = JmaXml.InfoTypeOf(Jmx.TextAt(head, "InfoType")),
            ReportedAt = reportedAt,
            ValidUntil = Jmx.TextAt(head, "ValidDateTime"),
            Title = title,
            Headline = headline,
            Text = kind == "heat"
                ? Jmx.Text(Jmx.Children(Jmx.Child(body, "Comment"), "Text").Find(t => Jmx.Attr(t, "type") == "本文")) is { } tx ? Jmx.Trim(tx) : null
                : null,
            Level = kind == "flood" ? Warnings.FloodLevel(Jmx.TextAt(firstKind, "Code")) : null,
            KindName = kindName,
            Sections = note ? ReadSections(body) : null,
            Areas = infoAreas,
            Typhoon = kind == "typhoon" ? JmaTyphoon.ReadTyphoonNow(body) : null,
            TyphoonForecasts = kind == "typhoon" ? JmaTyphoon.ReadForecasts(body) : null,
            Stations = kind == "flood" ? ReadStations(body) : null,
            Cancelled = false,
            UpdatedAt = "",
        };
        return [new WeatherItem(info)];
    }
}
