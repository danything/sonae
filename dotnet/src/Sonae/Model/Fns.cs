using Sonae.Sources;

namespace Sonae.Model;

// src/lib/model.ts の関数のうち、サーバーが使うもの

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
