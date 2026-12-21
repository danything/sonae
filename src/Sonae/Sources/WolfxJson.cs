using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;
using static Sonae.Sources.JsJson;

namespace Sonae.Sources;

/// <summary>WebSocket の 1 通を読んだもの。Type は heartbeat / pong / eew / unknown</summary>
public sealed record WolfxMessage(string Type, EewReport? Report = null, string? Key = null);

/// <summary>読んだ報と、情報源の中での重複の除去の鍵</summary>
public sealed record WolfxKeyed(string Key, Normalized Item);

/// <summary>
/// Wolfx Open API の気象庁の緊急地震速報 (jma_eew)・地震情報の一覧 (jma_eqlist)・南海トラフ地震臨時情報など
/// (jma_special_eq)・津波の警報・注意報・予報 (jma_tsunami) を読む。
///
/// 仕様: Wolfx Open API 利用ガイド (https://wolfx.jp/docs/open-api) と公式の応答の例 (https://wolfx.jp/examples/jma_eew/)。
/// 日本語の文書が正で、英語の文書は 2026-11-25 まで WarnArea[].Type を違って書いていた。
///
/// 原文 (OriginalText) は読まない・残さない (中身は気象庁の電文で、配り直してよいと確かめられない。docs/design.md の 5 章)。
/// 最大予測震度 (MaxIntensity) と地域ごとの予測震度 (WarnArea[].Shindo1 が上限、Shindo2 が下限) は気象庁の値をそのまま読む。
/// 到達予測時刻 (Time・Arrive) は読まない
/// </summary>
public static partial class WolfxJson
{
    /// <summary>気象庁 XML の Status (JmaXml と同じ)</summary>
    static readonly Dictionary<string, string> IssueStatus = new()
    {
        ["通常"] = "normal",
        ["訓練"] = "training",
        ["試験"] = "test",
    };

    /// <summary>WarnArea のうち、keep に合う地域の名前 (Chiiki)</summary>
    static List<string> Names(JsonElement v, Func<JsonElement, bool> keep) =>
        [.. Arr(v).Where(keep).Select(a => Str(Get(a, "Chiiki"))).OfType<string>()];

    /// <summary>
    /// 警報の地域か (WarnArea[].Type)。実際の JSON と公式の例は「警報」「予報」で来る。
    /// 英語の文書は 2026-11-25 まで Warning・Forecast と書いていたので、そちらも受ける
    /// </summary>
    static bool IsWarningArea(JsonElement a) => Text(Get(a, "Type")) is "警報" or "Warning";

    /// <summary>
    /// 予測震度の 1 つの値 (「5弱」「5-」「４」)。「不明」や読めない値は null。文書には無いが、
    /// 「5弱以上」のように「以上」が付いて来たら over にする (気象庁の「〜程度以上」)。AXIS も同じ読み方
    /// </summary>
    public static (string Int, bool Over)? Predicted(string? v)
    {
        if (string.IsNullOrEmpty(v)) return null;
        var s = NfkcTrim(v);
        var over = s.EndsWith("以上", StringComparison.Ordinal);
        var i = WolfxShindo(over ? s[..^2] : s);
        return i is not null && Intensity.Is(i) ? (i, over) : null;
    }

    static (string Int, bool Over)? Predicted(JsonElement v) => Predicted(Str(v));

    /// <summary>WarnArea の地域ごとの予測震度。上限 (Shindo1) が読めない地域は除く</summary>
    static List<PredictedArea> PredictedAreas(JsonElement v)
    {
        var list = new List<PredictedArea>();
        foreach (var a in Arr(v))
        {
            var name = Str(Get(a, "Chiiki"));
            var upper = Predicted(Get(a, "Shindo1"));
            if (name is null || upper is not { } u) continue;
            var lower = Predicted(Get(a, "Shindo2"))?.Int;
            list.Add(new PredictedArea
            {
                Name = name,
                Upper = u.Int,
                Lower = lower is not null && lower != u.Int ? lower : null,
                Over = u.Over ? true : null,
            });
        }
        return list;
    }

    /// <summary>WebSocket の 1 通 (または HTTP の jma_eew.json) を読む</summary>
    public static WolfxMessage Parse(JsonElement o)
    {
        var type = Get(o, "type");
        if (Text(type) == "heartbeat") return new("heartbeat");
        if (Text(type) == "pong") return new("pong");
        // HTTP の jma_eew.json には type が無い
        if (type.ValueKind != JsonValueKind.Undefined && Text(type) != "jma_eew") return new("unknown");
        var eventId = Str(Get(o, "EventID"));
        var serial = Num(Get(o, "Serial"));
        var issuedAt = Time.JstToIso(Text(Get(o, "AnnouncedTime")));
        if (eventId is null || serial is not { } sn || issuedAt is null) return new("unknown");
        var issueStatus = IssueStatus.GetValueOrDefault(Str(Get(Get(o, "Issue"), "Status")) ?? "", "normal");
        var name = Str(Get(o, "Hypocenter"));
        var depth = Num(Get(o, "Depth"));
        // Magunitude は古い綴りで、同じ値 (いずれ無くなる)
        var magnitude = Num(Get(o, "Magnitude")) ?? Num(Get(o, "Magunitude"));
        // レベル法 (最大予測震度だけの速報) は震源が地方の名前だけで、M は 0、深さは 10 km の仮の値。
        // 仮定震源要素は M が 1.0、深さが 10 km の決まった値。M が 0 なのは値が無いときの互換の値
        // (Wolfx の文書、2026-11-15)。どれも実際の値ではないので、M と深さを持たない
        var level = Str(Get(o, "CodeType"))?.Contains("最大予測震度のみ", StringComparison.Ordinal) == true;
        var assumed = IsTrue(Get(o, "isAssumption")) || level;
        var placeholder = assumed || magnitude == 0;
        var cancelled = IsTrue(Get(o, "isCancel"));
        var max = Predicted(Get(o, "MaxIntensity"));
        var areaInts = PredictedAreas(Get(o, "WarnArea"));
        var report = new EewReport
        {
            Source = "wolfx",
            EventId = eventId,
            Serial = (int)sn,
            IssuedAt = issuedAt,
            Kind = IsTrue(Get(o, "isWarn")) ? "warning" : "forecast",
            Final = IsTrue(Get(o, "isFinal")),
            Cancelled = cancelled,
            Status = IsTrue(Get(o, "isTraining")) ? "training" : issueStatus,
            Assumed = assumed,
            OriginTime = Time.JstToIso(Text(Get(o, "OriginTime"))),
            Hypocenter = name is null ? null : new Hypocenter
            {
                Name = name,
                Lat = Num(Get(o, "Latitude")),
                Lon = Num(Get(o, "Longitude")),
                DepthKm = !placeholder && depth is >= 0 ? depth : null,
            },
            Magnitude = placeholder ? null : magnitude,
            WarnAreas = Names(Get(o, "WarnArea"), IsWarningArea),
            // 予報の地域も含めた全部の名前。通知の「住んでいる地域と現在地」の判定に使う
            Areas = Names(Get(o, "WarnArea"), _ => true),
            MaxInt = max?.Int,
            MaxIntOver = max is { Over: true } ? true : null,
            AreaInts = areaInts.Count > 0 ? areaInts : null,
        };
        return new("eew", report, $"{eventId}-{NumberText(sn)}{(cancelled ? "-cancel" : "")}");
    }

    /// <summary>地震情報の一覧の見出し (Title)。気象庁ホームページの地震情報の一覧と同じ見出しで来る。分からない見出しは「その他」</summary>
    static readonly Dictionary<string, string> EqKinds = new()
    {
        ["震度速報"] = "scale",
        ["震源に関する情報"] = "hypocenter",
        ["震源・震度情報"] = "detail",
        ["震源・震度に関する情報"] = "detail",
        ["遠地地震に関する情報"] = "foreign",
        ["顕著な地震の震源要素更新のお知らせ"] = "update",
    };

    /// <summary>「5弱」「5-」「５－」などを気象庁の XML の書き方 (5-) にする。読めなければ null</summary>
    public static string? WolfxShindo(string? v)
    {
        if (string.IsNullOrEmpty(v)) return null;
        var s = Trim(ShindoMinus().Replace(Nfkc(v), "-").Replace("強", "+", StringComparison.Ordinal));
        return Intensity.Is(s) ? s : null;
    }

    [GeneratedRegex("弱|−|－|ー")]
    private static partial Regex ShindoMinus();

    /// <summary>数字の文字列 (「3.4」「-12.5」) を数に。読めなければ null</summary>
    static double? Decimal(JsonElement v)
    {
        if (Str(v) is not { } raw) return null;
        var s = NfkcTrim(raw);
        return DecimalPattern().IsMatch(s) ? double.Parse(s, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"^-?[0-9]+(\.[0-9]+)?\z")]
    private static partial Regex DecimalPattern();

    /// <summary>「40km」「ごく浅い」。読めなければ null</summary>
    static double? DepthOf(JsonElement v)
    {
        if (Str(v) is not { } raw) return null;
        var s = NfkcTrim(raw);
        if (s == "ごく浅い") return 0;
        var m = DepthPattern().Match(s);
        return m.Success ? double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    // 空白は JS の \s と同じ字。大文字と小文字は並べて書く (k・m だけ)
    [GeneratedRegex("^([0-9]+)[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]*[kK][mM]\\z")]
    private static partial Regex DepthPattern();

    /// <summary>
    /// 地震情報の一覧 (jma_eqlist) を読む。一覧は気象庁の最新の 50 件 (No1〜No50、新しい順) を毎回まるごと持ち、
    /// 1 件は 1 つの地震のいまの姿 (続報が出ると同じ地震の行が書き換わる)。
    /// 発表の時刻が無いので受けた時刻を報の時刻にする。EventID は文書に無いが実際の JSON にある (あれば使い、無ければ発生の時刻で結ぶ)。
    /// 訓練・試験の印が無いので、P2P の 551 と同じく本番として持つ。古い順に並べて返す (Store に古い順に入れるため)
    /// </summary>
    public static List<WolfxKeyed> ParseEqlist(JsonElement o, string receivedAt)
    {
        var list = new List<WolfxKeyed>();
        for (var i = 50; i >= 1; i--)
        {
            var e = Get(o, $"No{i}");
            if ((Time.JstToIso(Text(Get(e, "time_full"))) ?? Time.JstToIso(Text(Get(e, "time")))) is not { } originTime) continue;
            var title = Str(Get(e, "Title")) ?? "";
            var name = Str(Get(e, "location"));
            var lat = Decimal(Get(e, "latitude"));
            var lon = Decimal(Get(e, "longitude"));
            var located = lat is not null && lon is not null;
            var info = Str(Get(e, "info"));
            var report = new QuakeReport
            {
                Kind = EqKinds.GetValueOrDefault(title, "other"),
                Source = "wolfx",
                InfoType = "発表",
                ReportedAt = receivedAt,
                OriginTime = originTime,
                Hypocenter = name is null ? null : new Hypocenter
                {
                    Name = name,
                    Lat = located ? lat : null,
                    Lon = located ? lon : null,
                    DepthKm = DepthOf(Get(e, "depth")),
                },
                Magnitude = Decimal(Get(e, "magnitude")) is { } m ? new MaybeNull(m) : null,
                MaxInt = WolfxShindo(Str(Get(e, "shindo"))),
                Areas = [],
                Stations = [],
                Comments = info is null ? [] : [info],
            };
            var eventId = Str(Get(e, "EventID"));
            // 中身が前と同じ行は鍵も同じになり、もう受けた鍵として捨てられる
            var sb = new StringBuilder("[");
            WriteString(sb, title);
            sb.Append(',');
            WriteString(sb, originTime);
            sb.Append(',');
            if (name is null) sb.Append("null");
            else WriteString(sb, name);
            foreach (var k in (string[])["magnitude", "shindo", "depth", "latitude", "longitude"])
            {
                sb.Append(',');
                Write(sb, Get(e, k));
            }
            sb.Append(',');
            if (info is null) sb.Append("null");
            else WriteString(sb, info);
            sb.Append(']');
            list.Add(new WolfxKeyed($"eqlist-{eventId ?? originTime}-{Wyhash.Hex(sb.ToString())}", new QuakeItem(eventId, "normal", report)));
        }
        return list;
    }

    /// <summary>南海トラフ・北海道・三陸沖の情報の電文の種別 (jma_special_eq の reports[].product)</summary>
    static readonly string[] SpecialProducts = ["VYSE50", "VYSE51", "VYSE52", "VYSE60"];

    /// <summary>報の status を発表・訂正・取消に。知らない値は「発表」</summary>
    static string InfoTypeOf(JsonElement v) => Str(v) switch
    {
        "issued" => "発表",
        "corrected" => "訂正",
        "cancelled" => "取消",
        _ => "発表",
    };

    /// <summary>訓練・試験の印が無いので、タイトルに「訓練」「試験」とあるものをそう扱う</summary>
    static string StatusOfTitle(string title) =>
        title.Contains("訓練", StringComparison.Ordinal) ? "training" : title.Contains("試験", StringComparison.Ordinal) ? "test" : "normal";

    /// <summary>文字列の並び (eventIds)。文字列でないものは外す</summary>
    static List<string> Strings(JsonElement v) => [.. Arr(v).Select(Str).OfType<string>()];

    /// <summary>
    /// 南海トラフ地震臨時情報など (jma_special_eq) を読む。気象庁 XML の VYSE50・51・52・60 の予備。電文の種別ごとに、いちばん新しい報だけが来る。
    /// お知らせの id は気象庁 XML と同じ &lt;種別&gt;-&lt;地震識別番号&gt; にし、XML と同じ報なら 1 つにまとめる。
    /// 見出しは来ないので空にする。訓練・試験の印は無いので、タイトルに「訓練」「試験」とあるものはそう扱う (本文の語では決めない)。
    /// 補足 (notice) は本文の後ろに、次の発表の予定 (next) はそのまま持つ。参考解説 (appendices) は読まない
    /// </summary>
    public static List<WolfxKeyed> ParseSpecialEq(JsonElement o)
    {
        var list = new List<WolfxKeyed>();
        foreach (var r in Arr(Get(o, "reports")))
        {
            if (Text(Get(r, "product")) is not { } code || !SpecialProducts.Contains(code)) continue;
            if (Str(Get(r, "time")) is not { } reportedAt || !double.IsFinite(Time.Parse(reportedAt))) continue;
            var infoType = InfoTypeOf(Get(r, "status"));
            var eventId = Strings(Get(r, "eventIds")).FirstOrDefault() ?? reportedAt;
            var title = Str(Get(r, "title")) ?? Str(Get(r, "kind")) ?? code;
            var text = string.Join("\n\n", new[] { Str(Get(r, "text")), Str(Get(r, "notice")) }.OfType<string>());
            list.Add(new WolfxKeyed($"special-{code}-{Str(Get(r, "id")) ?? reportedAt}-{infoType}", new AdvisoryItem(new Advisory
            {
                Id = $"{code}-{eventId}",
                Code = code,
                Source = "wolfx",
                EventId = eventId,
                Title = title,
                SerialName = Str(Get(r, "label")),
                Status = StatusOfTitle(title),
                InfoType = infoType,
                ReportedAt = reportedAt,
                Headline = "",
                Text = text,
                Next = Str(Get(r, "next")),
                // Store が埋める
                Cancelled = false,
                UpdatedAt = "",
            })));
        }
        return list;
    }

    /// <summary>津波警報等の種類のコード (areas[].kind) の名前。Wolfx の level と照らせる名前だけを持つ。知らないコードは level の名前にする</summary>
    static readonly Dictionary<string, string> TsunamiKindNames = new()
    {
        ["00"] = "津波なし",
        ["50"] = "警報解除",
        ["51"] = "津波警報",
        ["52"] = "大津波警報",
        ["53"] = "大津波警報：発表",
        ["60"] = "津波注意報解除",
        ["62"] = "津波注意報",
        ["71"] = "津波予報（若干の海面変動）",
        ["72"] = "津波予報（若干の海面変動）",
        ["73"] = "津波予報（若干の海面変動）",
    };

    static readonly Dictionary<string, string> TsunamiLevelNames = new()
    {
        ["major_warning"] = "大津波警報",
        ["warning"] = "津波警報",
        ["advisory"] = "津波注意報",
        ["forecast"] = "津波予報",
        ["cleared"] = "解除",
        ["none"] = "津波なし",
    };

    /// <summary>津波警報等の種類のコードと名前から区分 (JmaXml.TsunamiGrade と同じ)</summary>
    static string TsunamiGrade(string? code, string name) => code switch
    {
        "52" or "53" => "major",
        "51" => "warning",
        "62" => "watch",
        "71" or "72" or "73" => "forecast",
        "00" or "50" or "60" => "none",
        _ when name.Contains("解除", StringComparison.Ordinal) || name.Contains("なし", StringComparison.Ordinal) => "none",
        _ when name.Contains("大津波警報", StringComparison.Ordinal) => "major",
        _ when name.Contains("津波警報", StringComparison.Ordinal) => "warning",
        _ when name.Contains("注意報", StringComparison.Ordinal) => "watch",
        _ when name.Contains("予報", StringComparison.Ordinal) => "forecast",
        _ => "none",
    };

    /// <summary>
    /// 気象庁の津波情報 (jma_tsunami) を読む。P2P地震情報の 552 の予備。中身はいちばん新しい VTSE41 の全国の予報区。
    /// Wolfx が独自に決めた値 (status・reason・trusted・validUntil・lastKnown) は読まない。
    /// 予報区の並びが空の発表は捨てる (Wolfx は気象庁の有効期限が過ぎると予報区を空にして送る。空でも安全を意味しない)。
    /// 観測と本文は読まない (気象庁 XML で受ける)。訓練・試験はタイトルで決める。
    /// report.status は jma_special_eq と同じ語と見て読み、知らない値は「発表」にする
    /// </summary>
    public static List<WolfxKeyed> ParseTsunami(JsonElement o)
    {
        var r = Get(o, "report");
        if (Text(Get(r, "product")) != "VTSE41") return [];
        if (Str(Get(r, "time")) is not { } reportedAt || !double.IsFinite(Time.Parse(reportedAt))) return [];
        var infoType = InfoTypeOf(Get(r, "status"));
        var areas = new List<TsunamiArea>();
        foreach (var a in Arr(Get(o, "areas")))
        {
            if (Str(Get(a, "name")) is not { } name) continue;
            var kind = Str(Get(a, "kind"));
            var kindName = (kind is null ? null : TsunamiKindNames.GetValueOrDefault(kind))
                ?? TsunamiLevelNames.GetValueOrDefault(Str(Get(a, "level")) ?? "") ?? "";
            var first = Get(a, "firstWave");
            var max = Get(a, "maxWave");
            var condition = Str(Get(first, "condition"));
            areas.Add(new TsunamiArea
            {
                Code = Str(Get(a, "code")),
                Name = name,
                Grade = TsunamiGrade(kind, kindName),
                KindName = kindName,
                Immediate = condition == "ただちに津波来襲と予測" ? true : null,
                ArrivalTime = Str(Get(first, "time")),
                Condition = condition,
                MaxHeightText = Str(Get(max, "text")) ?? Str(Get(max, "condition")),
            });
        }
        if (infoType != "取消" && areas.Count == 0) return [];
        var title = Str(Get(r, "title")) ?? "";
        var key = $"tsunami-{Str(Get(r, "id")) ?? reportedAt}-{Wyhash.Hex(Digest(infoType, areas))}";
        return
        [
            new WolfxKeyed(key, new TsunamiItem(new TsunamiReport
            {
                Code = "VTSE41",
                Source = "wolfx",
                EventIds = Strings(Get(r, "eventIds")),
                Status = StatusOfTitle(title),
                InfoType = infoType,
                ReportedAt = reportedAt,
                Areas = infoType == "取消" ? [] : areas,
                Observations = [],
            })),
        ];
    }

    /// <summary>鍵に使う字。前の版 (Bun 版) の <c>JSON.stringify([infoType, areas])</c> と同じ字にして (鍵の順は TsunamiArea、無い値は書かない)、DB に入った鍵とそろえる</summary>
    static string Digest(string infoType, List<TsunamiArea> areas)
    {
        var sb = new StringBuilder("[");
        WriteString(sb, infoType);
        sb.Append(",[");
        for (var i = 0; i < areas.Count; i++)
        {
            var a = areas[i];
            if (i > 0) sb.Append(',');
            sb.Append('{');
            var first = true;
            void Field(string k, string? v)
            {
                if (v is null) return;
                if (!first) sb.Append(',');
                first = false;
                WriteString(sb, k);
                sb.Append(':');
                WriteString(sb, v);
            }
            Field("code", a.Code);
            Field("name", a.Name);
            Field("grade", a.Grade);
            Field("kindName", a.KindName);
            if (a.Immediate == true)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append("\"immediate\":true");
            }
            Field("arrivalTime", a.ArrivalTime);
            Field("condition", a.Condition);
            Field("maxHeightText", a.MaxHeightText);
            sb.Append('}');
        }
        sb.Append("]]");
        return sb.ToString();
    }
}
