using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>その間の最大。At は分 (1970 年から)</summary>
public sealed record Peak(long Minute, int Count);

/// <summary>1 回の発表ごとの Web Push。Ms は発表から最後の 1 台に渡し終えるまで</summary>
public sealed record PushRow(string Type, long At, long Ok, long Gone, long Error, long Dropped, long? Ms);

/// <summary>
/// 管理画面の統計 (docs/design.md の 2.16)。数だけを残し、IP アドレスや宛先は持たない。30 日で消す。
/// 数えるのは、公開モードで管理画面があるときだけ
/// </summary>
public sealed class UsageStats(Database db, Settings settings, TimeProvider time) : BackgroundService
{
    public const int Days = 30;
    const long DayMs = 24 * 60 * 60_000;

    /// <summary>起動した時刻 (ミリ秒)</summary>
    public long Started { get; } = time.GetUtcNow().ToUnixTimeMilliseconds();

    readonly Lock gate = new();
    int open, peak;
    readonly Dictionary<(string Type, long At), PushRow> sent = [];

    long NowMs => time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>いま開いている SSE の数</summary>
    public int Open
    {
        get { lock (gate) return open; }
    }

    /// <summary>SSE が 1 つ開いた。閉じたら Dispose する</summary>
    public IDisposable Enter()
    {
        lock (gate) peak = Math.Max(peak, ++open);
        return new Left(this);
    }

    sealed class Left(UsageStats stats) : IDisposable
    {
        public void Dispose()
        {
            lock (stats.gate) stats.open--;
        }
    }

    /// <summary>Web Push を 1 つ送った (か、送らずに捨てた) 結果</summary>
    public void Delivered(Notice n, string result)
    {
        if (!settings.Admin) return;
        var at = Announced(n);
        var now = NowMs;
        if (!double.IsFinite(at)) at = now;
        var key = (n.Event.Type, (long)at);
        lock (gate)
        {
            var r = sent.GetValueOrDefault(key) ?? new(key.Type, key.Item2, 0, 0, 0, 0, null);
            sent[key] = result switch
            {
                "ok" => r with { Ok = r.Ok + 1, Ms = now - key.Item2 },
                "gone" => r with { Gone = r.Gone + 1 },
                "dropped" => r with { Dropped = r.Dropped + 1 },
                _ => r with { Error = r.Error + 1 },
            };
        }
    }

    /// <summary>発表の時刻 (<see cref="Notice.At"/> は地震の起きた時刻のことがある)。取消は、受けた時刻</summary>
    static double Announced(Notice n) => Time.Parse(n.Event.Data switch
    {
        Eew x => x.Cancelled ? x.UpdatedAt : x.IssuedAt,
        Quake x => x.Cancelled ? x.UpdatedAt : x.Reports.LastOrDefault()?.ReportedAt ?? x.UpdatedAt,
        Tsunami x => x.Cancelled ? x.UpdatedAt : x.IssuedAt,
        Advisory x => x.Cancelled ? x.UpdatedAt : x.ReportedAt,
        Volcano x => x.Cancelled ? x.UpdatedAt : x.ReportedAt,
        WeatherWarning x => x.ReportedAt,
        WeatherInfo x => x.Cancelled ? x.UpdatedAt : x.ReportedAt,
        _ => null,
    });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Admin) return;
        var minute = NowMs / 60_000;
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, (minute + 1) * 60_000 - NowMs)), time, stoppingToken);
                Write(minute);
                minute = NowMs / 60_000;
            }
        }
        catch (OperationCanceledException)
        {
            Write(minute);
        }
    }

    /// <summary>この分の最大と、送った数を書く</summary>
    internal void Write(long minute)
    {
        int count;
        lock (gate) (count, peak) = (peak, open);
        try
        {
            FlushPush();
            db.Use(c =>
            {
                Sql.Run(c, "INSERT INTO connection_stats (minute, peak) VALUES (?, ?) ON CONFLICT (minute) DO UPDATE SET peak = max(peak, excluded.peak)", minute, count);
                Sql.Run(c, "DELETE FROM connection_stats WHERE minute <= ?", minute - Days * 24 * 60);
                Sql.Run(c, "DELETE FROM push_stats WHERE at < ?", minute * 60_000 - Days * DayMs);
            });
        }
        catch (Exception err)
        {
            // 次の分に書く
            lock (gate) peak = Math.Max(peak, count);
            Console.Error.WriteLine($"[admin] 統計を書けませんでした: {err.Message}");
        }
    }

    void FlushPush()
    {
        List<PushRow> rows;
        lock (gate)
        {
            if (sent.Count == 0) return;
            rows = [.. sent.Values];
            sent.Clear();
        }
        try
        {
            Save(rows);
        }
        catch
        {
            // 書けなかった分は戻し、次に書く
            lock (gate)
                foreach (var r in rows)
                {
                    var key = (r.Type, r.At);
                    sent[key] = sent.GetValueOrDefault(key) is { } n
                        ? r with { Ok = r.Ok + n.Ok, Gone = r.Gone + n.Gone, Error = r.Error + n.Error, Dropped = r.Dropped + n.Dropped, Ms = n.Ms ?? r.Ms }
                        : r;
                }
            throw;
        }
    }

    void Save(List<PushRow> rows) =>
        db.Use(c =>
        {
            using var tx = c.BeginTransaction();
            foreach (var r in rows)
                Sql.Run(c, """
                    INSERT INTO push_stats (type, at, ok, gone, error, dropped, ms) VALUES (?, ?, ?, ?, ?, ?, ?)
                    ON CONFLICT (type, at) DO UPDATE SET ok = ok + excluded.ok, gone = gone + excluded.gone, error = error + excluded.error,
                      dropped = dropped + excluded.dropped, ms = max(coalesce(ms, excluded.ms), coalesce(excluded.ms, ms))
                    """, r.Type, r.At, r.Ok, r.Gone, r.Error, r.Dropped, r.Ms);
            tx.Commit();
        });

    /// <summary>width 分ごとの最大を count 個 (動いていなかった所は null)。最後の枠はいまを含む</summary>
    public int?[] Series(int width, int count)
    {
        var last = NowMs / 60_000 / width;
        var first = last - count + 1;
        var list = new int?[count];
        foreach (var (at, n) in db.Use(c => Sql.Rows(c, "SELECT minute / ? AS b, max(peak) FROM connection_stats WHERE minute >= ? GROUP BY b",
            r => (r.GetInt64(0), r.GetInt32(1)), width, first * width)))
            if (at <= last) list[at - first] = n;
        lock (gate) list[^1] = Math.Max(list[^1] ?? 0, peak);
        return list;
    }

    /// <summary>いままでの minutes 分の最大</summary>
    public Peak Most(int minutes)
    {
        var now = NowMs / 60_000;
        var most = db.Use(c => Sql.Rows(c, "SELECT minute, peak FROM connection_stats WHERE minute > ? ORDER BY peak DESC, minute DESC LIMIT 1",
            r => new Peak(r.GetInt64(0), r.GetInt32(1)), now - minutes));
        lock (gate) return most is [var m] && m.Count > peak ? m : new(now, peak);
    }

    public long Subscriptions() => db.Use(c => (long)Sql.Scalar(c, "SELECT count(*) FROM push_subscriptions")!);

    /// <summary>発表ごとの送った数 (新しい順)</summary>
    public List<PushRow> Pushes(int limit)
    {
        FlushPush();
        return db.Use(c => Sql.Rows(c, "SELECT type, at, ok, gone, error, dropped, ms FROM push_stats ORDER BY at DESC LIMIT ?", FromRow, limit));
    }

    /// <summary>直近の日数の合計</summary>
    public PushRow PushTotal(int days)
    {
        FlushPush();
        return db.Use(c => Sql.Rows(c, "SELECT '', 0, coalesce(sum(ok), 0), coalesce(sum(gone), 0), coalesce(sum(error), 0), coalesce(sum(dropped), 0), NULL FROM push_stats WHERE at > ?",
            FromRow, NowMs - days * DayMs))[0];
    }

    static PushRow FromRow(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetInt64(6));
}
