using System.Text.RegularExpressions;

namespace Sonae.Sources;

/// <summary>
/// 災害時の通行止めの GeoJSON の URL を、国土交通省 道路局のトップページから自動で見つける
/// (src/lib/server/sources/road-discover.ts・docs/design.md の 2.12)。
/// <list type="bullet">
/// <item>トップページ (<see cref="ListUrl"/>) を 3 時間ごとに読み、災害のページ (<c>/road/saigai/&lt;名前&gt;/</c>) へのリンクを探す</item>
/// <item>災害ごとに地図のページ (<c>/road/saigai/&lt;名前&gt;/map/map.html</c>) を読み、地図が読む GeoJSON のパスと災害の名前を取る</item>
/// <item>使う URL は <see cref="DiscoveredGeojson"/> の形 (www.mlit.go.jp の道路規制情報と ETC2.0 の速度) だけ。
/// ページに書いてあっても、形の違う URL は捨てる (サーバーが取得する先を、決まった形の URL に絞る)</item>
/// <item>どちらのページも条件付きで取る。トップページが 304 なら、地図のページは読まない</item>
/// </list>
/// 見つけたものは表 layer_cache に 1 行で置く (起動し直しても、3 時間たつまで読み直さない)
/// </summary>
public static partial class RoadDiscover
{
    /// <summary>道路局のトップページ。災害のページへのバナーが並ぶ (2026-11-21 に確かめた)</summary>
    public const string ListUrl = "https://www.mlit.go.jp/road/index.html";
    public const double IntervalMs = 3 * 60 * 60_000;
    /// <summary>ページ 1 つの大きさの上限 (トップページは 21KB、地図のページは 6KB だった)</summary>
    const int PageMaxBytes = 2 * 1024 * 1024;
    /// <summary>災害の数の上限 (ページの作りが変わって、関係の無いリンクを大量に読まないため)</summary>
    const int MaxDisasters = 10;
    const string CacheId = "road:discover";

    /// <summary>試しに作ったページ (「【テスト】霞ヶ関地震」) の名前。リンクされていなくても除く</summary>
    static readonly HashSet<string> Skip = ["test"];

    /// <summary>災害のページのパス。名前は英小文字・数字・<c>_</c>・<c>-</c> だけ</summary>
    [GeneratedRegex(@"^/road/saigai/([a-z0-9_-]+)/(?:index\.html)?\z")]
    private static partial Regex DisasterPage();

    /// <summary>
    /// 見つけた GeoJSON として使ってよい URL の形。www.mlit.go.jp の災害のページの下にある、道路規制情報 (<c>dourokisei*.geojson</c>) と
    /// ETC2.0 の速度 (<c>ETC2.0_speed_data*.geojson</c>) だけ。通行実績 (<c>tukoujisseki.geojson</c>) などは読まない
    /// </summary>
    [GeneratedRegex(@"^https://www\.mlit\.go\.jp/road/saigai/[a-z0-9_-]+/map/json/(?:dourokisei|ETC2\.0_speed_data)[A-Za-z0-9_.-]*\.geojson\z")]
    public static partial Regex DiscoveredGeojson();

    [GeneratedRegex("<title>[^<]*道路[^<]*国土交通省[^<]*</title>")]
    private static partial Regex ListTitle();

    [GeneratedRegex("href" + ForeignJs.Space + "*=" + ForeignJs.Space + "*[\"']([^\"'<>]+)[\"']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Href();

    [GeneratedRegex("<title>([^<]*)</title>")]
    private static partial Regex Title();

    [GeneratedRegex("^" + ForeignJs.Space + "*道路" + ForeignJs.Space + "*:" + ForeignJs.Space + "*")]
    private static partial Regex TitleHead();

    [GeneratedRegex(ForeignJs.Space + "*-" + ForeignJs.Space + "*国土交通省" + ForeignJs.Space + "*\\z")]
    private static partial Regex TitleTail();

    [GeneratedRegex(ForeignJs.Space + "*[^\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]*マップ" + ForeignJs.Space + "*\\z")]
    private static partial Regex TitleMap();

    [GeneratedRegex("[\"']([^\"'\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff<>]+\\.geojson)[\"']")]
    private static partial Regex GeojsonPath();

    public static string DisasterMapUrl(string slug) => $"https://www.mlit.go.jp/road/saigai/{slug}/map/map.html";

    /// <summary>
    /// JS の <c>new URL(rel, base)</c>。読めなければ null。.NET の Uri はパスの <c>%72</c> などを戻すが、JS は戻さず、戻さないパスは
    /// 決まった形 (<c>%</c> を含まない) に合わないので、パスに <c>%</c> があれば読まない
    /// </summary>
    static Uri? Resolve(string rel, string @base) =>
        rel.Split('?', '#')[0].Contains('%', StringComparison.Ordinal) ? null : Uri.TryCreate(new Uri(@base), rel, out var u) ? u : null;

    /// <summary>
    /// 道路局のトップページから、災害のページの名前 (<c>r8kumamoto</c>) を並べる。
    /// タイトルが道路局のものでなければ、ページの作りが変わったとみなして例外
    /// </summary>
    public static List<string> DisasterSlugs(string html)
    {
        if (!ListTitle().IsMatch(html)) throw new FormatException("道路局のトップページのタイトルが見当たりません");
        var output = new List<string>();
        foreach (Match m in Href().Matches(html))
        {
            if (Resolve(ForeignJs.Trim(m.Groups[1].Value), ListUrl) is not { } u) continue;
            // http のリンクも同じページとして扱う (取得する URL は、名前から https で作り直す)
            if (u.Host != "www.mlit.go.jp") continue;
            if (u.Scheme is not ("https" or "http")) continue;
            var page = DisasterPage().Match(u.AbsolutePath);
            if (!page.Success) continue;
            var slug = page.Groups[1].Value;
            if (Skip.Contains(slug) || output.Contains(slug)) continue;
            if (output.Count >= MaxDisasters) break;
            output.Add(slug);
        }
        return output;
    }

    /// <summary>地図のページから、災害の名前と GeoJSON の URL を取る。形の違う URL は捨てる</summary>
    public static (string Name, List<string> Urls) ReadDisasterMap(string html, string slug)
    {
        var @base = DisasterMapUrl(slug);
        var title = Title().Match(html) is { Success: true } t ? t.Groups[1].Value : "";
        // 「道路：令和８年熊本地震 通れるマップ - 国土交通省」(間は全角の空白) →「令和8年熊本地震」
        var name = JsJson.Nfkc(title);
        name = TitleHead().Replace(name, "", 1);
        name = TitleTail().Replace(name, "", 1);
        name = TitleMap().Replace(name, "", 1);
        name = ForeignJs.Trim(name);
        if (name.Length == 0) name = slug;
        var urls = new List<string>();
        foreach (Match m in GeojsonPath().Matches(html))
        {
            if (Resolve(m.Groups[1].Value, @base) is not { } r) continue;
            var u = r.AbsoluteUri;
            // 同じ災害の下にあるものだけ (ほかの災害の GeoJSON を、この災害の名前で出さない)
            if (DiscoveredGeojson().IsMatch(u)
                && u.StartsWith($"https://www.mlit.go.jp/road/saigai/{slug}/map/json/", StringComparison.Ordinal)
                && !urls.Contains(u))
                urls.Add(u);
        }
        return (name, urls);
    }

    public static Discovered? Discovered(Database db) => new LayerCache(db).Get(CacheId, RoadsJson.Relaxed.Discovered)?.Data;

    /// <summary>見つけた GeoJSON の URL をまとめる</summary>
    public static List<string> DiscoveredUrls(Discovered? d) => [.. (d?.Disasters ?? []).SelectMany(x => x.Urls).Distinct()];

    /// <summary>自動の発見を使うか。既定はオン。<c>SONAE_ROAD_DISCOVER=off</c> で切る</summary>
    public static bool On(string? env) => env is null || ForeignJs.Trim(env).ToLowerInvariant() != "off";

    public static bool On() => On(Environment.GetEnvironmentVariable("SONAE_ROAD_DISCOVER"));

    public sealed record Problem(string Name, string Error);

    /// <summary>
    /// トップページと地図のページを読み、見つけたものを表に置いて返す。トップページが読めなければ例外 (前に見つけたものは表に残る)。
    /// 地図のページが読めない災害は、前に見つけたものを使い続け、理由を Problems に入れる
    /// </summary>
    public static async Task<(Discovered Data, List<Problem> Problems)> DiscoverOnce(Database db, HttpClient http, CancellationToken stop, Func<double> now)
    {
        var cache = new LayerCache(db);
        var prev = cache.Get(CacheId, RoadsJson.Relaxed.Discovered)?.Data;
        var checkedAt = ForeignJs.Iso(now());
        var res = await Roads.FetchGoJp(http, ListUrl, stop, "text/html", prev?.Etag, prev?.Modified, PageMaxBytes);
        if (res is null && prev is not null)
        {
            var same = prev with { CheckedAt = checkedAt };
            cache.Put(CacheId, same, RoadsJson.Relaxed.Discovered, checkedAt);
            return (same, []);
        }
        if (res is null) throw new GoJpException($"{ListUrl} が前のものが無いのに 304 を返しました");
        var slugs = DisasterSlugs(res.Text);
        var problems = new List<Problem>();
        var disasters = new List<Disaster>();
        // 1 つずつ順に読む (同じホストへ並行して取得しない)
        foreach (var slug in slugs)
        {
            if (stop.IsCancellationRequested) break;
            var before = prev?.Disasters.Find(d => d.Slug == slug);
            try
            {
                var page = await Roads.FetchGoJp(http, DisasterMapUrl(slug), stop, "text/html", before?.Etag, before?.Modified, PageMaxBytes);
                if (page is null)
                {
                    if (before is not null) disasters.Add(before);
                    continue;
                }
                var (name, urls) = ReadDisasterMap(page.Text, slug);
                if (urls.Count == 0) throw new FormatException($"{name} の地図のページに GeoJSON が見当たりません");
                disasters.Add(new Disaster { Slug = slug, Name = name, Urls = urls, Etag = page.Etag, Modified = page.Modified });
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                var name = before?.Name ?? slug;
                problems.Add(new Problem(name, $"{name} の地図のページが読めません: {Fetching.Describe(e)}"));
                if (before is not null) disasters.Add(before);
            }
        }
        // 地図のページが読めなかったときは、トップページの ETag を残さない (次も地図のページを読み直す)
        var data = problems.Count > 0
            ? new Discovered { CheckedAt = checkedAt, Disasters = disasters }
            : new Discovered { Etag = res.Etag, Modified = res.Modified, CheckedAt = checkedAt, Disasters = disasters };
        if (!stop.IsCancellationRequested) cache.Put(CacheId, data, RoadsJson.Relaxed.Discovered, checkedAt);
        return (data, problems);
    }
}
