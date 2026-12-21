using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Sonae;

// Web Push と Webhook の送り手が使う、通知の判定のサーバーの側 (src/lib/server/notify.ts。docs/design.md の 2.4)。
// 判定そのものは画面と同じ Notify.cs。ここでは中身の値 (SHA-256) と Topic と、送り先ごとの控えを扱う

/// <summary>送ると決めた 1 件</summary>
public sealed record Job<T>(T Target, Notice Notice, bool Renotify, Sent? Prev)
{
    /// <summary>注意報だけの通知を数えたとき、数える控えの tag と、数える前の控えと、数えた日 (送れなかったら戻す)</summary>
    public (string Tag, Sent? Prev, string Day)? Quota { get; init; }
}

/// <summary>
/// 送り先ごとに、事象 (tag) へ最後に送ったものの控え。Web Push (push_log、鍵は購読の endpoint) と
/// Webhook (webhook_log、鍵は Webhook の id) が同じ作りで使う
/// </summary>
public sealed class SentLog
{
    /// <summary>送った控えを残す日数。Web Push と Webhook で同じ</summary>
    public const int Days = 30;

    readonly string table;
    readonly string col;

    /// <summary>控えの表は push_log か webhook_log だけ (この 2 組だけを SQL に組み込む)</summary>
    public SentLog(string table)
    {
        col = table switch
        {
            "push_log" => "endpoint",
            "webhook_log" => "webhook_id",
            _ => throw new ArgumentException($"知らない控えの表: {table}", nameof(table)),
        };
        this.table = table;
    }

    /// <summary>中身が変わったかを見るための値 (push_log・webhook_log の digest)</summary>
    public static string DigestOf(Notice n) => Sha256Hex(Notify.ContentOf(n))[..16];

    /// <summary>Web Push の Topic。32 文字までの URL セーフな字なので、tag の SHA-256 の先頭を使う</summary>
    public static string TopicOf(string tag) => Sha256Hex(tag)[..32];

    static string Sha256Hex(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    /// <summary>前に送ったもの。無ければ null</summary>
    public Sent? Get(SqliteConnection c, object key, string tag) =>
        Sql.Rows(c, $"SELECT level, digest FROM {table} WHERE {col} = ? AND tag = ?", r => new Sent(r.GetInt64(0), r.GetString(1)), key, tag)
            .FirstOrDefault();

    /// <summary>送ると決めた通知を控える (続報では重さが上がったときだけ上げ、解除・取消で戻す)</summary>
    public void Put(SqliteConnection c, object key, Notice n, long at) =>
        Sql.Run(c, $"""
            INSERT INTO {table} ({col}, tag, level, digest, sent_at) VALUES (?, ?, ?, ?, ?)
            ON CONFLICT ({col}, tag) DO UPDATE SET
              level = CASE WHEN ? THEN excluded.level ELSE max(level, excluded.level) END,
              digest = excluded.digest, sent_at = excluded.sent_at
            """, key, n.Tag, n.Level, DigestOf(n), at, n.Closing ? 1 : 0);

    /// <summary>
    /// 送れなかった通知の控えを、送る前に戻す。初めての通知なら消し、前に届いていたならその時の控えに戻す。
    /// 待つ間に後の続報が控えを書き換えていたら、そちらを残す
    /// </summary>
    public void Undo(SqliteConnection c, object key, Notice n, Sent? prev) => Unmark(c, key, n.Tag, prev, DigestOf(n));

    /// <summary>通知ではない控え (注意報を数えた日など) を、この値のまま書く</summary>
    public void Mark(SqliteConnection c, object key, string tag, Sent s, long at) =>
        Sql.Run(c, $"""
            INSERT INTO {table} ({col}, tag, level, digest, sent_at) VALUES (?, ?, ?, ?, ?)
            ON CONFLICT ({col}, tag) DO UPDATE SET level = excluded.level,
              digest = excluded.digest, sent_at = excluded.sent_at
            """, key, tag, s.Level, s.Digest, at);

    /// <summary>Mark で書いた控えを、前の控えに戻す (無ければ消す)。待つ間に書き換わっていたら、そちらを残す</summary>
    public void Unmark(SqliteConnection c, object key, string tag, Sent? prev, string digest)
    {
        if (prev is not null)
            Sql.Run(c, $"UPDATE {table} SET level = ?, digest = ? WHERE {col} = ? AND tag = ? AND digest = ?", prev.Level, prev.Digest, key, tag, digest);
        else
            Sql.Run(c, $"DELETE FROM {table} WHERE {col} = ? AND tag = ? AND digest = ?", key, tag, digest);
    }

    /// <summary>この時刻 (ミリ秒) より前の控えを捨てる。捨てた数を返す</summary>
    public int Prune(SqliteConnection c, long before) => Sql.Run(c, $"DELETE FROM {table} WHERE sent_at < ?", before);

    /// <summary>
    /// 送り先ごとに鳴らすかを決めて控える。続報が続けて来ても同じ事象で二重に鳴らさないよう、ここまでは 1 つのトランザクションで
    /// 同期でする (送るのは呼ぶ側が後で、待たずに並べる)。注意報だけの通知は、送り先ごとに 1 日 1 回まで。
    /// <paramref name="replaceable"/> が false の送り先 (Webhook。前の投稿を置き換えられない) には、注意報だけの通知の
    /// 鳴らさない続報は送らない
    /// </summary>
    public List<Job<T>> PlanSends<T>(Database db, Notice n, IEnumerable<T> targets, Func<T, PushPrefs> prefsOf, Func<T, object> keyOf, long at, bool replaceable = true) =>
        db.Use(c =>
        {
            var jobs = new List<Job<T>>();
            using var tx = c.BeginTransaction();
            // 気象は住んでいる地域で中身が変わるので、送り先ごとに作る。府県予報区ごとに知らせる段が終わったことを伝える通知も足す
            var each = targets.SelectMany(t => Notify.NoticesFor(n, prefsOf(t)).Select(m => (Target: t, M: m))).ToList();
            foreach (var (target, m) in each)
            {
                var key = keyOf(target);
                var prev = Get(c, key, m.Tag);
                var qTag = Notify.AdvisoryQuotaTag(m);
                var qPrev = Notify.IsAdvisoryOnly(m) ? Get(c, key, qTag) : null;
                var p = Notify.DecideDaily(m, prefsOf(target), prev, DigestOf(m), null, qPrev, at);
                if (!p.Send) continue;
                if (!replaceable && !p.Renotify && Notify.IsAdvisoryOnly(m)) continue;
                Put(c, key, m, at);
                var job = new Job<T>(target, m, p.Renotify, prev);
                if (p.Day is { } day)
                {
                    Mark(c, key, qTag, new Sent(0, day), at);
                    job = job with { Quota = (qTag, qPrev, day) };
                }
                jobs.Add(job);
            }
            tx.Commit();
            return jobs;
        });

    /// <summary>送れなかった 1 件の控えを、送る前に戻す (数えた注意報も戻す)</summary>
    public void UndoJob<T>(Database db, object key, Job<T> j) => db.Use(c =>
    {
        Undo(c, key, j.Notice, j.Prev);
        if (j.Quota is { } q) Unmark(c, key, q.Tag, q.Prev, q.Day);
    });

    public int Prune(Database db, long before) => db.Use(c => Prune(c, before));
}
