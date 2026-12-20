using Sonae.Sources;

namespace Sonae;

/// <summary>
/// 回数の制限 (人ごと、メモリに持つ。src/lib/server/rate.ts)。窓の長さの間に max 回まで。
/// 1 プロセス (レプリカ 1 つ) なのでメモリで足りる。再起動すると数え直す
/// </summary>
public sealed class RateLimit(int max, long windowMs, Func<long>? now = null)
{
    readonly Dictionary<string, List<long>> hits = [];
    readonly Func<long> now = now ?? ((Func<long>)(static () => Time.NowMs()));

    /// <summary>
    /// 試しの通知 (POST /api/push/test) は 1 人 10 分に 5 回まで。配信サービスに続けて送らせない
    /// (押し間違いや、画面の不具合で繰り返したときの歯止め)
    /// </summary>
    public static RateLimit PushTest() => new(5, 10 * 60_000);

    /// <summary>Webhook の試しの通知 (POST /api/webhooks/test) も 1 人 10 分に 5 回まで (送り先に続けて投稿させない)</summary>
    public static RateLimit WebhookTest() => new(5, 10 * 60_000);

    /// <summary>1 回使う。使えたら 0、超えていたら使えるようになるまでの秒数</summary>
    public long Take(string key)
    {
        lock (hits)
        {
            var at = now();
            var recent = (hits.GetValueOrDefault(key) ?? []).Where(t => at - t < windowMs).ToList();
            if (recent.Count >= max)
            {
                hits[key] = recent;
                var oldest = recent.Count > 0 ? recent[0] : at;
                return Math.Max(1, (long)Math.Ceiling((oldest + windowMs - at) / 1000.0));
            }
            recent.Add(at);
            hits[key] = recent;
            // 使われなくなった人の記録を残し続けない
            if (hits.Count > 1000)
                foreach (var (k, v) in hits.ToList())
                    if (v.All(t => at - t >= windowMs)) hits.Remove(k);
            return 0;
        }
    }
}
