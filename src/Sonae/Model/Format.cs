using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Sonae.Sources;

namespace Sonae.Model;

// 画面の字の書き方と、モデルの関数 (src/lib/format.ts・view.ts・model.ts のうちサーバーが使うもの)。
// 通知 (Notify.cs) と画面 (Views.cs・Slices) が同じものを使う。振る舞いは TS と同じ (golden の view で確かめる)

/// <summary>震度の階級 (気象庁の XML の書き方: 5- は 5 弱)</summary>
public static class Intensity
{
    public static readonly string[] All = ["1", "2", "3", "4", "5-", "5+", "6-", "6+", "7"];

    /// <summary>震度 5 弱以上と思われるが、まだ震度が届いていない (気象庁の「震度５弱以上未入電」)</summary>
    public const string Unreceived = "5-?";

    public static bool Is(string? v) => v is not null && Array.IndexOf(All, v) >= 0;

    /// <summary>比べるための順位。未入電は 5 弱と同じに数える</summary>
    public static int Rank(string i) => i == Unreceived ? Array.IndexOf(All, "5-") : Array.IndexOf(All, i);

    public static string Label(string i) => i switch
    {
        "5-" => "5弱",
        "5+" => "5強",
        "6-" => "6弱",
        "6+" => "6強",
        Unreceived => "5弱以上未入電",
        _ => i,
    };
}

/// <summary>長周期地震動階級</summary>
public static class LgClass
{
    public static readonly string[] All = ["0", "1", "2", "3", "4"];
    public static bool Is(string? v) => v is not null && Array.IndexOf(All, v) >= 0;
}

public static class Volcanoes
{
    public static readonly string[] Codes = ["VFVO50", "VFVO51", "VFVO52", "VFVO53", "VFVO54", "VFVO55", "VFVO56", "VFVO60"];

    /// <summary>噴火警報・予報の種類のコード (VolcanicWarning) から警戒の段。レベルの無い火山・海底火山は同じ色の段に読み替える</summary>
    public static int? Level(string? kindCode) => kindCode switch
    {
        "11" or "21" or "35" => 1,
        "12" or "22" => 2,
        "13" or "23" or "36" => 3,
        "14" or "24" => 4,
        "15" or "25" => 5,
        _ => null,
    };

    /// <summary>報の中でいちばん高い段 (無ければ 0)</summary>
    public static int Top(Volcano v) => v.Volcanoes.Select(a => a.Level ?? 0).Prepend(0).Max();

    public static bool IsHeavyAsh(VolcanoAsh a) => a.Code == "73" || a.Name == "多量の降灰";
}

public static class Warnings
{
    public static readonly string[] Codes = ["VPWW55", "VPWW56", "VPWW57", "VPWW58", "VPWW59", "VPWW60", "VPWW61"];

    /// <summary>JS の Number(code) が整数のときの値 (空や読めなければ null)</summary>
    static double? Num(string? code) => code is null || code.Length == 0 ? null : JsNumber.TryParse(code, out var n) && double.IsInteger(n) ? n : null;

    /// <summary>警報・注意報の種類のコードから段。30 番台は特別警報 5、40 番台は危険警報 4、01〜09 は警報 3、10〜29 は注意報 2</summary>
    public static int Level(string? code)
    {
        if (Num(code) is not { } n || n <= 0) return 0;
        if (n is >= 30 and <= 39) return 5;
        if (n is >= 40 and <= 49) return 4;
        if (n <= 9) return 3;
        if (n <= 29) return 2;
        return 0;
    }

    /// <summary>指定河川洪水予報の種類のコードから段</summary>
    public static int FloodLevel(string? code)
    {
        if (Num(code) is not { } n) return 0;
        if (n is >= 50 and <= 59) return 5;
        if (n is >= 40 and <= 49) return 4;
        if (n is >= 30 and <= 39) return 3;
        if (n is >= 20 and <= 29) return 2;
        return 0;
    }

    public static int AreaLevel(WarningArea a) => a.Kinds.Select(k => k.Level).Prepend(0).Max();
    public static int Top(WeatherWarning w) => w.Areas.Select(AreaLevel).Prepend(0).Max();

    /// <summary>知らせる府県気象防災速報か (線状降水帯か短時間大雪)</summary>
    public static bool IsNotifiedBosai(WeatherInfo i) =>
        i.Kind == "bosai" && (i.KindName ?? "").Split('・').Any(t => t.StartsWith("線状降水帯", StringComparison.Ordinal) || t == "短時間大雪");

    /// <summary>竜巻注意情報の有効期限が過ぎたか</summary>
    public static bool IsExpired(WeatherInfo i, double now) => i.ValidUntil is not null && Time.Parse(i.ValidUntil) < now;

    public static readonly HashSet<string> NoteKinds = ["commentary", "tide", "climate", "earlyClimate"];
}

public static class Foreign
{
    static readonly string[] Order = ["cwa", "geonet", "usgs", "emsc"];

    /// <summary>2 点の距離 (km、球面)</summary>
    public static double DistanceKm(double aLat, double aLon, double bLat, double bLon)
    {
        var r = Math.PI / 180;
        var dLat = (bLat - aLat) * r;
        var dLon = (bLon - aLon) * r;
        var h = Math.Pow(Math.Sin(dLat / 2), 2) + Math.Cos(aLat * r) * Math.Cos(bLat * r) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * 6371 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>2 つの発表が同じ地震か (発生の時刻 60 秒・震央 150 km・M 1.0)</summary>
    public static bool Same(string aTime, double aLat, double aLon, double? aMag, string bTime, double bLat, double bLon, double? bMag)
    {
        var dt = Math.Abs(Time.Parse(aTime) - Time.Parse(bTime));
        if (!(dt <= 60_000)) return false;
        if (DistanceKm(aLat, aLon, bLat, bLon) > 150) return false;
        if (aMag is { } x && bMag is { } y) return Math.Abs(x - y) <= 1.0;
        return true;
    }

    /// <summary>発表の並びから、いまの姿を組む (機関の順で先のものの値を採る)</summary>
    public static ForeignQuake FromReports(string id, List<ForeignReport> reports, string updatedAt)
    {
        var sorted = Merge.StableSort(reports, (a, b) => Array.IndexOf(Order, a.Source) - Array.IndexOf(Order, b.Source));
        var main = sorted.FirstOrDefault() ?? throw new InvalidOperationException("発表がありません");
        return new ForeignQuake
        {
            Id = id,
            OriginTime = main.OriginTime,
            Lat = main.Lat,
            Lon = main.Lon,
            DepthKm = main.DepthKm,
            Magnitude = main.Magnitude,
            MagType = main.MagType,
            Place = main.Place,
            Tsunami = reports.Any(r => r.Tsunami == true),
            Reports = sorted,
            UpdatedAt = updatedAt,
        };
    }
}

/// <summary>色の組 (地と、その上に置く字)</summary>
public readonly record struct Paint(string Bg, string Fg);

/// <summary>画面の書き方 (src/lib/format.ts)。時刻はいつも日本時間</summary>
public static partial class Format
{
    static DateTimeOffset? At(string? iso)
    {
        var ms = iso is null ? double.NaN : Time.Parse(iso);
        return double.IsFinite(ms) ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms).ToOffset(Time.Jst) : null;
    }

    /// <summary>JS の Number(s) (読めなければ NaN)</summary>
    static double Num(string s) => JsNumber.TryParse(s, out var v) ? v : double.NaN;

    static string Jp(string? iso, string format) => At(iso)?.ToString(format, CultureInfo.InvariantCulture) ?? "—";

    /// <summary>「11/13 08:43」</summary>
    public static string Jst(string? iso) => Jp(iso, "M/d HH:mm");
    /// <summary>「11/13 08:43:12」</summary>
    public static string JstSeconds(string? iso) => Jp(iso, "M/d HH:mm:ss");
    /// <summary>「2026/11/13 08:43:12」</summary>
    public static string JstFull(string? iso) => Jp(iso, "yyyy/M/d HH:mm:ss");
    /// <summary>「08:43:12」</summary>
    public static string JstClock(string? iso) => Jp(iso, "HH:mm:ss");
    /// <summary>「08:43」(一覧の行の時刻)</summary>
    public static string JstTime(string? iso) { var c = JstClock(iso); return c.Length > 5 ? c[..5] : c; }

    /// <summary>日本時間の暦日 (YYYY-MM-DD)</summary>
    public static string JstDate(double ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)ms).ToOffset(Time.Jst).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string DepthText(Hypocenter? h) =>
        h?.DepthKm is not { } d ? "不明" : d == 0 ? "ごく浅い" : $"約 {Json.NumberText(d)} km";

    public const string PlaceUnknown = "震源は調査中";

    /// <summary>震源の名前。まだ決まっていなければ「震源は調査中」</summary>
    public static string PlaceName(Hypocenter? h) => h?.Name ?? PlaceUnknown;

    /// <summary>地震の名前。震源が決まる前は、震度を観測した最初の地域で「〜 など」</summary>
    public static string QuakeName(Quake q) => q.Hypocenter?.Name ?? (q.Areas.Count > 0 ? $"{q.Areas[0].Name} など" : PlaceUnknown);

    /// <summary>訓練・試験の印 (通常は空)</summary>
    public static string StatusLabel(string status) => status switch
    {
        "training" => "訓練",
        "test" => "試験",
        _ => "",
    };

    /// <summary>海外の地震の情報源の短い名前</summary>
    public static string ForeignSourceShort(string source) => source switch
    {
        "usgs" => "USGS",
        "emsc" => "EMSC",
        "geonet" => "GeoNet",
        "cwa" => "中央氣象署",
        _ => "undefined",
    };

    /// <summary>情報源の名前 (受信の状態・詳しい内容)</summary>
    public static readonly Dictionary<string, string> SourceLabel = new()
    {
        ["jma"] = "気象庁 防災情報 XML",
        ["jma-weather"] = "気象庁 防災情報 XML (気象)",
        ["p2p"] = "P2P地震情報",
        ["wolfx"] = "Wolfx Project",
        ["axis"] = "AXIS (プリオリス)",
        ["usgs"] = "USGS (米国地質調査所)",
        ["emsc"] = "EMSC (欧州地中海地震センター)",
        ["geonet"] = "GeoNet (ニュージーランド)",
        ["cwa"] = "中央氣象署 (台湾)",
        ["ptwc"] = "PTWC (米国 太平洋津波警報センター)",
        ["jma-bosai"] = "気象庁ホームページ (国際津波)",
        ["jma-bosai-eqvol"] = "気象庁ホームページ (津波と噴火警報・噴火速報。地震火山 XML の予備)",
        ["jma-bosai-weather"] = "気象庁ホームページ (警報・注意報と気象防災速報。気象 XML の予備)",
        ["trem"] = "ExpTech TREM (台湾の観測点の揺れ・非公式)",
        ["seisjs"] = "Wolfx SeisJS (有志の観測点の揺れ・非公式)",
        ["msil"] = "海しる (海上保安庁。海底地殻変動観測点・海域火山・海上保安部署・潮汐推算)",
        ["roads"] = "国土交通省 (災害時の通行止め)",
        ["youtube"] = "YouTube Data API (ライブカメラの配信の確かめ)",
    };

    /// <summary>注意の色で出す状態か (受信中・設定で切った・待機中の予備は問題でない。通行止めの一覧が読めないときは出す)</summary>
    public static bool SourceInTrouble(SourceStatus s) =>
        (s.State != "connected" && s.State != "off" && s.State != "standby") ||
        (s.Id == "roads" && s.State != "off" && !string.IsNullOrEmpty(s.Roads?.Problem));

    /// <summary>中継が取れていない (relay-view.ts の relayInTrouble)</summary>
    public static bool RelayInTrouble(RelayStatus s) => s.State is "failing" or "blocked";

    static readonly HashSet<string> ListSources =
    [
        "jma", "jma-weather", "p2p", "wolfx", "axis", "usgs", "emsc", "geonet", "cwa", "ptwc", "jma-bosai", "jma-bosai-eqvol", "jma-bosai-weather",
    ];
    const double ConnectingGraceMs = 60_000;

    /// <summary>一覧の先頭に出す、受けられていない情報源の 1 行。問題が無ければ null</summary>
    public static string? ReceiveGapText(IEnumerable<SourceStatus> statuses, double now)
    {
        var gaps = statuses.Where(s =>
        {
            if (!ListSources.Contains(s.Id)) return false;
            if (s.State is "retrying" or "stopped") return true;
            var since = Time.Parse(s.Since);
            return s.State == "connecting" && now - (double.IsFinite(since) && since != 0 ? since : now) >= ConnectingGraceMs;
        }).ToList();
        if (gaps.Count == 0) return null;
        return string.Join("・", gaps.Select(s =>
        {
            var at = s.LastSeenAt ?? s.Since;
            return $"{SourceLabel.GetValueOrDefault(s.Id, s.Id)}{(at.Length > 0 ? $" ({Jst(at)} から)" : "")}";
        }));
    }

    /// <summary>M の書き方 (「M3.5」)。M が無ければ電文の文のまま、それも無ければ「—」</summary>
    public static string MagnitudeText(MaybeNull? magnitude, string? text) =>
        magnitude?.Value is { } m ? $"M{ForeignJs.ToFixed(m, 1)}" : text ?? "—";

    public static string MagnitudeText(double? magnitude) => magnitude is { } m ? $"M{ForeignJs.ToFixed(m, 1)}" : "—";

    /// <summary>いま出ている緊急地震速報の箱の震源の行 (「震源 石川県能登地方・深さ 約 10 km・M5.6」)。無ければ空</summary>
    public static string EewSourceLine(Eew e) => string.Join("・", new[]
    {
        e.Hypocenter is { } h ? $"震源 {h.Name}・深さ {DepthText(h)}" : "",
        e.Magnitude is not null ? MagnitudeText(e.Magnitude) : "",
    }.Where(x => x.Length > 0));

    /// <summary>緊急地震速報の予測震度の範囲 (「震度5弱程度」・「震度4から5弱程度」・「震度5弱程度以上」)</summary>
    public static string PredictedText(PredictedArea p)
    {
        if (p.Over == true) return $"震度{Intensity.Label(p.Upper)}程度以上";
        if (p.Lower is { } lower && lower != p.Upper) return $"震度{Intensity.Label(lower)}から{Intensity.Label(p.Upper)}程度";
        return $"震度{Intensity.Label(p.Upper)}程度";
    }

    /// <summary>最大予測震度 (「5弱程度」「5弱程度以上」)。無ければ空</summary>
    public static string EewMaxIntText(Eew e) => e.MaxInt is null ? "" : $"{Intensity.Label(e.MaxInt)}程度{(e.MaxIntOver == true ? "以上" : "")}";

    /// <summary>「最大予測震度 5弱程度」。無ければ空</summary>
    public static string EewMaxIntLine(Eew e) => EewMaxIntText(e) is { Length: > 0 } t ? $"最大予測震度 {t}" : "";

    /// <summary>地域ごとの予測震度を、同じ範囲ごとにまとめる。強いほうから並べ、地域は電文の順のまま</summary>
    public static List<(string Text, List<string> Names)> PredictedGroups(IEnumerable<PredictedArea> areas)
    {
        var groups = new List<(string Text, int Rank, List<string> Names)>();
        foreach (var a in areas)
        {
            var text = PredictedText(a);
            var i = groups.FindIndex(g => g.Text == text);
            if (i >= 0)
            {
                if (!groups[i].Names.Contains(a.Name)) groups[i].Names.Add(a.Name);
                continue;
            }
            var lower = a.Over == true ? a.Upper : a.Lower ?? a.Upper;
            groups.Add((text, Intensity.Rank(a.Upper) * 100 + (a.Over == true ? 10 : 0) + Intensity.Rank(lower), [a.Name]));
        }
        return [.. Merge.StableSort(groups, (x, y) => y.Rank - x.Rank).Select(g => (g.Text, g.Names))];
    }

    /// <summary>気象庁の「震度の色」</summary>
    public static readonly Dictionary<string, Paint> IntensityColors = new()
    {
        ["7"] = new("rgb(180 0 104)", "#fff"),
        ["6+"] = new("rgb(165 0 33)", "#fff"),
        ["6-"] = new("rgb(255 40 0)", "#fff"),
        ["5+"] = new("rgb(255 153 0)", "#000"),
        ["5-"] = new("rgb(255 230 0)", "#000"),
        ["5-?"] = new("rgb(255 230 0)", "#000"),
        ["4"] = new("rgb(250 230 150)", "#000"),
        ["3"] = new("rgb(0 65 255)", "#fff"),
        ["2"] = new("rgb(0 170 255)", "#000"),
        ["1"] = new("rgb(242 242 255)", "#000"),
    };

    /// <summary>長周期地震動階級の色</summary>
    public static readonly Dictionary<string, Paint> LgColors = new()
    {
        ["4"] = new("rgb(180 0 104)", "#fff"),
        ["3"] = new("rgb(255 40 0)", "#fff"),
        ["2"] = new("rgb(255 153 0)", "#000"),
        ["1"] = new("rgb(250 245 0)", "#000"),
    };

    /// <summary>気象庁の「津波の色」</summary>
    public static readonly Dictionary<string, Paint> TsunamiColors = new()
    {
        ["major"] = new("rgb(200 0 255)", "#fff"),
        ["warning"] = new("rgb(255 40 0)", "#fff"),
        ["watch"] = new("rgb(250 245 0)", "#000"),
        ["forecast"] = new("rgb(120 160 220)", "#000"),
        ["none"] = new("rgb(200 200 203)", "#000"),
    };

    /// <summary>噴火警報・予報の段の色</summary>
    public static readonly Dictionary<int, Paint> VolcanoColors = new()
    {
        [5] = new("rgb(200 0 255)", "#fff"),
        [4] = new("rgb(255 40 0)", "#fff"),
        [3] = new("rgb(255 170 0)", "#000"),
        [2] = new("rgb(250 245 0)", "#000"),
        [1] = new("rgb(242 242 255)", "#000"),
    };

    /// <summary>気象警報・注意報の段の色</summary>
    public static readonly Dictionary<int, Paint> WarningColors = new()
    {
        [5] = new("rgb(12 0 12)", "#fff"),
        [4] = new("rgb(170 0 170)", "#fff"),
        [3] = new("rgb(255 40 0)", "#fff"),
        [2] = new("rgb(242 231 0)", "#000"),
        [0] = new("rgb(200 200 203)", "#000"),
    };

    /// <summary>Svelte の <c>style:background={bg} style:color={fg}</c> が書く字 (無い値は書かない。両方無ければ null)</summary>
    public static string? Style(string? bg, string? fg)
    {
        var parts = new[] { bg is null ? "" : $"background: {bg};", fg is null ? "" : $"color: {fg};" }.Where(p => p.Length > 0).ToList();
        return parts.Count > 0 ? string.Join(" ", parts) : null;
    }

    public static string? Style(Paint? p) => p is { } c ? Style(c.Bg, c.Fg) : null;

    /// <summary>「レベル３大雨警報」の全角の数字を半角に</summary>
    public static string KindText(string name) => string.Create(name.Length, name, (span, s) =>
    {
        for (var i = 0; i < s.Length; i++) span[i] = s[i] is >= '０' and <= '９' ? (char)(s[i] - 0xfee0) : s[i];
    });

    /// <summary>水位 (m)。電文と同じ小数 2 桁。無ければ「—」</summary>
    public static string WaterLevelText(double? m) => m is { } v ? $"{ForeignJs.ToFixed(v, 2)} m" : "—";

    /// <summary>一覧の行に添える、基準観測所の実況の水位 (「上川沿 6.19 m (14:50)」)。無ければ空</summary>
    public static string FloodStationsText(WeatherInfo w) => string.Join("・", (w.Stations ?? []).Where(s => s.Base).SelectMany(s =>
        s.Levels.Count == 0 || s.Levels[0].M is null ? [] : new[] { $"{s.Name} {WaterLevelText(s.Levels[0].M)} ({JstTime(s.Levels[0].Time)})" }));

    /// <summary>気象の報のタイトル。台風は台風番号と名前 (「台風第 32 号 CEMPAKA」)</summary>
    public static string WeatherTitle(WeatherInfo w)
    {
        var t = w.Typhoon;
        if (string.IsNullOrEmpty(t?.Number) && string.IsNullOrEmpty(t?.Name)) return w.Title;
        var no = !string.IsNullOrEmpty(t.Number) ? $"台風第 {Json.NumberText(Num(t.Number[2..]))} 号" : "台風";
        return !string.IsNullOrEmpty(t.Name) ? $"{no} {t.Name}" : no;
    }

    [GeneratedRegex("（([^（）]*)）\\z")]
    private static partial Regex TrailingParen();

    /// <summary>火山の種類の名前を短くする (「レベル３（入山規制）」→「レベル3 入山規制」)</summary>
    public static string VolcanoKindText(string kind) => ForeignJs.Trim(TrailingParen().Replace(KindText(kind), " $1", 1));

    /// <summary>早期注意情報の日を、いまから見た言い方 (今日・明日・明後日・「11/24 (火)」)</summary>
    public static string OutlookDay(string date, double now)
    {
        var day = Time.Parse($"{date}T00:00:00+09:00");
        var today = Time.Parse($"{JstDate(now)}T00:00:00+09:00");
        var n = Math.Floor((day - today) / (24 * 60 * 60_000) + 0.5);
        if (n == 0) return "今日";
        if (n == 1) return "明日";
        if (n == 2) return "明後日";
        var p = date.Split('-');
        var w = "日月火水木金土"[(int)DateTimeOffset.FromUnixTimeMilliseconds((long)Time.Parse($"{date}T12:00:00Z")).DayOfWeek];
        return $"{Json.NumberText(Num(p.ElementAtOrDefault(1) ?? ""))}/{Json.NumberText(Num(p.ElementAtOrDefault(2) ?? ""))} ({w})";
    }

    // --- view.ts ---

    public const string OfficePrefix = "office-";

    /// <summary>種類と query の名前 (view.ts の KINDS の並びと SELECT_KEYS)</summary>
    public static readonly (string Kind, string Key)[] Kinds =
    [
        ("quake", "q"), ("tsunami", "t"), ("eew", "e"), ("volcano", "v"), ("weather", "w"), ("foreign", "f"), ("info", "i"),
    ];

    public static string KindLabel(string kind) => kind switch
    {
        "quake" => "地震",
        "tsunami" => "津波",
        "eew" => "緊急地震速報",
        "volcano" => "火山",
        "weather" => "気象",
        "info" => "お知らせ",
        "foreign" => "海外",
        _ => "undefined",
    };

    static readonly string[] SelectParams = ["q", "t", "e", "v", "w", "i", "f"];

    /// <summary>いまの query に patch を当てたリンク (view.ts の viewHref)。null の値は外す。選ぶものは 1 つだけ</summary>
    public static string ViewHref(IReadOnlyList<KeyValuePair<string, string>> query, params (string Key, string? Value)[] patch)
    {
        var next = query.Where(p => p.Key is not ("k" or "training")).ToList();
        if (patch.Any(p => Array.IndexOf(SelectParams, p.Key) >= 0)) next.RemoveAll(p => Array.IndexOf(SelectParams, p.Key) >= 0);
        foreach (var (key, value) in patch)
        {
            if (value is null)
            {
                next.RemoveAll(p => p.Key == key);
                continue;
            }
            // URLSearchParams.set: 最初のものを置き換え、残りを消す。無ければ後ろに足す
            var i = next.FindIndex(p => p.Key == key);
            if (i < 0) next.Add(new(key, value));
            else
            {
                next[i] = new(key, value);
                for (var j = next.Count - 1; j > i; j--) if (next[j].Key == key) next.RemoveAt(j);
            }
        }
        var q = string.Join("&", next.Select(p => $"{WebUrl.FormEncode(p.Key)}={WebUrl.FormEncode(p.Value)}"));
        return q.Length == 0 ? "/" : $"/?{q}";
    }

    /// <summary>選ぶリンク (view.ts の selectHref)</summary>
    public static string SelectHref(IReadOnlyList<KeyValuePair<string, string>> query, string kind, string id) =>
        ViewHref(query, (Kinds.First(k => k.Kind == kind).Key, id));

    /// <summary>日本時間の日付 (2026-11-13)。読めない時刻は空</summary>
    public static string DayKey(string? iso) => At(iso)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    /// <summary>日付の見出し (11 月 13 日 (木))</summary>
    public static string DayLabel(string key)
    {
        var p = key.Split('-').Select(x => Num(x)).ToArray();
        if (p.Length < 3 || !(p[0] is > 0 or < 0) || !(p[1] is > 0 or < 0) || !(p[2] is > 0 or < 0)) return "日時の不明なもの";
        var weekday = "日月火水木金土"[(int)new DateTime((int)p[0], 1, 1).AddMonths((int)p[1] - 1).AddDays(p[2] - 1).DayOfWeek];
        return $"{Json.NumberText(p[1])} 月 {Json.NumberText(p[2])} 日 ({weekday})";
    }

    /// <summary>新しい順に並んだものを、日本時間の日ごとに束ねる (並びはそのまま)</summary>
    public static List<(string Day, List<T> Items)> GroupByDay<T>(IEnumerable<T> items, Func<T, string?> time)
    {
        var groups = new List<(string Day, List<T> Items)>();
        foreach (var item in items)
        {
            var day = DayKey(time(item));
            if (groups.Count > 0 && groups[^1].Day == day) groups[^1].Items.Add(item);
            else groups.Add((day, [item]));
        }
        return groups;
    }

    /// <summary>種類をまたいで新しい順に並べる。同じ時刻と読めない時刻のものは元の並び (読めない時刻はいちばん後ろ)</summary>
    public static List<T> NewestFirst<T>(IEnumerable<T> items, Func<T, string?> time) =>
        [.. items.Select((item, i) => (item, i, t: Time.Parse(time(item) ?? "") is var t && double.IsFinite(t) ? t : double.NegativeInfinity))
            .OrderByDescending(x => x.t).ThenBy(x => x.i).Select(x => x.item)];
}

/// <summary>津波 (model.ts)</summary>
public static class Tsunamis
{
    public static readonly string[] Order = ["major", "warning", "watch", "forecast", "none"];

    public static string GradeLabel(string g) => g switch
    {
        "major" => "大津波警報",
        "warning" => "津波警報",
        "watch" => "津波注意報",
        "forecast" => "津波予報 (若干の海面変動)",
        "none" => "解除・なし",
        _ => "undefined",
    };

    /// <summary>出ているいちばん強い区分 (解除・なしだけなら none)</summary>
    public static string Top(Tsunami t) => Order.FirstOrDefault(g => g != "none" && t.Areas.Any(a => a.Grade == g)) ?? "none";

    /// <summary>大津波警報か津波警報が出ている</summary>
    public static bool IsWarning(Tsunami t) => Top(t) is "major" or "warning";

    public const double ForecastMs = 6 * 60 * 60_000;

    /// <summary>いまの扱いか (津波予報だけのものは発表から 6 時間で外す)</summary>
    public static bool IsActive(Tsunami t, double now)
    {
        if (t.Ended || t.Cancelled) return false;
        var serious = t.Areas.Any(a => a.Grade is "major" or "warning" or "watch");
        return serious || now - Time.Parse(t.IssuedAt) < ForecastMs;
    }

    /// <summary>IsActive が偽に替わる時刻 (津波予報だけのもの)。時刻で替わらなければ null</summary>
    public static double? ActiveUntil(Tsunami t) =>
        t.Ended || t.Cancelled || t.Areas.Any(a => a.Grade is "major" or "warning" or "watch") ? null : Time.Parse(t.IssuedAt) + ForecastMs;
}

/// <summary>お知らせ (model.ts)</summary>
public static class Advisories
{
    /// <summary>一覧の先頭に通知の形で出すお知らせ</summary>
    public static bool IsPinned(Advisory a) => a.Code.StartsWith("VYSE", StringComparison.Ordinal) || a.Code == "VZSE40";

    public static bool IsUrgent(Advisory a) => a.Code is "VYSE50" or "VYSE51" or "VYSE60";
}

/// <summary>府県予報区ごとの、いま出ている警報・注意報 (model.ts の OfficeWarnings)</summary>
public sealed record OfficeWarnings
{
    public required CodeName Office { get; init; }
    public required string ReportedAt { get; set; }
    public required int Top { get; set; }
    public required List<OfficeKind> Kinds { get; init; }
    public required List<(string Code, string Text, string ReportedAt)> Headlines { get; init; }
    public bool? Bosai { get; set; }
}

public sealed record OfficeKind(string Code, string Name, int Level, List<CodeName> Areas);

/// <summary>気象 (model.ts)</summary>
public static class Weathers
{
    public static string LevelLabel(int l) => l switch
    {
        5 => "特別警報",
        4 => "危険警報",
        3 => "警報",
        2 => "注意報",
        0 => "発表なし",
        _ => "undefined",
    };

    public static string InfoLabel(string kind) => kind switch
    {
        "rain" => "記録的短時間大雨情報",
        "bosai" => "気象防災速報",
        "tornado" => "竜巻注意情報",
        "flood" => "指定河川洪水予報",
        "heat" => "熱中症警戒アラート",
        "typhoon" => "台風情報",
        "commentary" => "気象解説情報",
        "tide" => "気象解説情報 (潮位)",
        "climate" => "天候情報",
        "earlyClimate" => "早期天候情報",
        _ => "undefined",
    };

    /// <summary>府県予報区ごとにまとめる。出ているものがある府県予報区だけを、段の高い順・新しい順に並べる</summary>
    public static List<OfficeWarnings> ByOffice(IEnumerable<WeatherWarning> ws)
    {
        var offices = new List<OfficeWarnings>();
        foreach (var w in ws)
        {
            if (w.Status != "normal") continue;
            var o = offices.Find(x => x.Office.Code == w.Office.Code);
            if (o is null)
            {
                o = new OfficeWarnings { Office = w.Office, ReportedAt = w.ReportedAt, Top = 0, Kinds = [], Headlines = [] };
                offices.Add(o);
            }
            if (Time.Parse(w.ReportedAt) > Time.Parse(o.ReportedAt)) o.ReportedAt = w.ReportedAt;
            if (w.Areas.Count > 0 && w.Source == "jma-bosai") o.Bosai = true;
            if (w.Areas.Count > 0 && w.Headline.Length > 0) o.Headlines.Add((w.Code, w.Headline, w.ReportedAt));
            foreach (var a in w.Areas)
                foreach (var k in a.Kinds)
                {
                    var kind = o.Kinds.Find(x => x.Code == k.Code && x.Name == k.Name);
                    if (kind is null)
                    {
                        kind = new OfficeKind(k.Code, k.Name, k.Level, []);
                        o.Kinds.Add(kind);
                    }
                    if (!kind.Areas.Any(x => x.Code == a.Code)) kind.Areas.Add(new CodeName { Code = a.Code, Name = a.Name });
                    if (k.Level > o.Top) o.Top = k.Level;
                }
        }
        var outs = offices.Where(o => o.Kinds.Count > 0).ToList();
        foreach (var o in outs)
        {
            var kinds = Merge.StableSort(o.Kinds, (a, b) => b.Level != a.Level ? b.Level - a.Level : string.CompareOrdinal(a.Code, b.Code));
            o.Kinds.Clear();
            o.Kinds.AddRange(kinds);
            var heads = Merge.StableSort(o.Headlines, (a, b) => string.CompareOrdinal(a.Code, b.Code));
            o.Headlines.Clear();
            o.Headlines.AddRange(heads);
        }
        return Merge.StableSort(outs, (a, b) => b.Top != a.Top ? b.Top - a.Top : Time.Parse(b.ReportedAt) - Time.Parse(a.ReportedAt) is var d && double.IsFinite(d) ? d : 0);
    }

    /// <summary>解説の情報と台風情報を、一連の情報ごとにいちばん新しい 1 つにする (並びはそのまま)</summary>
    public static List<WeatherInfo> CollapseNotes(IEnumerable<WeatherInfo> infos)
    {
        var seen = new HashSet<string>();
        return [.. infos.Where(x => !(Warnings.NoteKinds.Contains(x.Kind) || x.Kind == "typhoon") || seen.Add(x.Series))];
    }

    /// <summary>「すべて」で隠す、ほかの府県の解説。住んでいる地域が無ければ全部隠す</summary>
    public static bool IsFarNote(WeatherInfo x, string? homeOffice, string? homeIchiji, bool hasHome)
    {
        if (x.Code is not ("VPFJ51" or "VMCJ55")) return false;
        if (!hasHome) return true;
        return !x.Areas.Any(a => a.Code == homeIchiji || a.Code == homeOffice);
    }

    static int OutlookRank(string? r) => r == "高" ? 2 : r == "中" ? 1 : 0;

    /// <summary>住んでいる地域の警報級の可能性 (日の順。同じ日・同じ現象は高いほう)</summary>
    public static List<(string Date, List<(string Name, string Rank)> Kinds)> OutlookFor(IEnumerable<WarningOutlook> outlooks, string? office, string? ichiji)
    {
        var byDate = new List<(string Date, List<(string Name, string Rank)> Kinds)>();
        var mine = outlooks.Where(o => o.Status == "normal" && o.Office.Code == office).ToList();
        var near = mine.Where(o => o.Code == "VPFD61").SelectMany(o => o.Dates).ToHashSet();
        foreach (var o in mine)
        {
            var area = o.Areas.FirstOrDefault(a => a.Code == ichiji) ?? o.Areas.FirstOrDefault(a => a.Code == office);
            foreach (var k in area?.Kinds ?? [])
                foreach (var d in k.Days)
                {
                    if (o.Code == "VPFW60" && near.Contains(d.Date)) continue;
                    var i = byDate.FindIndex(x => x.Date == d.Date);
                    if (i < 0)
                    {
                        byDate.Add((d.Date, []));
                        i = byDate.Count - 1;
                    }
                    var m = byDate[i].Kinds;
                    var j = m.FindIndex(x => x.Name == k.Name);
                    if (OutlookRank(d.Rank) > OutlookRank(j < 0 ? null : m[j].Rank))
                    {
                        if (j < 0) m.Add((k.Name, d.Rank));
                        else m[j] = (k.Name, d.Rank);
                    }
                }
        }
        return [.. byDate.OrderBy(x => x.Date, StringComparer.Ordinal)];
    }
}
