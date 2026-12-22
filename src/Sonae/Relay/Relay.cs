using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Sonae;

/// <summary>Range を通すか。Required は Range の無い要求を断る (ファイルが大きく、まるごと取らせない)</summary>
public enum RangeMode { None, Allowed, Required }

/// <summary>源ごとの決まり。時間は秒</summary>
public sealed record RelaySource
{
    /// <summary>配信元の URL の先頭 (末尾は /)。後ろに要求のパスを足す</summary>
    public required string Upstream { get; init; }
    /// <summary>通してよいパス (/relay/&lt;源&gt;/ の後ろ)</summary>
    public required Regex Path { get; init; }
    /// <summary>通してよい問い合わせ。整えた問い合わせ ("" は無し) か、断るなら null。無ければ問い合わせは断る</summary>
    public Func<IReadOnlyList<KeyValuePair<string, string>>, string, string?>? Query { get; init; }
    /// <summary>配信元が max-age を書かないときの期限</summary>
    public required double Ttl { get; init; }
    /// <summary>期限の下限</summary>
    public double MinTtl { get; init; }
    /// <summary>期限が切れた後も、配信元が落ちている・混んでいる間は覚えたものを返してよい長さ (stale-if-error)</summary>
    public required double StaleFor { get; init; }
    /// <summary>上限を超えたときに残す順 (<see cref="IRelayStore"/>)。パスで分ける</summary>
    public required Func<string, int> Priority { get; init; }
    /// <summary>覚えるか。覚えない源はブラウザにも覚えさせない</summary>
    public bool Store { get; init; } = true;
    public RangeMode Range { get; init; }
    /// <summary>同時に配信元から取得する数</summary>
    public int Concurrency { get; init; } = 6;
    /// <summary>1 分に配信元へ問い合わせる数の上限 (全体で)。超えたら、混んでいるのと同じに答える</summary>
    public int? PerMinute { get; init; }
    /// <summary>期限の上限。全体の上限の代わりに使う。ブラウザに覚えさせるのは全体の上限まで</summary>
    public double? MaxTtl { get; init; }
    /// <summary>200 で受ける Content-Type。合わなければ落ちたのと同じに数え、覚えない</summary>
    public Regex? Types { get; init; }
}

/// <summary>源ごとの、配信元との様子 (受信の状態と地図の凡例に出す。src/lib/relay.ts の RelayStatus)</summary>
public sealed record RelayStatus(string Id, string State, string? Since = null, string? LastOkAt = null, string? RetryAt = null, string? StaleAt = null);

/// <summary>中継の応答。ヘッダーの名前は小文字</summary>
public sealed record RelayResponse(int Status, IReadOnlyList<KeyValuePair<string, string>> Headers, byte[]? Body)
{
    public string? Header(string name) => Headers.LastOrDefault(h => h.Key == name).Value;
}

/// <summary>
/// 外のもの (地図のタイル・時刻の表など) を、サーバーが配信元から取って覚え、家の中の端末へ配る中継
/// (docs/design.md の 2.14)。
/// 同じものは配信元から 1 回だけ取得し、同時に来た同じ要求はまとめ、期限は max-age (無ければ源ごとの既定) を下限と上限で挟み、
/// 切れたら条件付きで取り直す。先読みはしない。429・503 は Retry-After の間そのホストから取得しない。ホストごとに同時に取得する数を絞る。
/// 失敗したら、古くても覚えたものを staleFor まで返し、無ければ 502 か 503。中身は変えない (gzip は gzip のまま覚えて返す)
/// </summary>
public sealed partial class Relay
{
    /// <summary>情報源に名乗る名前。個人の連絡先は入れない</summary>
    public const string UserAgent = "sonae (+https://github.com/danything/sonae)";
    public const string RelayHeader = "x-relay";
    public const string RelayFetchedHeader = "x-relay-fetched-at";

    static readonly string[] PassHeaders = ["content-type", "content-encoding", "content-range", "etag", "last-modified"];
    const long MaxRangeBytes = 4 * 1024 * 1024;
    internal const int MaxBodyBytes = 4 * 1024 * 1024;
    const int RetiredEtags = 4;
    const int RollbackAfter = 3;
    static readonly TimeSpan UpstreamTimeout = TimeSpan.FromSeconds(15);
    const int CooldownDefaultS = 60;
    const int CooldownMaxS = 600;
    const string RelayCsp = "default-src 'none'; sandbox";
    const double MissingTtlS = 300;
    const long FailedWaitMs = 15_000;
    const int BreakAfter = 3;
    const long BreakFirstMs = 15_000;
    const long BreakMaxMs = 120_000;

    sealed class Health
    {
        public int Streak;
        public long? Since;
        public long? LastOkAt;
        public long? StaleAt;
        public int Opens;
        public long? BreakUntil;
        public bool Probing;
    }

    sealed class Flight
    {
        public readonly TaskCompletionSource<RelayEntry> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiters;
        public bool Started;
        public bool Cancelled;
        public long? Purges;
    }

    sealed class BlockedException(int seconds) : Exception("blocked")
    {
        public int Seconds { get; } = seconds;
    }

    sealed class CancelledException() : Exception("cancelled");

    readonly IReadOnlyDictionary<string, RelaySource> sources;
    readonly HttpClient http;
    readonly Func<long> now;
    readonly double maxTtl;
    readonly IRelayStore store;
    readonly ILogger log;
    readonly Lock sync = new();
    readonly Dictionary<string, Flight> inflight = [];
    readonly Dictionary<string, long> blockedUntil = [];
    readonly Dictionary<string, long> blockedSince = [];
    readonly Dictionary<string, string> hosts = [];
    readonly Dictionary<string, int> hostLimits = [];
    readonly Dictionary<string, Health> health = [];
    readonly List<Action> listeners = [];
    string lastShape = "";
    readonly Dictionary<string, Gate> gates = [];
    readonly Dictionary<string, string> fileEtags = [];
    readonly Dictionary<string, List<string>> retiredEtags = [];
    readonly Dictionary<string, (string Etag, int N)> rollbacks = [];
    readonly Dictionary<string, long> failedUntil = [];
    readonly Dictionary<string, long> purges = [];
    readonly Dictionary<string, RateLimit> perMinute;

    public Relay(IReadOnlyDictionary<string, RelaySource> sources, HttpClient http, ILogger log, Func<long>? now = null,
        long maxBytes = 64L * 1024 * 1024, double maxTtl = 86_400, IRelayStore? store = null)
    {
        this.sources = sources;
        this.http = http;
        this.log = log;
        this.now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        this.maxTtl = maxTtl;
        this.store = store ?? new MemoryRelayStore(maxBytes, this.now);
        perMinute = sources.Where(s => s.Value.PerMinute is not null).ToDictionary(s => s.Key, s => new RateLimit(s.Value.PerMinute!.Value, 60_000, this.now));
        foreach (var (id, s) in sources)
        {
            var host = new Uri(s.Upstream).Authority;
            hosts[id] = host;
            hostLimits[host] = Math.Min(hostLimits.GetValueOrDefault(host, int.MaxValue), s.Concurrency);
        }
    }

    public bool Has(string sourceId) => sources.ContainsKey(sourceId);

    public ValueTask<(long Bytes, int Entries)> StatsAsync() => store.StatsAsync();

    static string Iso(long ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>源ごとの、配信元との様子</summary>
    public List<RelayStatus> Statuses()
    {
        lock (sync)
        {
            var t = now();
            return [.. sources.Keys.Select(id =>
            {
                health.TryGetValue(id, out var h);
                var blocked = HoldUntil(id);
                var state = blocked > t ? "blocked" : h is { Streak: > 0 } ? "failing" : h?.LastOkAt is not null ? "ok" : "idle";
                var trouble = state is "blocked" or "failing";
                // 同じホストのほかの源が断られて控えているときは、控えの始まりを使う
                var since = h?.Since ?? (state == "blocked" && blockedSince.TryGetValue(HostOf(id), out var bs) ? bs : null);
                return new RelayStatus(id, state,
                    trouble && since is { } s ? Iso(s) : null,
                    h?.LastOkAt is { } ok ? Iso(ok) : null,
                    state == "blocked" ? Iso(blocked) : null,
                    trouble && h?.StaleAt is { } st ? Iso(st) : null);
            })];
        }
    }

    /// <summary>源の様子 (状態・始まった時刻・古いものを返したか) が変わったら fn を呼ぶ。止める関数を返す</summary>
    public Action OnChange(Action fn)
    {
        lock (sync) listeners.Add(fn);
        return () =>
        {
            lock (sync) listeners.Remove(fn);
        };
    }

    Health HealthOf(string id)
    {
        if (!health.TryGetValue(id, out var h)) health[id] = h = new Health();
        return h;
    }

    long HoldUntil(string id) =>
        Math.Max(blockedUntil.GetValueOrDefault(HostOf(id)), health.TryGetValue(id, out var h) ? h.BreakUntil ?? 0 : 0);

    void MarkOk(string id)
    {
        lock (sync)
        {
            var h = HealthOf(id);
            h.Streak = 0;
            h.Since = null;
            h.StaleAt = null;
            h.Opens = 0;
            h.BreakUntil = null;
            h.Probing = false;
            h.LastOkAt = now();
        }
        Changed();
    }

    /// <summary>落ちた・返らない・5xx。3 回続けば回路を開く。開いた後に試した 1 本も落ちたら、待つ長さを倍にして開き直す</summary>
    void MarkDown(string id)
    {
        lock (sync)
        {
            var t = now();
            var h = HealthOf(id);
            h.Streak++;
            h.Since ??= t;
            if (h.Probing || (h.Opens == 0 && h.Streak >= BreakAfter))
            {
                h.Probing = false;
                var ms = Math.Min(BreakFirstMs * (1L << Math.Min(h.Opens, 20)), BreakMaxMs);
                h.Opens++;
                h.BreakUntil = t + ms;
                log.LogWarning("[relay] {Id}: 配信元から続けて取れないので、{Seconds} 秒は取得しません", id, (long)Math.Round(ms / 1000.0));
            }
        }
        Changed();
    }

    /// <summary>配信元に断られた (429・503)。同じホストのほかの源が受けた長い控えを、短い Retry-After で縮めない</summary>
    void MarkBlocked(string id, long until)
    {
        lock (sync)
        {
            var host = HostOf(id);
            var t = now();
            var prev = blockedUntil.GetValueOrDefault(host);
            if (prev <= t) blockedSince[host] = t;
            blockedUntil[host] = Math.Max(until, prev);
            var h = HealthOf(id);
            h.Since ??= t;
            h.Probing = false;
        }
        Changed();
    }

    void MarkStale(string id)
    {
        bool first;
        lock (sync)
        {
            var h = HealthOf(id);
            first = h.StaleAt is null;
            h.StaleAt = now();
        }
        if (first) Changed();
    }

    void Changed()
    {
        Action[] fns;
        lock (sync)
        {
            var shape = string.Join('|', Statuses().Select(s => $"{s.Id},{s.State},{s.Since},{s.StaleAt is not null}"));
            if (shape == lastShape) return;
            lastShape = shape;
            fns = [.. listeners];
        }
        foreach (var fn in fns)
        {
            try
            {
                fn();
            }
            catch (Exception e)
            {
                log.LogWarning("[relay] 様子を知らせられませんでした: {Error}", e.Message);
            }
        }
    }

    /// <summary><c>Cache-Control</c> の max-age (秒)。no-store・no-cache は 0。書いていなければ null</summary>
    public static double? MaxAgeOf(string? cc)
    {
        if (string.IsNullOrEmpty(cc)) return null;
        var v = cc.ToLowerInvariant();
        if (NoCachePattern().IsMatch(v)) return 0;
        var m = MaxAgePattern().Match(v);
        return m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary><c>Retry-After</c> (秒か日付) を秒に。読めなければ既定 (60)。1〜600 に収める</summary>
    public static int RetryAfterSeconds(string? v, long nowMs)
    {
        double s = CooldownDefaultS;
        if (!string.IsNullOrEmpty(v))
        {
            var t = v.Trim();
            if (DigitsPattern().IsMatch(t)) s = double.Parse(t, CultureInfo.InvariantCulture);
            else if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d))
                s = Math.Ceiling((d.ToUnixTimeMilliseconds() - nowMs) / 1000.0);
        }
        return (int)Math.Min(Math.Max(s, 1), CooldownMaxS);
    }

    /// <summary>パスに、上へ戻る段・空の段・エスケープの文字 (% など) が無いか</summary>
    static bool SafePath(string path)
    {
        if (path.Length == 0 || path.Length > 512) return false;
        if (UnsafeCharPattern().IsMatch(path)) return false;
        return path.Split('/').All(s => s is not ("" or "." or ".."));
    }

    static RelayResponse NoStore(int status, string text, params (string, string)[] extra)
    {
        List<KeyValuePair<string, string>> headers =
        [
            new("content-type", "text/plain; charset=utf-8"),
            new("cache-control", "no-store"),
            new("x-content-type-options", "nosniff"),
            new("content-security-policy", RelayCsp),
        ];
        foreach (var (k, v) in extra) headers.Add(new(k, v));
        return new(status, headers, Encoding.UTF8.GetBytes(text));
    }

    static RelayResponse Cancelled() => NoStore(503, "要求が取り消されました");

    /// <summary><c>/relay/&lt;source&gt;/&lt;path&gt;?&lt;search&gt;</c> への GET に答える。signal は見る人の要求の取り消し</summary>
    public async Task<RelayResponse> HandleAsync(string sourceId, string path, IReadOnlyList<KeyValuePair<string, string>> search,
        Func<string, string?> reqHeader, CancellationToken signal = default)
    {
        if (!sources.TryGetValue(sourceId, out var source)) return NoStore(404, "中継しない源です");
        if (!SafePath(path) || !source.Path.IsMatch(path)) return NoStore(400, "中継しないパスです");
        var query = "";
        if (source.Query is not null)
        {
            if (source.Query(search, path) is not { } q) return NoStore(400, "中継しない問い合わせです");
            query = q;
        }
        else if (search.Count > 0) return NoStore(400, "問い合わせは付けられません");

        string? range = null;
        if (reqHeader("range") is { } rawRange)
        {
            var m = RangePattern().Match(rawRange.Trim());
            if (source.Range == RangeMode.None || !m.Success) return NoStore(416, "Range は受けません");
            var a = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var b = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (b < a || b - a + 1 > MaxRangeBytes) return NoStore(416, "Range が大きすぎます");
            range = $"bytes={a}-{b}";
        }
        else if (source.Range == RangeMode.Required) return NoStore(416, "Range が要ります");

        // 問い合わせの ' などは、WHATWG の URL の決まりで逃がしてから取る
        var url = $"{source.Upstream}{path}{(query.Length > 0 ? $"?{WebUrl.SpecialQuery(query)}" : "")}";
        var keep = source.Store;
        var key = $"{url}|{range ?? ""}";
        var t0 = now();

        var cached = keep ? await store.GetAsync(key) : null;
        if (cached is not null && cached.FreshUntil > t0) return Respond(cached, reqHeader, "hit", keep);

        RelayResponse? Stale(long t)
        {
            if (cached is null || cached.StaleUntil <= t) return null;
            MarkStale(sourceId);
            return Respond(cached, reqHeader, "stale", keep);
        }

        // 覚えない源 (打った文字を運ぶ地名検索) は、失敗した鍵も残さない
        long failed;
        lock (sync)
        {
            failed = keep ? failedUntil.GetValueOrDefault(key) : 0;
            if (failed > 0 && failed <= t0) failedUntil.Remove(key);
        }
        if (failed > t0)
            return Stale(t0) ?? NoStore(502, "配信元から取れませんでした", ("retry-after", CeilSeconds(failed - t0)));

        RelayResponse Busy(long retry) =>
            Stale(t0) ?? NoStore(503, "配信元が混んでいるので、待っています", (RelayHeader, "busy"), ("retry-after", retry.ToString(CultureInfo.InvariantCulture)));

        long held;
        lock (sync) held = HoldUntil(sourceId);
        if (held > t0) return Busy((long)Math.Ceiling((held - t0) / 1000.0));

        if (signal.IsCancellationRequested) return Cancelled();
        Flight fl;
        var probe = false;
        Health? h;
        var start = false;
        lock (sync)
        {
            Flight? existing = null;
            if (keep) inflight.TryGetValue(key, out existing);
            // 回路を開いた後は、1 本だけ試す。試している間に来たほかの要求は取得しない
            health.TryGetValue(sourceId, out h);
            if (existing is null && h is { Opens: > 0 })
            {
                if (h.Probing) return Busy((long)Math.Ceiling(FailedWaitMs / 1000.0));
                h.Probing = probe = true;
            }
            if (existing is null)
            {
                existing = new Flight();
                if (keep) inflight[key] = existing;
                start = true;
            }
            fl = existing;
            // 見る人が取り消したら、待つ人から外す。待つ人がいなくなり、まだ枠を待っているなら取得をやめる
            fl.Waiters++;
            if (!fl.Started) fl.Cancelled = false;
        }
        if (start) _ = RunFlight(fl, sourceId, source, url, range, cached, key, keep, probe);

        using var reg = signal.Register(() =>
        {
            lock (sync)
                if (--fl.Waiters == 0 && !fl.Started) fl.Cancelled = true;
        });
        RelayEntry entry;
        try
        {
            entry = await fl.Done.Task;
        }
        catch (Exception e)
        {
            // 配信元の不調でない失敗 (大きすぎる・取り消した) で試しが終わったときも、次の要求で試せるようにする
            if (probe && h is not null)
                lock (sync) h.Probing = false;
            if (e is CancelledException)
            {
                // 自分は取り消していないのに、取りやめた取得を待っていたなら、取得し直す
                if (!signal.IsCancellationRequested)
                {
                    await reg.DisposeAsync();
                    return await HandleAsync(sourceId, path, search, reqHeader, signal);
                }
                return Cancelled();
            }
            var t = now();
            if (e is not BlockedException && keep)
                lock (sync)
                {
                    if (failedUntil.Count > 1000) failedUntil.Clear();
                    failedUntil[key] = t + FailedWaitMs;
                }
            if (Stale(t) is { } old) return old;
            if (e is BlockedException b)
                return NoStore(503, "配信元が混んでいるので、待っています", (RelayHeader, "busy"), ("retry-after", b.Seconds.ToString(CultureInfo.InvariantCulture)));
            return NoStore(502, "配信元から取れませんでした");
        }
        lock (sync) failedUntil.Remove(key);
        // 取得の間に捨てた (purge) なら、差し替え前のものかもしれないので覚えない
        bool same;
        lock (sync) same = fl.Purges == purges.GetValueOrDefault(sourceId);
        var kept = keep && same && await Put(key, entry, url, source, path);
        return Respond(entry, reqHeader, "miss", kept);
    }

    static string CeilSeconds(long ms) => ((long)Math.Ceiling(ms / 1000.0)).ToString(CultureInfo.InvariantCulture);

    async Task RunFlight(Flight f, string sourceId, RelaySource source, string url, string? range, RelayEntry? cached, string key, bool keep, bool probe)
    {
        try
        {
            var entry = await GateOf(sourceId).Run(() =>
            {
                lock (sync)
                {
                    // 枠を待っている間に、待っていた人が全員取り消したなら、取得しない (この後に来た要求は取得し直す)
                    if (f.Cancelled)
                    {
                        if (inflight.GetValueOrDefault(key) == f) inflight.Remove(key);
                        throw new CancelledException();
                    }
                    f.Started = true;
                    f.Purges = purges.GetValueOrDefault(sourceId);
                    // 枠を待っている間に断られたか回路が開いたなら、取得しない
                    var t = now();
                    var hold = HoldUntil(sourceId);
                    if (hold > t) throw new BlockedException((int)Math.Ceiling((hold - t) / 1000.0));
                    if (!probe && health.TryGetValue(sourceId, out var hh) && hh.Opens > 0)
                        throw new BlockedException((int)Math.Ceiling(FailedWaitMs / 1000.0));
                }
                return FetchUpstream(sourceId, source, url, range, cached);
            });
            f.Done.SetResult(entry);
        }
        catch (Exception e)
        {
            f.Done.SetException(e);
        }
        finally
        {
            if (keep)
                lock (sync)
                    if (inflight.GetValueOrDefault(key) == f) inflight.Remove(key);
        }
    }

    string HostOf(string id) => hosts.GetValueOrDefault(id, id);

    Gate GateOf(string id)
    {
        lock (sync)
        {
            var host = HostOf(id);
            if (!gates.TryGetValue(host, out var g)) gates[host] = g = new Gate(hostLimits.GetValueOrDefault(host, 6));
            return g;
        }
    }

    static string? Get(HttpResponseMessage res, string name)
    {
        if (res.Headers.NonValidated.TryGetValues(name, out var v) || res.Content.Headers.NonValidated.TryGetValues(name, out v))
            return string.Join(", ", v);
        return null;
    }

    async Task<RelayEntry> FetchUpstream(string sourceId, RelaySource source, string url, string? range, RelayEntry? cached)
    {
        if (perMinute.TryGetValue(sourceId, out var limit) && limit.Take(sourceId) is > 0 and var wait) throw new BlockedException((int)wait);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("user-agent", UserAgent);
        req.Headers.TryAddWithoutValidation("accept-encoding", "gzip");
        if (range is not null) req.Headers.TryAddWithoutValidation("range", range);
        if (cached?.Etag is { } et) req.Headers.TryAddWithoutValidation("if-none-match", et);
        if (cached?.LastModified is { } lm) req.Headers.TryAddWithoutValidation("if-modified-since", lm);
        using var timeout = new CancellationTokenSource(UpstreamTimeout);
        HttpResponseMessage res;
        try
        {
            res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            // 転送は受けない (つながらないのと同じに数える)
            if ((int)res.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                res.Dispose();
                throw new HttpRequestException("redirect");
            }
        }
        catch (Exception e)
        {
            log.LogWarning("[relay] {Id}: 配信元につながりません ({Error})", sourceId, ErrorName(e, timeout));
            MarkDown(sourceId);
            throw;
        }
        using var _ = res;
        var t = now();
        var status = (int)res.StatusCode;
        if (status is 429 or 503)
        {
            var s = RetryAfterSeconds(Get(res, "retry-after"), t);
            MarkBlocked(sourceId, t + s * 1000L);
            log.LogWarning("[relay] {Id}: 配信元が {Status} を返したので、{Seconds} 秒は取得しません", sourceId, status, s);
            throw new BlockedException(s);
        }
        // 5xx と、断る 4xx (401・403・451) は、配信元の不調として数える
        if (status >= 500 || status is 401 or 403 or 451)
        {
            log.LogWarning("[relay] {Id}: 配信元が {Status} を返しました", sourceId, status);
            MarkDown(sourceId);
            throw new HttpRequestException($"upstream {status}");
        }
        var ttl = TtlOf(source, res);
        var staleMs = (long)(source.StaleFor * 1000);
        var ttlMs = (long)(ttl * 1000);
        if (status == 304 && cached is not null)
        {
            MarkOk(sourceId);
            return cached with { FreshUntil = t + ttlMs, StaleUntil = t + ttlMs + staleMs, FetchedAt = t };
        }
        byte[]? body;
        try
        {
            body = await ReadCapped(res, MaxBodyBytes, timeout.Token);
        }
        catch (Exception e)
        {
            log.LogWarning("[relay] {Id}: 配信元の本体を読み切れません ({Error})", sourceId, ErrorName(e, timeout));
            MarkDown(sourceId);
            throw;
        }
        if (body is null)
        {
            log.LogWarning("[relay] {Id}: 配信元の応答が大きすぎます", sourceId);
            throw new InvalidOperationException("too large");
        }
        var type = Get(res, "content-type") ?? "";
        if (source.Types is not null && status == 200 && !source.Types.IsMatch(type))
        {
            log.LogWarning("[relay] {Id}: 配信元が思わない型 ({Type}) を返しました", sourceId, type);
            MarkDown(sourceId);
            throw new InvalidOperationException("unexpected type");
        }
        MarkOk(sourceId);
        var outHeaders = new Dictionary<string, string>();
        foreach (var name in PassHeaders)
            if (Get(res, name) is { } v) outHeaders[name] = v;
        var ok = status is 200 or 206;
        var missing = status is 404 or 410;
        // 404・410 は短く覚え、ほかの 4xx は覚えない (期限 0)
        var keepMs = (long)((ok ? ttl : missing ? Math.Min(ttl, MissingTtlS) : 0) * 1000);
        return new RelayEntry(status, body, outHeaders, t + keepMs, ok ? t + keepMs + staleMs : t + keepMs, t,
            ok ? outHeaders.GetValueOrDefault("etag") : null,
            ok ? outHeaders.GetValueOrDefault("last-modified") : null);
    }

    static string ErrorName(Exception e, CancellationTokenSource timeout) =>
        timeout.IsCancellationRequested ? "TimeoutError" : e.GetType().Name;

    /// <summary>本体を max バイトまで読む。Content-Length がそれより大きいか、読んでいる途中で超えたら null</summary>
    internal static async Task<byte[]?> ReadCapped(HttpResponseMessage res, int max, CancellationToken ct)
    {
        if (Get(res, "content-length") is { } cl && JsNumber.TryParse(cl, out var n) && n > max) return null;
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + read > max) return null;
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    double TtlOf(RelaySource source, HttpResponseMessage res)
    {
        var ma = MaxAgeOf(Get(res, "cache-control"));
        // CDN が覚えていた分 (Age) は引く
        var age = Get(res, "age") is { } a && JsNumber.TryParse(a, out var av) && double.IsFinite(av) && av > 0 ? av : 0;
        var left = ma is { } m ? m - age : source.Ttl;
        var tt = Math.Max(left, source.MinTtl);
        return Math.Min(tt, source.MaxTtl ?? maxTtl);
    }

    /// <summary>源の覚えたものを全部捨てる。鍵は配信元の URL で始まるので、配信元の URL の先頭が同じ源は一緒に捨てる</summary>
    public async Task PurgeAsync(string sourceId)
    {
        if (!sources.TryGetValue(sourceId, out var source)) return;
        lock (sync) purges[sourceId] = purges.GetValueOrDefault(sourceId) + 1;
        await store.DeletePrefixAsync(source.Upstream);
    }

    /// <summary>覚える。ブラウザにも覚えさせてよければ true (置き換えられたバージョンの範囲は覚えないので false)</summary>
    async Task<bool> Put(string key, RelayEntry e, string url, RelaySource source, string path)
    {
        // 期限 0 の 4xx は、前に覚えたものを消すだけ
        if (e.FreshUntil <= now() && e.Status is not (200 or 206))
        {
            await store.DeleteAsync(key);
            return true;
        }
        if (source.Range != RangeMode.None && e.Etag is { } etag)
        {
            string? deletePrefix = null;
            lock (sync)
            {
                var retired = retiredEtags.GetValueOrDefault(url) ?? [];
                if (retired.Contains(etag))
                {
                    var n = rollbacks.TryGetValue(url, out var r) && r.Etag == etag ? r.N + 1 : 1;
                    if (n < RollbackAfter)
                    {
                        rollbacks[url] = (etag, n);
                        return false;
                    }
                    retired = [.. retired.Where(x => x != etag)];
                }
                rollbacks.Remove(url);
                // ファイルが差し替わったら、前のバージョンの範囲を混ぜて返さない
                if (fileEtags.TryGetValue(url, out var before) && before != etag)
                {
                    retired = [.. new[] { before }.Concat(retired).Take(RetiredEtags)];
                    deletePrefix = $"{url}|";
                }
                retiredEtags[url] = retired;
                fileEtags[url] = etag;
            }
            if (deletePrefix is not null) await store.DeletePrefixAsync(deletePrefix);
        }
        await store.SetAsync(key, e, source.Priority(path));
        return true;
    }

    RelayResponse Respond(RelayEntry e, Func<string, string?> reqHeader, string how, bool keep)
    {
        var t = now();
        var headers = new List<KeyValuePair<string, string>>(e.Headers.Select(kv => kv));
        void Set(string k, string v)
        {
            headers.RemoveAll(x => x.Key == k);
            headers.Add(new(k, v));
        }
        Set(RelayHeader, how);
        Set(RelayFetchedHeader, Iso(e.FetchedAt));
        // 配信元の中身を同じオリジンで返すので、HTML が開かれても script を動かさず、型を推し量らせない
        Set("x-content-type-options", "nosniff");
        Set("content-security-policy", RelayCsp);
        // ブラウザには、サーバーが覚えている残りの間だけ覚えさせる (全体の上限まで)。古いものと覚えない源は覚えさせない
        var left = Math.Min(Math.Floor((e.FreshUntil - t) / 1000.0), maxTtl);
        Set("cache-control", keep && how != "stale" && left > 0 ? $"private, max-age={JsString(left)}" : "no-store");
        var body = e.Body;
        if (e.Headers.GetValueOrDefault("content-encoding") == "gzip")
        {
            Set("vary", "accept-encoding");
            if (!GzipToken().IsMatch(reqHeader("accept-encoding") ?? ""))
            {
                // 開いた後の大きさも上限まで
                if (Gunzip(e.Body, MaxBodyBytes) is not { } plain) return NoStore(502, "配信元の gzip を開けませんでした");
                body = plain;
                headers.RemoveAll(x => x.Key == "content-encoding");
            }
        }
        var inm = reqHeader("if-none-match");
        if (e.Status == 200 && e.Etag is not null && inm is not null && inm.Split(',').Any(x => Weak(x) == Weak(e.Etag)))
        {
            headers.RemoveAll(x => x.Key == "content-encoding");
            return new RelayResponse(304, headers, null);
        }
        return new RelayResponse(e.Status, headers, body);
    }

    /// <summary>JS の数を文字にする形 (整数なら小数点を付けない)</summary>
    static string JsString(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    static string Weak(string t)
    {
        var s = t.Trim();
        return s.StartsWith("W/", StringComparison.Ordinal) ? s[2..] : s;
    }

    internal static byte[]? Gunzip(byte[] data, int max)
    {
        try
        {
            using var input = new MemoryStream(data);
            using var gz = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while ((n = gz.Read(buf)) > 0)
            {
                if (output.Length + n > max) return null;
                output.Write(buf, 0, n);
            }
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"(^|,)\s*(no-store|no-cache)\b")]
    private static partial Regex NoCachePattern();

    [GeneratedRegex(@"(?:^|,)\s*max-age\s*=\s*([0-9]+)")]
    private static partial Regex MaxAgePattern();

    [GeneratedRegex(@"^[0-9]+\z")]
    private static partial Regex DigitsPattern();

    [GeneratedRegex(@"[\\%?#\s]")]
    private static partial Regex UnsafeCharPattern();

    [GeneratedRegex(@"^bytes=([0-9]{1,15})-([0-9]{1,15})\z")]
    private static partial Regex RangePattern();

    [GeneratedRegex(@"\bgzip\b")]
    private static partial Regex GzipToken();
}

/// <summary>小さなセマフォ (配信元のホストごとに同時に取得する数を絞る)。終わった人は、待っている人に枠をそのまま渡す</summary>
sealed class Gate(int limit)
{
    readonly Lock sync = new();
    readonly Queue<TaskCompletionSource> waiting = new();
    int running;

    public async Task<T> Run<T>(Func<Task<T>> f)
    {
        Task? wait = null;
        lock (sync)
        {
            if (running >= limit)
            {
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waiting.Enqueue(tcs);
                wait = tcs.Task;
            }
            else running++;
        }
        if (wait is not null) await wait;
        try
        {
            return await f();
        }
        finally
        {
            lock (sync)
            {
                if (waiting.TryDequeue(out var next)) next.SetResult();
                else running--;
            }
        }
    }
}
