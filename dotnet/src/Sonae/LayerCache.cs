using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Sonae.Sources;

namespace Sonae;

/// <summary>
/// 地図の層のために外から取ったものを、層ごとに 1 行で置く (表 <c>layer_cache</c>。src/lib/server/layer-cache.ts・docs/design.md の 2.5)。
/// 取り直すまで前のものを出し、起動し直しても間隔の前には取り直さないために使う
/// </summary>
public sealed class LayerCache(Database db)
{
    public sealed record Row<T>(string FetchedAt, T Data);

    /// <summary>置いてあるもの。無い・JSON が読めなければ null</summary>
    public Row<T>? Get<T>(string id, JsonTypeInfo<T> type)
    {
        var row = db.Use(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT fetched_at, data FROM layer_cache WHERE id = $1";
            cmd.Parameters.AddWithValue("$1", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? (FetchedAt: r.GetString(0), Data: r.GetString(1)) : default((string FetchedAt, string Data)?);
        });
        if (row is not { } x) return null;
        try
        {
            return JsonSerializer.Deserialize(x.Data, type) is { } data ? new Row<T>(x.FetchedAt, data) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Put<T>(string id, T data, JsonTypeInfo<T> type, string? fetchedAt = null) => db.Use(c => Sql.Run(c,
        "INSERT INTO layer_cache (id, fetched_at, data) VALUES (?, ?, ?) ON CONFLICT (id) DO UPDATE SET fetched_at = excluded.fetched_at, data = excluded.data",
        id, fetchedAt ?? Time.NowIso(), JsonSerializer.Serialize(data, type)));
}
