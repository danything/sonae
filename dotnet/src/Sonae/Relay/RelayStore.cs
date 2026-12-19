namespace Sonae;

/// <summary>覚えた 1 つ (時刻はミリ秒)</summary>
public sealed record RelayEntry(
    int Status,
    byte[] Body,
    IReadOnlyDictionary<string, string> Headers,
    long FreshUntil,
    long StaleUntil,
    long FetchedAt,
    string? Etag = null,
    string? LastModified = null);

/// <summary>
/// 中継の置き場 (docs/design.md の 2.14 の「置き場と上限」。src/lib/server/relay-store.ts と同じ)。差し替えられる形にしておく
/// (公開のサービスで台数を増やすときは、同じ形で外の置き場に替える)。
/// 残す順の段 (priority) は高いほど後まで残す: 2 は災害の最中に見る層、1 は地図を読むのに要る層、0 はあると助かる層
/// </summary>
public interface IRelayStore
{
    ValueTask<RelayEntry?> GetAsync(string key);
    /// <summary>置く (同じ鍵の前のものは置き換える)。上限を超えたら追い出す</summary>
    ValueTask SetAsync(string key, RelayEntry entry, int priority);
    ValueTask DeleteAsync(string key);
    /// <summary>鍵が prefix で始まるものを全部捨てる</summary>
    ValueTask DeletePrefixAsync(string prefix);
    ValueTask<(long Bytes, int Entries)> StatsAsync();
}

/// <summary>
/// プロセスのメモリの置き場。段ごとに、使った順のリストを持つ (使ったら後ろへ回す)。上限を超えたら、
/// 1. もう返さないもの (staleUntil を過ぎたもの) から、2. 段の猶予を使った時刻に足して、長く使っていないものから捨てる
/// </summary>
public sealed class MemoryRelayStore(long maxBytes, Func<long> now, long maxEntryBytes = 4 * 1024 * 1024) : IRelayStore
{
    /// <summary>段ごとの猶予 (ミリ秒)</summary>
    static readonly long[] PriorityGraceMs = [0, 30 * 60_000, 2 * 3600_000];
    const long SweepEveryMs = 60_000;
    /// <summary>1 つを覚える入れ物のおおよその大きさ (Bun 版と同じ数え方)</summary>
    const long SlotOverheadBytes = 256;

    sealed class Slot(string key, RelayEntry entry, long usedAt, long size)
    {
        public string Key { get; } = key;
        public RelayEntry Entry { get; } = entry;
        public long UsedAt { get; set; } = usedAt;
        public long Size { get; } = size;
    }

    readonly Lock gate = new();
    readonly (LinkedList<Slot> Order, Dictionary<string, LinkedListNode<Slot>> Index)[] tiers =
        [([], []), ([], []), ([], [])];
    long bytes;
    long sweptAt = long.MinValue;

    /// <summary>数える大きさ。本体と、鍵とヘッダーの字 (JS の文字列と同じく 1 字 2 バイト) と入れ物の分</summary>
    internal static long SlotSize(string key, RelayEntry e)
    {
        long chars = key.Length;
        foreach (var (k, v) in e.Headers) chars += k.Length + v.Length;
        chars += (e.Etag?.Length ?? 0) + (e.LastModified?.Length ?? 0);
        return e.Body.LongLength + chars * 2 + SlotOverheadBytes;
    }

    public ValueTask<RelayEntry?> GetAsync(string key)
    {
        lock (gate)
        {
            foreach (var (order, index) in tiers)
            {
                if (!index.TryGetValue(key, out var node)) continue;
                order.Remove(node);
                node.Value.UsedAt = now();
                order.AddLast(node);
                return ValueTask.FromResult<RelayEntry?>(node.Value.Entry);
            }
        }
        return ValueTask.FromResult<RelayEntry?>(null);
    }

    public ValueTask SetAsync(string key, RelayEntry entry, int priority)
    {
        lock (gate)
        {
            Remove(key);
            if (entry.Body.LongLength > maxEntryBytes) return ValueTask.CompletedTask;
            var size = SlotSize(key, entry);
            var (order, index) = tiers[priority];
            index[key] = order.AddLast(new Slot(key, entry, now(), size));
            bytes += size;
            // 上限の内でも、もう返さないものは 1 分に 1 回掃く
            Sweep();
            if (bytes > maxBytes) Evict();
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask DeleteAsync(string key)
    {
        lock (gate) Remove(key);
        return ValueTask.CompletedTask;
    }

    public ValueTask DeletePrefixAsync(string prefix)
    {
        lock (gate)
            foreach (var (order, index) in tiers)
                foreach (var node in Nodes(order).Where(n => n.Value.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList())
                    Drop(order, index, node);
        return ValueTask.CompletedTask;
    }

    public ValueTask<(long Bytes, int Entries)> StatsAsync()
    {
        lock (gate) return ValueTask.FromResult((bytes, tiers.Sum(t => t.Index.Count)));
    }

    void Remove(string key)
    {
        foreach (var (order, index) in tiers)
            if (index.TryGetValue(key, out var node))
            {
                Drop(order, index, node);
                return;
            }
    }

    void Drop(LinkedList<Slot> order, Dictionary<string, LinkedListNode<Slot>> index, LinkedListNode<Slot> node)
    {
        order.Remove(node);
        index.Remove(node.Value.Key);
        bytes -= node.Value.Size;
    }

    static IEnumerable<LinkedListNode<Slot>> Nodes(LinkedList<Slot> list)
    {
        for (var n = list.First; n is not null; n = n.Next) yield return n;
    }

    /// <summary>もう返さないもの (古くても返してよい期限を過ぎたもの) を捨てる。全部を見るので 1 分に 1 回まで</summary>
    void Sweep()
    {
        var t = now();
        if (sweptAt != long.MinValue && t - sweptAt < SweepEveryMs) return;
        sweptAt = t;
        foreach (var (order, index) in tiers)
            foreach (var node in Nodes(order).Where(n => n.Value.Entry.StaleUntil <= t).ToList())
                Drop(order, index, node);
    }

    void Evict()
    {
        Sweep();
        while (bytes > maxBytes)
        {
            var pick = -1;
            var oldest = long.MaxValue;
            for (var p = 0; p < tiers.Length; p++)
            {
                if (tiers[p].Order.First is not { } head) continue;
                var t = head.Value.UsedAt + PriorityGraceMs[p];
                if (t < oldest)
                {
                    oldest = t;
                    pick = p;
                }
            }
            if (pick < 0) break;
            var (order, index) = tiers[pick];
            Drop(order, index, order.First!);
        }
    }
}
