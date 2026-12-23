using System.Text.Json;
using Sonae.Sources;

namespace Sonae;

/// <summary>
/// この家 (1 つのサーバー) の設定 (docs/design.md の 2.5)。DB の <c>settings</c> に key ごとに JSON の値で持つ。
/// 端末ごとの好み (音・読み上げのオン/オフなど) は端末の localStorage で、ここには置かない
/// </summary>
public static class HomeSettings
{
    /// <summary>覚えた値。無い・読めなければ null</summary>
    public static JsonElement? Read(Database db, string key)
    {
        var text = db.Use(c => Sql.Text(c, "SELECT value FROM settings WHERE key = ?", key));
        if (text is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>値 (JSON の文字) を覚える。by は替えた人</summary>
    public static void Write(Database db, string key, string json, string by, long? now = null) => db.Use(c => Sql.Run(c, """
        INSERT INTO settings (key, value, updated_by, updated_at) VALUES (?, ?, ?, ?)
        ON CONFLICT (key) DO UPDATE SET value = excluded.value, updated_by = excluded.updated_by,
          updated_at = excluded.updated_at
        """, key, json, by, now ?? Time.NowMs()));
}
