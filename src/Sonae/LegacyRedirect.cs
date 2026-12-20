namespace Sonae;

/// <summary>
/// 前の画面の URL (<c>/quakes/[id]</c>・<c>/map</c> など) を、1 つの画面の URL に読み替える (src/lib/view.ts の legacyRedirect)。
/// 共有したリンクとブックマークを生かすため、ログインの後に 301 で送る
/// </summary>
public static class LegacyRedirect
{
    /// <summary>読み替えた先。読み替えるものが無ければ null。rawPath は % を開いていないパス</summary>
    public static string? Of(string rawPath, IReadOnlyList<KeyValuePair<string, string>> query)
    {
        var path = rawPath.TrimEnd('/');
        if (path.Length == 0) path = "/";
        string? Id(string prefix)
        {
            var rest = path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : "";
            if (rest.Length == 0 || rest.Contains('/', StringComparison.Ordinal)) return null;
            return WebUrl.DecodeUriComponent(rest);
        }
        if (Id("/quakes/") is { } quake) return Select("q", quake);
        if (Id("/tsunami/") is { } tsunami) return Select("t", tsunami);
        return path switch
        {
            "/map" => query.FirstOrDefault(x => x.Key == "quake").Value is { Length: > 0 } q ? Select("q", q) : "/",
            "/tsunami" or "/eew" => "/",
            "/about" => "/?about=1",
            _ => null,
        };
    }

    static string Select(string key, string id) => $"/?{key}={WebUrl.FormEncode(id)}";
}
