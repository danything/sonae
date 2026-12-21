using Microsoft.Data.Sqlite;

namespace Sonae;

/// <summary>
/// アプリの DB。接続は 1 本で、使う間はロックを持つ。
/// 初めて使ったときに開く (使わない起動では作らない)
/// </summary>
public sealed class Database(Settings settings) : IDisposable
{
    readonly Lock gate = new();
    SqliteConnection? conn;

    public T Use<T>(Func<SqliteConnection, T> f)
    {
        lock (gate)
        {
            conn ??= Db.Open(settings.DbPath);
            return f(conn);
        }
    }

    public void Use(Action<SqliteConnection> f) => Use<bool>(c =>
    {
        f(c);
        return true;
    });

    public void Dispose()
    {
        lock (gate)
        {
            conn?.Dispose();
            conn = null;
        }
    }
}
