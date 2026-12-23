using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace Sonae;

/// <summary>市町村等の名前と、台風の暴風域に入る確率の電文の地域のコード (cities.json)</summary>
public sealed record CityArea(string Name, string Area);

/// <summary>静的なファイル 1 つ (assets.json の files)</summary>
public sealed record StaticFile(string FullPath, string Type, string ETag, string? Cache);

/// <summary>
/// 画面のファイル (bun src/web/build.ts の出力)。入口の JS・CSS・先に読む JS と、wwwroot のファイルを配る。
/// GET と HEAD だけ、ログインより前に配る (X-Frame-Options も付けない)。
/// 型と ETag は組んだときに決めたもの (中身の BLAKE2b の先 16 桁)、Last-Modified は組んだ時刻、
/// If-None-Match (先に見る) と If-Modified-Since で 304。名前に hash の付いたもの (/_app/immutable/) は 1 年、
/// 地図に描く形と位置の表は 1 時間覚えさせる (Cache-Control が無いと Cloudflare が覚えず、見る人ごとに 1 MB ほど送る)。
/// 組んだものが無ければ (手元の試験など) 何も配らず、画面は入口の JS 無しで描く
/// </summary>
public sealed class WebAssets
{
    const string ImmutablePrefix = "/_app/immutable/";
    static readonly string[] MapData = ["/areas/", "/plates/", "/cameras/", "/traveltime/", "/map/"];

    static string? CacheOf(string path) =>
        path.StartsWith(ImmutablePrefix, StringComparison.Ordinal) ? "public,max-age=31536000,immutable"
        : MapData.Any(d => path.StartsWith(d, StringComparison.Ordinal)) ? "public,max-age=3600"
        : null;

    public string? Entry { get; init; }
    public IReadOnlyList<string> Styles { get; init; } = [];
    public IReadOnlyList<string> Preload { get; init; } = [];
    /// <summary>管理画面だけが読む JS と CSS</summary>
    public IReadOnlyList<string> Admin { get; init; } = [];
    public FrozenDictionary<string, StaticFile> Files { get; init; } = FrozenDictionary<string, StaticFile>.Empty;
    /// <summary>組んだ時刻 (HTTP の日付の形)</summary>
    public string BuiltAt { get; init; } = "";
    long BuiltAtSeconds => DateTimeOffset.TryParse(BuiltAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUnixTimeSeconds() : 0;

    /// <summary>
    /// 市町村等のコードから、名前と、台風の暴風域に入る確率の電文の地域のコード (static/areas/cities.json の 1・5 列目)。
    /// 詳しい内容の「住んでいる地域が暴風域に入る確率」に使う。初めて引くときに読む。無ければ null
    /// </summary>
    public CityArea? ProbabilityArea(string code) => areas.Value.GetValueOrDefault(code);

    readonly Lazy<FrozenDictionary<string, CityArea>> areas;

    public WebAssets() => areas = new(() => ReadAreas(Files.GetValueOrDefault("/areas/cities.json")?.FullPath));

    /// <summary>cities.json (<c>{ コード: [名前, …, 確率の地域, …] }</c>) から、コードと、名前・確率の地域の表を作る</summary>
    public static FrozenDictionary<string, CityArea> ReadAreas(string? path)
    {
        if (path is null || !File.Exists(path)) return FrozenDictionary<string, CityArea>.Empty;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var map = new Dictionary<string, CityArea>(StringComparer.Ordinal);
        foreach (var c in doc.RootElement.EnumerateObject())
            if (c.Value.ValueKind == JsonValueKind.Array && c.Value.GetArrayLength() > 4 && c.Value[4].GetString() is { Length: > 0 } area)
                map[c.Name] = new(c.Value[0].GetString() ?? "", area);
        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public static WebAssets Load(string dir)
    {
        var path = Path.Combine(dir, "assets.json");
        if (!File.Exists(path)) return new WebAssets();
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        static List<string> Strings(JsonElement e, string name) =>
            e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? [.. a.EnumerateArray().Select(x => x.GetString() ?? "")] : [];
        var www = Path.Combine(dir, "wwwroot");
        var files = new Dictionary<string, StaticFile>(StringComparer.Ordinal);
        if (root.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Object)
            foreach (var f in fs.EnumerateObject())
                files[f.Name] = new StaticFile(
                    Path.Combine(www, f.Name.TrimStart('/')),
                    f.Value.GetProperty("type").GetString() ?? "application/octet-stream",
                    f.Value.GetProperty("etag").GetString() ?? "",
                    CacheOf(f.Name));
        return new WebAssets
        {
            Entry = root.TryGetProperty("entry", out var e) ? e.GetString() : null,
            Styles = Strings(root, "styles"),
            Preload = Strings(root, "preload"),
            Admin = Strings(root, "admin"),
            BuiltAt = root.TryGetProperty("builtAt", out var b) ? b.GetString() ?? "" : "",
            Files = files.ToFrozenDictionary(StringComparer.Ordinal),
        };
    }

    /// <summary>ファイルがあれば配って true。無ければ何もせず false (ほかの道へ)</summary>
    public async Task<bool> TryServe(HttpContext http)
    {
        var req = http.Request;
        if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method)) return false;
        if (!Files.TryGetValue(req.Path.Value ?? "", out var file)) return false;
        // 組んだものが欠けていたら、ヘッダーを書く前に知らない道として扱う
        var info = new FileInfo(file.FullPath);
        if (!info.Exists) return false;
        var res = http.Response;
        res.ContentType = file.Type;
        res.Headers.LastModified = BuiltAt;
        res.Headers.ETag = file.ETag;
        if (file.Cache is not null) res.Headers.CacheControl = file.Cache;
        if (Fresh(req, file.ETag))
        {
            res.StatusCode = StatusCodes.Status304NotModified;
            return true;
        }
        res.ContentLength = info.Length;
        if (!HttpMethods.IsHead(req.Method)) await res.SendFileAsync(file.FullPath, http.RequestAborted);
        return true;
    }

    /// <summary>304 を返すか (If-None-Match を先に見る。日付は秒で比べる)</summary>
    bool Fresh(HttpRequest req, string etag)
    {
        if (req.Headers.TryGetValue("if-none-match", out var inm))
        {
            var header = string.Join(", ", inm.ToArray());
            if (header == etag) return true;
            foreach (var value in header.Split(','))
            {
                var tag = value.Trim();
                if (tag == etag || tag == "*" || tag == $"W/{etag}") return true;
            }
            return false;
        }
        if (!req.Headers.TryGetValue("if-modified-since", out var ims)) return false;
        var since = Sources.Time.Parse(ims.ToString());
        return double.IsFinite(since) && BuiltAtSeconds <= Math.Truncate(since / 1000);
    }
}
