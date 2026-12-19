using System.Text.Json;
using Sonae.Sources;

namespace Sonae;

/// <summary>置いてある層。<c>Data</c> は置いた JSON を読んだもの</summary>
public sealed record CachedLayer(string FetchedAt, JsonElement Data);

/// <summary>
/// 地図の層のために外から取ったものを、層ごとに 1 行で置く (表 <c>layer_cache</c>。layer-cache.ts。docs/design.md の 2.5)。
/// 取り直すまで前のものを出し、起動し直しても間隔 (海しるは 1 日 1 回) の前には取り直さないために使う。
/// </summary>
public sealed class LayerCache(Database db)
{
    /// <summary>置いてある層。無い・JSON が読めなければ null</summary>
    public CachedLayer? Get(string id)
    {
        var row = db.Use(c => Sql.Rows(c, "SELECT fetched_at, data FROM layer_cache WHERE id = ?", r => (r.GetString(0), r.GetString(1)), id));
        if (row.Count == 0) return null;
        try
        {
            return new CachedLayer(row[0].Item1, ForeignJs.ParseJson(row[0].Item2));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>JSON の文字で置く。時刻を渡さなければいま</summary>
    public void Put(string id, string json, string? fetchedAt = null) =>
        db.Use(c => Sql.Run(c,
            "INSERT INTO layer_cache (id, fetched_at, data) VALUES (?, ?, ?) ON CONFLICT (id) DO UPDATE SET fetched_at = excluded.fetched_at, data = excluded.data",
            id, fetchedAt ?? Time.NowIso(), json));
}
