using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Sonae.Sources;

namespace Sonae;

/// <summary>置いてある層。<c>Data</c> は置いた JSON を読んだもの</summary>
public sealed record CachedLayer(string FetchedAt, JsonElement Data);

/// <summary>
/// 地図の層のために外から取ったものを、層ごとに 1 行で置く (表 <c>layer_cache</c>。layer-cache.ts。docs/design.md の 2.5)。
/// 取り直すまで前のものを出し、起動し直しても間隔 (海しるは 1 日 1 回) の前には取り直さないために使う
/// </summary>
public sealed class LayerCache(Database db)
{
    public sealed record Row<T>(string FetchedAt, T Data);

    (string FetchedAt, string Data)? Raw(string id)
    {
        var row = db.Use(c => Sql.Rows(c, "SELECT fetched_at, data FROM layer_cache WHERE id = ?", r => (r.GetString(0), r.GetString(1)), id));
        return row.Count == 0 ? null : row[0];
    }

    /// <summary>置いてある層 (形を確かめずに JSON のまま)。無い・JSON が読めなければ null</summary>
    public CachedLayer? Get(string id)
    {
        if (Raw(id) is not { } x) return null;
        try
        {
            return new CachedLayer(x.FetchedAt, ForeignJs.ParseJson(x.Data));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>置いてあるもの (型に読む)。無い・JSON が読めなければ null</summary>
    public Row<T>? Get<T>(string id, JsonTypeInfo<T> type)
    {
        if (Raw(id) is not { } x) return null;
        try
        {
            return JsonSerializer.Deserialize(x.Data, type) is { } data ? new Row<T>(x.FetchedAt, data) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>JSON の文字で置く。時刻を渡さなければいま</summary>
    public void Put(string id, string json, string? fetchedAt = null) =>
        db.Use(c => Sql.Run(c,
            "INSERT INTO layer_cache (id, fetched_at, data) VALUES (?, ?, ?) ON CONFLICT (id) DO UPDATE SET fetched_at = excluded.fetched_at, data = excluded.data",
            id, fetchedAt ?? Time.NowIso(), json));

    public void Put<T>(string id, T data, JsonTypeInfo<T> type, string? fetchedAt = null) =>
        Put(id, JsonSerializer.Serialize(data, type), fetchedAt);
}
