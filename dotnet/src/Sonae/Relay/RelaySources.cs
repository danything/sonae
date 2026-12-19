using System.Text.RegularExpressions;

namespace Sonae;

/// <summary>
/// 中継する源 (src/lib/server/relay.ts の RELAY_SOURCES と同じ)。鍵は /relay/&lt;源&gt; の名前。
/// どれも docs/design.md の 1 章の「地図と声」の規約を読んで、サーバーが取って家の中で使い回してよいと決めたもの。
/// 理由と期限の決め方は relay.ts のコメントと docs/design.md の 2.14 の源の表にある
/// </summary>
public static partial class RelaySources
{
    const string Seg = "[A-Za-z0-9_.-]+";
    static Regex R(string pattern) => new(pattern, RegexOptions.CultureInvariant);
    static Func<string, int> Fixed(int p) => _ => p;

    public static readonly IReadOnlyDictionary<string, RelaySource> All = new Dictionary<string, RelaySource>
    {
        // 気象庁ホームページの雨雲・今後の雨・雷・竜巻・線状降水帯・キキクル・今後の雪のタイルと時刻の表。
        // 古い雨雲・危険度はいまのものと取り違えると危ないので、古いものを返すのは 3 時間まで
        ["jmatile"] = new()
        {
            Upstream = "https://www.jma.go.jp/bosai/jmatile/data/",
            Path = R($@"^(?:nowc|rasrf|risk|map|snow)/(?:{Seg}/)*{Seg}\.(?:png|pbf|json|geojson)\z"),
            Ttl = 60,
            MinTtl = 30,
            StaleFor = 3 * 3600,
            Priority = Fixed(2),
        },
        // 地理院タイル: 写真・活断層図・指定緊急避難場所と指定避難所。避難場所は災害時に要るので残し、写真と活断層図は先に捨てる
        ["gsi"] = new()
        {
            Upstream = "https://cyberjapandata.gsi.go.jp/xyz/",
            Path = R(@"^(?:seamlessphoto/[0-9]{1,2}/[0-9]{1,6}/[0-9]{1,6}\.jpg|afm/[0-9]{1,2}/[0-9]{1,6}/[0-9]{1,6}\.png|(?:skhb0[1-8]|sih|sfh)/10/[0-9]{1,4}/[0-9]{1,4}\.geojson)\z"),
            Ttl = 86_400,
            StaleFor = 86_400,
            Priority = path => ShelterPattern().IsMatch(path) ? 1 : 0,
        },
        // 地理院地図Vector の PMTiles (約 16.9 GB の 1 ファイル)。範囲で読むだけにし、まるごとは取らせない
        ["gsi-vector"] = new()
        {
            Upstream = "https://cyberjapandata.gsi.go.jp/xyz/",
            Path = R(@"^optimal_bvmap-v1/optimal_bvmap-v1\.pmtiles\z"),
            Ttl = 86_400,
            StaleFor = 86_400,
            Priority = Fixed(1),
            Range = RangeMode.Required,
        },
        // 重ねるハザードマップのタイルと、公式の凡例の画像
        ["disaportal"] = new()
        {
            Upstream = "https://disaportaldata.gsi.go.jp/raster/",
            Path = R(@"^[0-9a-z_]{1,64}/[0-9]{1,2}/[0-9]{1,6}/[0-9]{1,6}\.png\z"),
            Ttl = 86_400,
            StaleFor = 86_400,
            Priority = Fixed(1),
        },
        ["disaportal-legend"] = new()
        {
            Upstream = "https://disaportal.gsi.go.jp/hazardmap/copyright/img/",
            Path = R(@"^[0-9a-z_]{1,64}\.png\z"),
            Ttl = 86_400,
            StaleFor = 86_400,
            Priority = Fixed(1),
        },
        // 気象庁ホームページの火山の監視カメラ。カメラのページ (VC は 5 桁だけ) と、撮った時刻の名前の画像
        ["volcam"] = new()
        {
            Upstream = "https://www.data.jma.go.jp/vois/data/obs/",
            Path = R(@"^(?:volcam/volcam\.php|camera/[0-9]{3}_[0-9A-Fa-f]{8}/[0-9]{14}\.jpg)\z"),
            Query = (q, path) =>
            {
                if (!path.EndsWith(".php", StringComparison.Ordinal)) return q.Count == 0 ? "" : null;
                var vc = First(q, "VC") ?? "";
                return q.Count == 1 && FiveDigits().IsMatch(vc) ? $"VC={vc}" : null;
            },
            Ttl = 600,
            StaleFor = 6 * 3600,
            Priority = Fixed(2),
        },
        // 国土地理院の地名検索 API。打った文字を運ぶので、覚えず、ブラウザにも覚えさせない。通すのは q (100 文字まで) だけ
        ["gsi-search"] = new()
        {
            Upstream = "https://msearch.gsi.go.jp/address-search/",
            Path = R(@"^AddressSearch\z"),
            Query = (q, _) =>
            {
                var v = First(q, "q") ?? "";
                return q.Count == 1 && v.Length > 0 && v.Length <= 100 ? $"q={WebUrl.EncodeUriComponent(v)}" : null;
            },
            Ttl = 0,
            Store = false,
            StaleFor = 0,
            Priority = Fixed(0),
            Concurrency = 2,
        },
        // 防災科研 J-SHIS の WMS の地図画像と凡例。各家庭のサーバーが取って覚えてよく、期間の制限も無いと答えをもらった
        // (2026-12-18)。版を変えない差し替えはお知らせを見て捨てる (<see cref="JshisNews"/>)。同時に 2 まで
        ["jshis"] = new()
        {
            Upstream = "https://www.j-shis.bosai.go.jp/map/wms/",
            Path = R(@"^(?:pshm/Y[0-9]{4}|sstrct/V[0-9]{1,2})\z"),
            Query = (q, _) => JshisQuery(q),
            Ttl = 30 * 86_400,
            MaxTtl = 30 * 86_400,
            StaleFor = 30 * 86_400,
            Priority = Fixed(0),
            Types = R(@"^image/png\b"),
            Concurrency = 2,
        },
        // NASA GIBS の Blue Marble (陰影つき)。引いたときの下地。画像が変わらず使い方の制限も無い (CC0) ので長く
        ["gibs"] = new()
        {
            Upstream = "https://gibs.earthdata.nasa.gov/wmts/epsg3857/best/BlueMarble_ShadedRelief/default/GoogleMapsCompatible_Level8/",
            Path = R(@"^[0-9]/[0-9]{1,3}/[0-9]{1,3}\.jpeg\z"),
            Ttl = 86_400,
            StaleFor = 7 * 86_400,
            Priority = Fixed(0),
        },
    };

    /// <summary><c>URLSearchParams#get</c> (最初の値)</summary>
    static string? First(IReadOnlyList<KeyValuePair<string, string>> q, string key) =>
        q.FirstOrDefault(x => x.Key == key) is { Key: not null } kv ? kv.Value : null;

    /// <summary>
    /// J-SHIS の WMS の問い合わせ。画面が組む GetMap (512px の透かした PNG) と GetLegendGraphic だけを通し、決まった順に並べ直す
    /// </summary>
    public static string? JshisQuery(IReadOnlyList<KeyValuePair<string, string>> q)
    {
        string V(string k) => First(q, k) ?? "";
        var n = q.Count;
        if (V("SERVICE") != "WMS" || V("VERSION") != "1.3.0") return null;
        if (V("REQUEST") == "GetMap")
        {
            var bbox = V("BBOX").Split(',');
            var layer = V("LAYERS");
            var ok = n == 11 && bbox.Length == 4 && bbox.All(x => WmsNumber().IsMatch(x)) && V("CRS") == "EPSG:3857" &&
                V("WIDTH") == "512" && V("HEIGHT") == "512" && WmsLayer().IsMatch(layer) && V("STYLES") == "" &&
                V("FORMAT") == "image/png" && V("TRANSPARENT") == "TRUE";
            return ok
                ? $"SERVICE=WMS&VERSION=1.3.0&REQUEST=GetMap&BBOX={string.Join(',', bbox)}&CRS=EPSG:3857&WIDTH=512&HEIGHT=512&LAYERS={layer}&STYLES=&FORMAT=image/png&TRANSPARENT=TRUE"
                : null;
        }
        if (V("REQUEST") == "GetLegendGraphic")
        {
            var layer = V("LAYER");
            var ok = n == 7 && V("SLD_VERSION") == "1.1.0" && WmsLayer().IsMatch(layer) && V("FORMAT") == "image/png" && V("STYLE") == "default";
            return ok ? $"SERVICE=WMS&VERSION=1.3.0&REQUEST=GetLegendGraphic&SLD_VERSION=1.1.0&LAYER={layer}&FORMAT=image/png&STYLE=default" : null;
        }
        return null;
    }

    [GeneratedRegex(@"^(?:skhb|sih|sfh)")]
    private static partial Regex ShelterPattern();

    [GeneratedRegex(@"^[0-9]{5}\z")]
    private static partial Regex FiveDigits();

    [GeneratedRegex(@"^-?[0-9]{1,12}(?:\.[0-9]{1,20})?\z")]
    private static partial Regex WmsNumber();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex WmsLayer();
}
