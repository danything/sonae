using Sonae.Sources;

namespace Sonae.Model;

// 詳しい内容 (Views.Detail) が使う字と決まり。format.ts・model.ts・notice.ts・map/typhoon.ts のうち、詳しい内容だけが使うもの
public static partial class Format
{
    /// <summary>長周期地震動階級の「簡易な現象表現」(model.ts の lgWords)</summary>
    public static string LgWords(string lg) => lg switch
    {
        "0" => "階級 1 未満",
        "1" => "やや大きな揺れ",
        "2" => "大きな揺れ",
        "3" => "非常に大きな揺れ",
        "4" => "極めて大きな揺れ",
        _ => "undefined",
    };

    /// <summary>気象警報・注意報の種別の現象 (model.ts の WARNING_PHENOMENON)</summary>
    public static string WarningPhenomenon(string code) => code switch
    {
        "VPWW55" => "大雨",
        "VPWW56" => "土砂災害",
        "VPWW57" => "高潮",
        "VPWW58" => "暴風",
        "VPWW59" => "波浪",
        "VPWW60" => "大雪",
        "VPWW61" => "その他の注意報",
        _ => "undefined",
    };

    /// <summary>火山の情報の種類の名前 (model.ts の VOLCANO_LABEL)</summary>
    public static string VolcanoLabel(string code) => code switch
    {
        "VFVO50" => "噴火警報・予報",
        "VFVO51" => "火山の状況に関する解説情報",
        "VFVO52" => "噴火に関する火山観測報",
        "VFVO53" => "降灰予報 (定時)",
        "VFVO54" => "降灰予報 (速報)",
        "VFVO55" => "降灰予報 (詳細)",
        "VFVO56" => "噴火速報",
        "VFVO60" => "推定噴煙流向報",
        _ => "undefined",
    };

    /// <summary>情報源の名前 (SOURCE_LABEL。無いものは JS と同じく "undefined")</summary>
    public static string SourceName(string source) => SourceLabel.GetValueOrDefault(source, "undefined");

    /// <summary>訓練・試験の緊急地震速報に添える文 (format.ts の EEW_DRILL_NOTE)</summary>
    public static string EewDrillNote(string status) => status switch
    {
        "training" => "訓練の緊急地震速報です。実際の地震ではありません。",
        "test" => "試験の緊急地震速報です。実際の地震ではありません。",
        _ => "",
    };

    // notice.ts

    public const string EewNotice =
        "緊急地震速報は、Wolfx Project と P2P地震情報が中継したものを表示しています。どちらも気象庁の公式の配信ではなく、無保証です。遅れたり届かなかったりすることがあります。到達予測時刻は表示しません。";

    public const string AxisEewNotice =
        "この sonae は、AXIS (合同会社プリオリス) から受けた緊急地震速報も表示しています。AXIS は、災害・気象の情報を処理して伝える仕組みを試すための、実験のためのサービスです。届くことも、遅れずに届くことも保証されていません。";

    public const string EewIntNote = "予測震度は気象庁の発表の値です。±1 程度の誤差があり、続報で変わることがあります。";

    public const string EewJmaUrl = "https://www.jma.go.jp/jma/kishou/know/jishin/eew/shikumi/shousai.html";

    public const string BosaiNote =
        "気象庁 XML が取れなかった間に、気象庁ホームページの JSON から受けた情報です (気象庁 XML の予備)。気象庁 XML の同じ報が届いたら、そちらに置き換えます。";

    static readonly Dictionary<string, int> Bearing = new()
    {
        ["北"] = 0,
        ["北東"] = 45,
        ["東"] = 90,
        ["南東"] = 135,
        ["南"] = 180,
        ["南西"] = 225,
        ["西"] = 270,
        ["北西"] = 315,
    };

    /// <summary>台風の円の半径 (km。map/typhoon.ts の circleOf の km を丸めたもの)。片寄った円は向かい合う 2 つの半径の平均</summary>
    public static double CircleKm(IReadOnlyList<CircleAxis> axes)
    {
        if (axes.Count == 2 && axes[0].Direction is { } da && axes[1].Direction is { } db &&
            Bearing.TryGetValue(da, out var ta) && Bearing.TryGetValue(db, out var tb) && Math.Abs(ta - tb) == 180)
            return Math.Floor((axes[0].Km + axes[1].Km) / 2 + 0.5);
        return Math.Floor((axes.Count == 0 ? double.NegativeInfinity : axes.Max(x => x.Km)) + 0.5);
    }

    /// <summary>津波の予報区の並びの出どころ (model.ts の tsunamiAreasSource)</summary>
    public static string? TsunamiAreasSource(Tsunami t) => t.AreasSource ?? (t.Sources.Contains("jma") ? "jma" : t.Sources.LastOrDefault());

    /// <summary>JS の `${n}` (数の字)</summary>
    public static string Num(double n) => Json.NumberText(n);

    /// <summary>JS の toFixed</summary>
    public static string Fixed(double n, int digits) => ForeignJs.ToFixed(n, digits);
}
