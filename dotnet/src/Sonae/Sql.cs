using Microsoft.Data.Sqlite;

namespace Sonae;

/// <summary>
/// SQL の小さな道具。文は Bun 版と同じ <c>?</c> の置き場で書き、順に <c>$1</c>・<c>$2</c>… に替えて値を渡す
/// </summary>
public static class Sql
{
    static SqliteCommand Command(SqliteConnection c, string sql, object?[] args)
    {
        var cmd = c.CreateCommand();
        var n = 0;
        var text = new System.Text.StringBuilder(sql.Length + 8);
        foreach (var ch in sql)
        {
            if (ch == '?') text.Append('$').Append(++n);
            else text.Append(ch);
        }
        cmd.CommandText = text.ToString();
        for (var i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue($"${i + 1}", args[i] ?? DBNull.Value);
        return cmd;
    }

    /// <summary>書き換えた行の数</summary>
    public static int Run(SqliteConnection c, string sql, params object?[] args)
    {
        using var cmd = Command(c, sql, args);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>最初の行の最初の列 (無ければ null)</summary>
    public static object? Scalar(SqliteConnection c, string sql, params object?[] args)
    {
        using var cmd = Command(c, sql, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    /// <summary>最初の列を文字で (無い・NULL は null)</summary>
    public static string? Text(SqliteConnection c, string sql, params object?[] args) => Scalar(c, sql, args) as string;

    /// <summary>行があるか</summary>
    public static bool Exists(SqliteConnection c, string sql, params object?[] args)
    {
        using var cmd = Command(c, sql, args);
        using var r = cmd.ExecuteReader();
        return r.Read();
    }

    /// <summary>全部の行の最初の列を文字で</summary>
    public static List<string> Texts(SqliteConnection c, string sql, params object?[] args)
    {
        using var cmd = Command(c, sql, args);
        using var r = cmd.ExecuteReader();
        var out_ = new List<string>();
        while (r.Read()) out_.Add(r.GetString(0));
        return out_;
    }

    /// <summary>全部の行 (列は読み手が取る)</summary>
    public static List<T> Rows<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> read, params object?[] args)
    {
        using var cmd = Command(c, sql, args);
        using var r = cmd.ExecuteReader();
        var out_ = new List<T>();
        while (r.Read()) out_.Add(read(r));
        return out_;
    }
}
