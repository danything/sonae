using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Sonae;

/// <summary>
/// ログインの控え (docs/design.md の 2.6)。DB に持ち、180 日で、使うたびに延ばす
/// (延ばすのは 1 日に 1 回まで)。生の ID は Cookie にだけ置き、DB には SHA-256 (16 進) を持つ
/// </summary>
public sealed class Sessions(Database db, TimeProvider time)
{
    /// <summary>控えの寿命 (秒)。180 日</summary>
    public const long Ttl = 180L * 24 * 60 * 60;
    const long ExtendAfterMs = 24L * 60 * 60 * 1000;

    public sealed record Session(string Id, string Subject, string Name, long ExpiresAt, bool Extended = false);

    /// <summary>https では <c>__Host-</c> を付ける (http では付けられない)</summary>
    public static string CookieName(bool https, string name = "sonae_session") => https ? $"__Host-{name}" : name;

    public static string HashOf(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)));

    long Now => time.GetUtcNow().ToUnixTimeMilliseconds();

    public Session Create(string subject, string name, long ttl = Ttl)
    {
        var now = Now;
        var id = Tokens.New();
        var expiresAt = now + ttl * 1000;
        db.Use(c =>
        {
            Run(c, "INSERT INTO sessions (id_hash, subject, name, created_at, expires_at) VALUES ($1, $2, $3, $4, $5)", HashOf(id), subject, name, now, expiresAt);
            // ついでに切れたものを片付ける
            Run(c, "DELETE FROM sessions WHERE expires_at <= $1", now);
        });
        return new(id, subject, name, expiresAt);
    }

    /// <summary>生きている控えだけ返す。古くなっていれば寿命を延ばす (延ばしたら Extended。extend が false なら延ばさない)</summary>
    public Session? Find(string? id, bool extend = true)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var now = Now;
        var hash = HashOf(id);
        return db.Use(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT subject, name, expires_at FROM sessions WHERE id_hash = $1";
            cmd.Parameters.AddWithValue("$1", hash);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            var (subject, name, expires) = (r.GetString(0), r.GetString(1), r.GetInt64(2));
            if (expires <= now) return null;
            if (!extend || now + Ttl * 1000 - expires < ExtendAfterMs) return new Session(id, subject, name, expires);
            var next = now + Ttl * 1000;
            r.Close();
            Run(c, "UPDATE sessions SET expires_at = $1 WHERE id_hash = $2", next, hash);
            return new Session(id, subject, name, next, Extended: true);
        });
    }

    public void Destroy(string? id)
    {
        if (!string.IsNullOrEmpty(id)) db.Use(c => Run(c, "DELETE FROM sessions WHERE id_hash = $1", HashOf(id)));
    }

    internal static void Run(SqliteConnection c, string sql, params object[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue($"${i + 1}", args[i]);
        cmd.ExecuteNonQuery();
    }
}
