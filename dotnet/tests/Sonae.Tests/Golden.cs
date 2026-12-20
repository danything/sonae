using System.Text.Json.Nodes;

namespace Sonae.Tests;

/// <summary>
/// Bun 版の出力 (golden) と比べる道具。golden は <c>dotnet/compare/golden/*.ts</c> が Bun 版の読み手で
/// tests/fixtures を読んで作り、<c>Golden/&lt;組&gt;.json</c> ({ 名前: 出力 }) に置く。比べるのは JSON の中身
/// (キーの並びは見ない。数は値で比べる)
/// </summary>
public static class Golden
{
    /// <summary>リポジトリの直下 (tests/fixtures がある所)</summary>
    public static readonly string Root = FindRoot();

    static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "tests", "fixtures")) && Directory.Exists(Path.Combine(d.FullName, "dotnet")))
                return d.FullName;
        throw new InvalidOperationException("tests/fixtures が見つかりません");
    }

    public static string Fixture(string path) => File.ReadAllText(Path.Combine(Root, "tests", "fixtures", path));

    static readonly Dictionary<string, JsonObject> Loaded = [];
    static readonly Lock Gate = new();

    public static JsonNode? Expected(string group, string name)
    {
        JsonObject all;
        lock (Gate)
        {
            if (!Loaded.TryGetValue(group, out all!))
            {
                all = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "dotnet", "tests", "Sonae.Tests", "Golden", $"{group}.json")))!.AsObject();
                Loaded[group] = all;
            }
        }
        if (!all.TryGetPropertyValue(name, out var v)) throw new InvalidOperationException($"golden {group}/{name} がありません");
        return v?.DeepClone();
    }

    /// <summary>golden の名前の一覧 (DynamicData で並べる)</summary>
    public static IEnumerable<object[]> Names(string group) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "dotnet", "tests", "Sonae.Tests", "Golden", $"{group}.json")))!
            .AsObject().Select(p => new object[] { p.Key });

    /// <summary>golden と同じ中身か。違えば、違う所の道筋を出して落とす</summary>
    public static void AssertSame(string group, string name, string actualJson)
    {
        var expected = Expected(group, name);
        var actual = JsonNode.Parse(actualJson);
        var diff = Diff(expected, actual, "$");
        if (diff is not null) Assert.Fail($"{group}/{name}: {diff}\n期待: {Short(expected)}\n実際: {Short(actual)}");
    }

    static string Short(JsonNode? n)
    {
        var s = n?.ToJsonString() ?? "null";
        return s.Length > 2000 ? s[..2000] + "…" : s;
    }

    /// <summary>最初の違い (無ければ null)</summary>
    public static string? Diff(JsonNode? a, JsonNode? b, string path)
    {
        switch (a, b)
        {
            case (null, null):
                return null;
            case (JsonObject x, JsonObject y):
                foreach (var (k, v) in x)
                {
                    if (!y.TryGetPropertyValue(k, out var w)) return $"{path}.{k} が無い (期待 {v?.ToJsonString()})";
                    if (Diff(v, w, $"{path}.{k}") is { } d) return d;
                }
                foreach (var (k, w) in y)
                    if (!x.ContainsKey(k)) return $"{path}.{k} が余計 ({w?.ToJsonString()})";
                return null;
            case (JsonArray x, JsonArray y):
                if (x.Count != y.Count) return $"{path} の数が違う (期待 {x.Count}、実際 {y.Count})";
                for (var i = 0; i < x.Count; i++)
                    if (Diff(x[i], y[i], $"{path}[{i}]") is { } d) return d;
                return null;
            case (JsonValue x, JsonValue y):
                if (x.TryGetValue<double>(out var p) && y.TryGetValue<double>(out var q))
                    return p == q ? null : $"{path}: 期待 {p}、実際 {q}";
                return x.ToJsonString() == y.ToJsonString() ? null : $"{path}: 期待 {x.ToJsonString()}、実際 {y.ToJsonString()}";
            default:
                return $"{path}: 期待 {a?.ToJsonString() ?? "null"}、実際 {b?.ToJsonString() ?? "null"}";
        }
    }
}
