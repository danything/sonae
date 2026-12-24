using System.Text.Json;
using Sonae.Model;
using static Sonae.Sources.JsJson;

namespace Sonae.Sources;

/// <summary>
/// P2P地震情報 API v2 の JSON (551 地震情報・552 津波予報・556 緊急地震速報 (警報)) を読む。
/// 仕様: P2P地震情報 API 仕様書 v2.3.0 (https://www.p2pquake.net/develop/json_api_v2/)。
/// 欠けた値は -200 (緯度・経度)・-1 (深さ・M・震度) で来るので、無いものとして扱う
/// </summary>
public static class P2pJson
{
    /// <summary>受けて扱う code。張り直したときの埋め直しもこれで絞る</summary>
    public static readonly int[] Codes = [551, 552, 556];

    static readonly Dictionary<int, string> Scales = new()
    {
        [10] = "1",
        [20] = "2",
        [30] = "3",
        [40] = "4",
        [45] = "5-",
        [46] = "5-?",
        [50] = "5+",
        [55] = "6-",
        [60] = "6+",
        [70] = "7",
    };

    static string? Scale(JsonElement v) =>
        Num(v) is { } d && Math.Abs(d) < int.MaxValue && Scales.TryGetValue((int)Math.Truncate(d), out var s) ? s : null;

    static readonly Dictionary<string, string> Kinds = new()
    {
        ["ScalePrompt"] = "scale",
        ["Destination"] = "hypocenter",
        ["ScaleAndDestination"] = "detail",
        ["DetailScale"] = "detail",
        ["Foreign"] = "foreign",
        ["Other"] = "other",
    };

    static readonly Dictionary<string, string> DomesticTsunami = new()
    {
        ["None"] = "この地震による津波の心配はありません。",
        ["Checking"] = "津波の有無を調査中です。",
        ["NonEffective"] = "若干の海面変動が予想されますが、被害の心配はありません。",
        ["Watch"] = "津波注意報を発表しています。",
        ["Warning"] = "津波予報を発表しています。",
    };

    static Hypocenter? HypocenterOf(JsonElement h)
    {
        if (Str(Get(h, "name")) is not { } name) return null;
        var lat = Num(Get(h, "latitude"));
        var lon = Num(Get(h, "longitude"));
        var depth = Num(Get(h, "depth"));
        var located = lat is > -200 && lon is not null;
        return new Hypocenter
        {
            Name = name,
            Lat = located ? lat : null,
            Lon = located ? lon : null,
            DepthKm = depth is >= 0 ? Math.Truncate(depth.Value) : null,
        };
    }

    static double? MagnitudeOf(JsonElement v) => Num(v) is >= 0 and var m ? m : null;

    static List<Normalized> Quake(JsonElement o)
    {
        var issue = Get(o, "issue");
        var eq = Get(o, "earthquake");
        if (Time.JstToIso(Text(Get(issue, "time"))) is not { } reportedAt) return [];
        var kind = Kinds.GetValueOrDefault(Str(Get(issue, "type")) ?? "", "other");
        var areas = new List<AreaIntensity>();
        var stations = new List<StationIntensity>();
        foreach (var p in Arr(Get(o, "points")))
        {
            var i = Scale(Get(p, "scale"));
            var name = Str(Get(p, "addr"));
            if (i is null || name is null) continue;
            var pref = Str(Get(p, "pref"));
            if (IsTrue(Get(p, "isArea"))) areas.Add(new AreaIntensity { Name = name, Pref = pref, Int = i });
            else stations.Add(new StationIntensity { Name = name, Pref = pref, Int = i });
        }
        var comments = new List<string>();
        if (DomesticTsunami.TryGetValue(Str(Get(eq, "domesticTsunami")) ?? "", out var tsunami)) comments.Add(tsunami);
        if (Str(Get(Get(o, "comments"), "freeFormComment")) is { } free) comments.Add(free);
        var h = Get(eq, "hypocenter");
        var report = new QuakeReport
        {
            Kind = kind,
            Source = "p2p",
            InfoType = "発表",
            ReportedAt = reportedAt,
            OriginTime = Time.JstToIso(Text(Get(eq, "time"))),
            Hypocenter = HypocenterOf(h),
            Magnitude = MagnitudeOf(Get(h, "magnitude")) is { } m ? new MaybeNull(m) : null,
            MaxInt = Scale(Get(eq, "maxScale")),
            Areas = areas,
            Stations = stations,
            Comments = comments,
        };
        return [new QuakeItem(null, "normal", report)];
    }

    static readonly Dictionary<string, string> Grades = new()
    {
        ["MajorWarning"] = "major",
        ["Warning"] = "warning",
        ["Watch"] = "watch",
    };

    static readonly Dictionary<string, string> GradeNames = new()
    {
        ["MajorWarning"] = "大津波警報",
        ["Warning"] = "津波警報",
        ["Watch"] = "津波注意報",
        ["Unknown"] = "種類不明",
    };

    static List<Normalized> Tsunami(JsonElement o)
    {
        if (Time.JstToIso(Text(Get(Get(o, "issue"), "time"))) is not { } reportedAt) return [];
        var areas = new List<TsunamiArea>();
        if (!IsTrue(Get(o, "cancelled")))
            foreach (var a in Arr(Get(o, "areas")))
            {
                if (Str(Get(a, "name")) is not { } name) continue;
                var g = Str(Get(a, "grade")) ?? "Unknown";
                var first = Get(a, "firstHeight");
                areas.Add(new TsunamiArea
                {
                    Name = name,
                    // 種類が分からないものは、軽く見せないよう注意報として扱う
                    Grade = Grades.GetValueOrDefault(g, "watch"),
                    KindName = GradeNames.GetValueOrDefault(g, g),
                    Immediate = IsTrue(Get(a, "immediate")) ? true : null,
                    ArrivalTime = Time.JstToIso(Text(Get(first, "arrivalTime"))),
                    Condition = Str(Get(first, "condition")),
                    MaxHeightText = Str(Get(Get(a, "maxHeight"), "description")),
                });
            }
        return
        [
            new TsunamiItem(new TsunamiReport
            {
                Code = "P2P552",
                Source = "p2p",
                EventIds = [],
                Status = "normal",
                InfoType = "発表",
                ReportedAt = reportedAt,
                Areas = areas,
                Observations = [],
            }),
        ];
    }

    static List<Normalized> Eew(JsonElement o)
    {
        var issue = Get(o, "issue");
        var eventId = Str(Get(issue, "eventId"));
        var serial = Number(Get(issue, "serial"));
        var issuedAt = Time.JstToIso(Text(Get(issue, "time")));
        if (eventId is null || !double.IsFinite(serial) || issuedAt is null) return [];
        var eq = Get(o, "earthquake");
        var h = Get(eq, "hypocenter");
        // 仮定震源要素の M (1.0) と深さ (10 km) は決まった値で、実際の値ではないので持たない (Wolfx と同じ)
        var assumed = Str(Get(eq, "condition")) == "仮定震源要素";
        var hypocenter = HypocenterOf(h);
        var (maxInt, maxIntOver, areaInts) = PredictedOf(Get(o, "areas"));
        return
        [
            new EewItem(new EewReport
            {
                Source = "p2p",
                EventId = eventId,
                Serial = (int)serial,
                IssuedAt = issuedAt,
                // P2P の 556 は緊急地震速報 (警報) だけを流す
                Kind = "warning",
                Final = false,
                Cancelled = IsTrue(Get(o, "cancelled")),
                Status = IsTrue(Get(o, "test")) ? "test" : "normal",
                Assumed = assumed,
                OriginTime = Time.JstToIso(Text(Get(eq, "originTime"))),
                Hypocenter = assumed && hypocenter is not null ? hypocenter with { DepthKm = null } : hypocenter,
                Magnitude = assumed ? null : MagnitudeOf(Get(h, "magnitude")),
                // 地域ごとの到達予測時刻 (areas[].arrivalTime) は読まない (docs/design.md の 5 章)
                WarnAreas = [.. Arr(Get(o, "areas")).Select(a => Str(Get(a, "name"))).OfType<string>()],
                MaxInt = maxInt,
                MaxIntOver = maxIntOver,
                AreaInts = areaInts,
                // serial は警報だけの数え方 (仕様書の例は serial 1 で、気象庁の記録ではその警報は第 7 報)
                WarningTelegram = true,
            }),
        ];
    }

    /// <summary>予測震度の値 (556 の scaleFrom・scaleTo)。-1 (不明)・0 (震度0) と、ほかの読めない値は null</summary>
    static string? PredictedScale(JsonElement v) => Scale(v) is { } i && Intensity.Is(i) ? i : null;

    /// <summary>
    /// 556 の地域ごとの予測震度 (scaleFrom が下限、scaleTo が上限。scaleTo の 99 は「〜程度以上」) と、最大予測震度。
    /// 556 に最大予測震度の項目は無いので、地域の上限のうち一番大きいものにする。近似なので、同じ報を Wolfx からも
    /// 受けたら Wolfx の電文の値で置き換える (Merge の PredictedFill)
    /// </summary>
    static (string? MaxInt, bool? MaxIntOver, List<PredictedArea>? AreaInts) PredictedOf(JsonElement v)
    {
        var areaInts = new List<PredictedArea>();
        foreach (var a in Arr(v))
        {
            var name = Str(Get(a, "name"));
            var from = PredictedScale(Get(a, "scaleFrom"));
            var over = Math.Truncate(Number(Get(a, "scaleTo"))) == 99;
            var to = over ? from : PredictedScale(Get(a, "scaleTo"));
            if (name is null || to is null) continue;
            areaInts.Add(new PredictedArea
            {
                Name = name,
                Upper = to,
                Lower = !over && from is not null && from != to ? from : null,
                Over = over ? true : null,
            });
        }
        if (areaInts.Count == 0) return (null, null, null);
        var top = areaInts.Aggregate((a, b) =>
            Intensity.Rank(b.Upper) > Intensity.Rank(a.Upper) || (b.Upper == a.Upper && b.Over == true && a.Over != true) ? b : a);
        return (top.Upper, top.Over == true ? true : null, areaInts);
    }

    /// <summary>P2P の 1 件を読む。扱わない code (感知情報など) は空の並び</summary>
    public static List<Normalized> Parse(JsonElement value)
    {
        // switch (o.code) は数の 551 などとだけ合う
        var code = Get(value, "code");
        if (code.ValueKind != JsonValueKind.Number || !code.TryGetDouble(out var c)) return [];
        return c switch
        {
            551 => Quake(value),
            552 => Tsunami(value),
            556 => Eew(value),
            _ => [],
        };
    }
}
