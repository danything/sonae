using System.Text;
using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>
/// 台風の電文の、実況・予報・確率の読み方 (src/lib/server/sources/jma-typhoon.ts)。
/// 台風解析・予報情報 (VPTW60〜65) の実況と予報、台風の暴風域に入る確率 (VPTA50〜55)。
/// 値は電文のまま持ち、計算で予報を足したり変えたりしない (docs/design.md の 5 章)
/// </summary>
public static partial class JmaTyphoon
{
    /// <summary>「+29.2+127.1/」の緯度・経度</summary>
    static (double Lat, double Lon)? LatLon(Jx? v)
    {
        var m = LatLonPattern().Match(Jmx.Text(v) ?? "");
        return m.Success ? (Jmx.Parse(m.Groups[1].Value), Jmx.Parse(m.Groups[2].Value)) : null;
    }

    [GeneratedRegex(@"^([+-][0-9]+(?:\.[0-9]+)?)([+-][0-9]+(?:\.[0-9]+)?)")]
    private static partial Regex LatLonPattern();

    /// <summary>度で書いた中心 (`type="中心位置（度）"`)。度分のものは読まない</summary>
    static (double Lat, double Lon)? Degrees(List<Jx> vs) => LatLon(vs.Find(c => Jmx.Attr(c, "type") == "中心位置（度）"));

    /// <summary>
    /// `jmx_eb:Axes` の半径 (km)。方向が「全域」なら方向を持たない。半径が「なし」(値が空) の軸は持たず、
    /// どの軸にも半径が無ければ null
    /// </summary>
    static List<CircleAxis>? ReadAxes(Jx? circle)
    {
        var axes = new List<CircleAxis>();
        foreach (var a in Jmx.Children(Jmx.Child(circle, "jmx_eb:Axes"), "jmx_eb:Axis"))
        {
            if (Jmx.Num(Jmx.Text(Jmx.Children(a, "jmx_eb:Radius").Find(r => Jmx.Attr(r, "unit") == "km"))) is not { } km) continue;
            var dir = Jmx.Child(a, "jmx_eb:Direction");
            var direction = Jmx.Attr(dir, "condition") == "全域" ? null : Jmx.Text(dir) is { } t ? Jmx.Trim(t) : null;
            axes.Add(string.IsNullOrEmpty(direction) ? new CircleAxis { Km = km } : new CircleAxis { Direction = direction, Km = km });
        }
        return axes.Count > 0 ? axes : null;
    }

    /// <summary>`Kind/Property` の並び (呼称・階級・中心・風)</summary>
    static List<Jx?> Properties(Jx? info) => [.. Jmx.Children(Jmx.Child(info, "Item"), "Kind").Select(k => Jmx.Child(k, "Property"))];

    /// <summary>Property の並びのうち、最初に `name` の部品 (`CenterPart` など) を持つものの部品</summary>
    static Jx? PartOf(List<Jx?> props, string name) => props.Select(p => Jmx.Child(p, name)).FirstOrDefault(x => x is not null);

    /// <summary>風の Property の `WarningAreaPart` (暴風域・強風域・暴風警戒域)</summary>
    static Jx? WarningArea(List<Jx?> props, string type) =>
        props.SelectMany(p => Jmx.Children(p, "WarningAreaPart")).FirstOrDefault(w => Jmx.Attr(w, "type") == type);

    static double? WindMs(List<Jx?> props, string type) =>
        Jmx.Num(Jmx.Text(Jmx.Children(PartOf(props, "WindPart"), "jmx_eb:WindSpeed").Find(w => Jmx.Attr(w, "type") == type && Jmx.Attr(w, "unit") == "m/s")));

    /// <summary>中心の移動の速さ (km/h。電文の説明の文があればそれを)</summary>
    static string? SpeedOf(Jx? center)
    {
        var speed = Jmx.Children(center, "jmx_eb:Speed").Find(s => Jmx.Attr(s, "unit") == "km/h");
        return Jmx.Attr(speed, "description") ?? Jmx.Text(speed);
    }

    /// <summary>台風解析・予報情報の `MeteorologicalInfos[@type="台風情報"]` の MeteorologicalInfo の並び</summary>
    static List<Jx> TyphoonInfos(Jx? body) =>
        Jmx.Children(Jmx.Children(body, "MeteorologicalInfos").Find(m => Jmx.Attr(m, "type") == "台風情報"), "MeteorologicalInfo");

    /// <summary>台風解析・予報情報の、いちばん初めの「実況」</summary>
    public static TyphoonNow? ReadTyphoonNow(Jx? body)
    {
        var infos = TyphoonInfos(body);
        var now = infos.Find(i => Jmx.Attr(Jmx.Child(i, "DateTime"), "type") == "実況") ?? infos.FirstOrDefault();
        if (now is null) return null;
        // 実況の時刻 (経路の点の時刻)。推定などの報には無い
        var dt = Jmx.Child(now, "DateTime");
        var time = Jmx.Attr(dt, "type") == "実況" ? Jmx.Text(dt) : null;
        var props = Properties(now);
        var name = PartOf(props, "TyphoonNamePart");
        var cls = PartOf(props, "ClassPart");
        var center = PartOf(props, "CenterPart");
        var pos = Degrees(Jmx.Children(center, "jmx_eb:Coordinate"));
        // 実況の暴風域と強風域。中心は実況の中心
        TyphoonCircle? Circle(string type) =>
            pos is { } p && ReadAxes(Jmx.Child(WarningArea(props, type), "jmx_eb:Circle")) is { } axes
                ? new TyphoonCircle { Lat = p.Lat, Lon = p.Lon, Axes = axes }
                : null;
        return new TyphoonNow
        {
            Time = string.IsNullOrEmpty(time) ? null : time,
            Number = Jmx.TextAt(name, "Number"),
            Name = Jmx.TextAt(name, "Name"),
            NameKana = Jmx.TextAt(name, "NameKana"),
            Remark = Jmx.TextAt(name, "Remark"),
            ClassName = Jmx.TextAt(cls, "jmx_eb:TyphoonClass"),
            AreaClass = Jmx.TextAt(cls, "jmx_eb:AreaClass"),
            IntensityClass = Jmx.TextAt(cls, "jmx_eb:IntensityClass"),
            Lat = pos?.Lat,
            Lon = pos?.Lon,
            Location = Jmx.TextAt(center, "Location"),
            Direction = Jmx.TextAt(center, "jmx_eb:Direction"),
            Speed = SpeedOf(center),
            PressureHpa = Jmx.Num(Jmx.TextAt(center, "jmx_eb:Pressure")),
            MaxWindMs = WindMs(props, "最大風速"),
            MaxGustMs = WindMs(props, "最大瞬間風速"),
            Storm = pos is null ? null : Circle("暴風域"),
            Gale = pos is null ? null : Circle("強風域"),
        };
    }

    /// <summary>「予報 (全角の空白) ２４時間後」の 24 (全角の数字も読む。全角の空白は \s に入る)</summary>
    static int? ForecastHours(string label)
    {
        var half = new StringBuilder(label.Length);
        foreach (var c in label) half.Append(c is >= '０' and <= '９' ? (char)(c - 0xfee0) : c);
        var m = ForecastPattern().Match(half.ToString());
        return m.Success ? (int)Jmx.Parse(m.Groups[1].Value) : null;
    }

    [GeneratedRegex("^予報" + Jmx.Ws + "*([0-9]+)時間後")]
    private static partial Regex ForecastPattern();

    /// <summary>
    /// 台風解析・予報情報の予報 (`DateTime` の type が「予報」と「ｎ時間後」のもの)。時刻の順。実況と推定 (１時間後) は持たない。
    /// 予報円の無い予報は持たない
    /// </summary>
    public static List<TyphoonForecast> ReadForecasts(Jx? body)
    {
        var o = new List<TyphoonForecast>();
        foreach (var info in TyphoonInfos(body))
        {
            var dt = Jmx.Child(info, "DateTime");
            var hours = ForecastHours(Jmx.Attr(dt, "type") ?? "");
            var time = Jmx.Text(dt) is { } t ? Jmx.Trim(t) : null;
            if (hours is null || string.IsNullOrEmpty(time)) continue;
            var props = Properties(info);
            var center = PartOf(props, "CenterPart");
            var cls = PartOf(props, "ClassPart");
            var prob = Jmx.Children(center, "ProbabilityCircle").Find(c => Jmx.Attr(c, "type") == "予報円");
            if (Degrees(Jmx.Children(prob, "jmx_eb:BasePoint")) is not { } at || ReadAxes(prob) is not { } axes) continue;
            o.Add(new TyphoonForecast
            {
                Hours = hours.Value,
                Time = time,
                Circle = new TyphoonCircle { Lat = at.Lat, Lon = at.Lon, Axes = axes },
                StormWarning = ReadAxes(Jmx.Child(WarningArea(props, "暴風警戒域"), "jmx_eb:Circle")),
                ClassName = Jmx.TextAt(cls, "jmx_eb:TyphoonClass"),
                AreaClass = Jmx.TextAt(cls, "jmx_eb:AreaClass"),
                IntensityClass = Jmx.TextAt(cls, "jmx_eb:IntensityClass"),
                Location = Jmx.TextAt(center, "Location"),
                Direction = Jmx.TextAt(center, "jmx_eb:Direction"),
                Speed = SpeedOf(center),
                PressureHpa = Jmx.Num(Jmx.TextAt(center, "jmx_eb:Pressure")),
                MaxWindMs = WindMs(props, "最大風速"),
                MaxGustMs = WindMs(props, "最大瞬間風速"),
            });
        }
        return [.. o.OrderBy(f => f.Hours)];
    }

    /// <summary>「PT24H」の 24</summary>
    static int? DurationHours(string? v)
    {
        var m = DurationPattern().Match(Jmx.Trim(v ?? ""));
        return m.Success ? (int)Jmx.Parse(m.Groups[1].Value) : null;
    }

    [GeneratedRegex(@"^PT([0-9]+)H\z")]
    private static partial Regex DurationPattern();

    sealed class Entry(string name)
    {
        public string Name { get; } = name;
        public Dictionary<int, double> Steps { get; } = [];
        public Dictionary<int, double> Days { get; } = [];
    }

    /// <summary>
    /// 台風の暴風域に入る確率 (VPTA50〜55) を読む。地域ごとに、3 時間ごとの確率 (`TimeSeriesInfo`) と
    /// 1〜5 日の積算 (「台風の暴風域に入る確率（ｎ日積算）」) を持つ。どの値も 0% の地域は持たない。
    /// Series は呼ぶ側が EventId から付ける (ここでは空)
    /// </summary>
    public static (TyphoonProbability Probability, string? EventId) ReadTyphoonProbability(Jx? head, Jx? body, string status, string reportedAt)
    {
        var infos = Jmx.Child(body, "MeteorologicalInfos");
        var list = Jmx.Children(infos, "MeteorologicalInfo");
        var nameInfo = list.Find(i => Jmx.Attr(i, "type") == "台風呼称");
        var namePart = PartOf(Properties(nameInfo), "TyphoonNamePart");

        var areas = new Dictionary<string, Entry>();
        var order = new List<string>();
        Entry? EntryOf(Jx? item)
        {
            var code = Jmx.TextAt(Jmx.Child(item, "Area"), "Code");
            if (code is null) return null;
            if (!areas.TryGetValue(code, out var e))
            {
                e = new Entry(Jmx.TextAt(Jmx.Child(item, "Area"), "Name") ?? code);
                areas[code] = e;
                order.Add(code);
            }
            return e;
        }
        static Jx? Part(Jx? item) =>
            Jmx.Child(
                Jmx.Children(item, "Kind").Select(k => Jmx.Child(k, "Property")).FirstOrDefault(p => Jmx.TextAt(p, "Type") == "台風の暴風域に入る確率"),
                "FiftyKtWindProbabilityPart");

        // 積算 (1 日〜5 日)。電文の並びのまま
        var dayHours = new List<int>();
        foreach (var info in list)
        {
            if (!(Jmx.Attr(info, "type") ?? "").Contains("積算", StringComparison.Ordinal)) continue;
            if (DurationHours(Jmx.TextAt(info, "Duration")) is not { } hours) continue;
            var i = dayHours.Count;
            dayHours.Add(hours);
            foreach (var item in Jmx.Children(info, "Item"))
                if (EntryOf(item) is { } e)
                    e.Days[i] = Jmx.Num(Jmx.Text(Jmx.Child(Part(item), "FiftyKtWindProbability"))) ?? 0;
        }

        // 3 時間ごと。時刻は TimeDefines の timeId、値は refID で引く
        var series = Jmx.Child(infos, "TimeSeriesInfo");
        var defines = Jmx.Children(Jmx.Child(series, "TimeDefines"), "TimeDefine");
        var stepTimes = defines.Select(d => Jmx.TextAt(d, "DateTime") ?? "").ToList();
        var index = new Dictionary<string, int>();
        for (var i = 0; i < defines.Count; i++) index[Jmx.Attr(defines[i], "timeId") ?? ""] = i;
        foreach (var item in Jmx.Children(series, "Item"))
        {
            if (EntryOf(item) is not { } e) continue;
            foreach (var v in Jmx.Children(Part(item), "FiftyKtWindProbability"))
                if (index.TryGetValue(Jmx.Attr(v, "refID") ?? "", out var i))
                    e.Steps[i] = Jmx.Num(Jmx.Text(v)) ?? 0;
        }

        // 穴を 0 で埋め、どれも 0 の地域は外す
        var outAreas = new Dictionary<string, ProbabilityArea>();
        foreach (var code in order)
        {
            var e = areas[code];
            var steps = stepTimes.Select((_, i) => e.Steps.GetValueOrDefault(i)).ToList();
            var days = dayHours.Select((_, i) => e.Days.GetValueOrDefault(i)).ToList();
            if (steps.Concat(days).Any(p => p > 0))
                outAreas[code] = new ProbabilityArea { Name = e.Name, Steps = steps, Days = days };
        }
        return (new TyphoonProbability
        {
            Series = "",
            Status = status,
            ReportedAt = reportedAt,
            BaseTime = Jmx.TextAt(head, "TargetDateTime") ?? reportedAt,
            Number = Jmx.TextAt(namePart, "Number"),
            Name = Jmx.TextAt(namePart, "Name"),
            StepTimes = stepTimes,
            DayHours = dayHours,
            Areas = outAreas,
        }, Jmx.TextAt(head, "EventID"));
    }
}
