using System.Globalization;
using System.Text.Json;
using Sonae.Sources;

namespace Sonae;

/// <summary>
/// この家 (1 つのサーバー) の設定 (settings.ts。docs/design.md の 2.5)。DB の <c>settings</c> に key ごとに JSON の値で持つ。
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

/// <summary>選んである声の置き場</summary>
public interface IVoiceStore
{
    int? Load();
    /// <summary>by は替えた人 (IdP の sub)</summary>
    void Save(int id, string by);
}

/// <summary>読み上げの声 (VOICEVOX のスタイルの id) の置き場 (DB の settings の voice)</summary>
public sealed class DbVoiceStore(Database db) : IVoiceStore
{
    public int? Load() =>
        HomeSettings.Read(db, "voice") is { ValueKind: JsonValueKind.Number } v && v.GetDouble() is var d && double.IsInteger(d) && d >= 0 && d <= int.MaxValue
            ? (int)d
            : null;

    public void Save(int id, string by) => HomeSettings.Write(db, "voice", id.ToString(CultureInfo.InvariantCulture), by);
}
