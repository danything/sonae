using System.Text;
using System.Text.Json;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>1 件の観測の値。<c>I</c> は観測点が計算した計測震度。<c>At</c> は位置 (位置を隠した観測点は無し)</summary>
public sealed record SeisReading(string Id, double I, RtsStation? At, bool Private);

public sealed record SeisOptions
{
    public string Url { get; init; } = "wss://seisjs.wolfx.jp/all_seis";
    public string ListUrl { get; init; } = "https://api.wolfx.jp/seis_list.json";
    public Func<string, ISocket>? Connect { get; init; }
    public HttpClient? Http { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    /// <summary>まとめて配る間隔 (1 秒)</summary>
    public double FlushMs { get; init; } = 1_000;
    /// <summary>観測点の一覧を取り直す間隔 (1 日)</summary>
    public double ListEveryMs { get; init; } = 24 * 60 * 60_000;
    public Func<long>? Now { get; init; }
    public Action<SourceStatus>? OnStatus { get; init; }
    public Action<string>? Log { get; init; }
    public Backoff? Backoff { get; init; }
}

/// <summary>
/// Wolfx SeisJS (有志の観測点のいまの揺れ。seisjs.ts)。docs/design.md の 2.10。
///
/// - API の文書は 2026-11-26 に Wolfx のサイトから消えた。項目は消える前の文書に合わせている
/// - 2026-11-17 に Wolfx から、家庭のセルフホストで家族の地図に出すのは利用目的の範囲内と答えをもらった。出典は「Wolfx Project (SeisJS)」
/// - 接続はサーバーごとに 1 本を使い回し、切れたら P2P・Wolfx と同じ <see cref="SocketLoop"/> で張り直す。90 秒何も来なければ張り直す
/// - 観測点はそれぞれ約 1 秒ごとに送ってくる。受けた値は 1 秒ごとにまとめて <see cref="RtsBoard"/> に入れる
/// - <b>通知には使わない。</b> DB にも Broker にも入れない (地図の点の色だけ。TREM-RTS と同じ)
/// - 値は観測点が計算した <c>CalcShindo</c>。非公式で、気象庁の震度ではない
/// - <c>private</c> の観測点 (持ち主が位置を隠すよう求めたもの) は出さない
/// </summary>
public sealed class SeisSource : ISource
{
    static readonly HttpClient SharedHttp = new();

    /// <summary>これより古い観測点の値は、まとめに入れない (ミリ秒)</summary>
    const long ValueTtlMs = 5_000;

    /// <summary>一覧に無く、観測で位置を知った観測点を覚える数の上限</summary>
    const int MaxFound = 200;

    readonly RtsBoard board;
    readonly SeisOptions o;
    readonly StatusTracker status;
    readonly HttpClient http;
    readonly Func<double, CancellationToken, Task> wait;
    readonly Func<long> now;
    readonly Action<string> log;
    readonly Lock gate = new();
    string? etag;
    /// <summary>一覧の観測点</summary>
    OrderedDictionary<string, RtsStation> listed = [];
    /// <summary>一覧に無く、観測で位置を知った観測点</summary>
    readonly OrderedDictionary<string, RtsStation> found = [];
    /// <summary>位置を隠すよう求めている (<c>private</c>) と分かった観測点。一覧に載っていても出さない</summary>
    readonly HashSet<string> hidden = [];
    string shown = "";
    readonly OrderedDictionary<string, (double I, long At)> latest = [];

    public SeisSource(RtsBoard board, SeisOptions? options = null)
    {
        this.board = board;
        o = options ?? new SeisOptions();
        status = new StatusTracker("seisjs", o.OnStatus, new SourceTransport { Kind = "websocket" });
        http = o.Http ?? SharedHttp;
        wait = o.Sleep ?? Fetching.Sleep;
        now = o.Now ?? (() => Time.NowMs());
        log = o.Log ?? Console.WriteLine;
    }

    public string Id => "seisjs";
    public SourceStatus Status() => status.Get();

    /// <summary>位置として使える数か</summary>
    static RtsStation? LonLat(JsonElement? x, JsonElement? y) =>
        ForeignJs.Num(x) is { } lon && ForeignJs.Num(y) is { } lat && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180 ? new RtsStation(lon, lat) : null;

    /// <summary>観測点の一覧 (<c>seis_list.json</c>) を読む。使える (<c>enable</c>)・位置を隠していない (<c>private</c> でない) 観測点だけ</summary>
    public static OrderedDictionary<string, RtsStation> ParseList(JsonElement doc)
    {
        var out_ = new OrderedDictionary<string, RtsStation>();
        if (doc.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) throw new FormatException("観測点の一覧が読めません");
        foreach (var (id, v) in JsJson.Entries(doc))
        {
            var s = (JsonElement?)v;
            if (ForeignJs.Get(s, "enable") is { ValueKind: JsonValueKind.False } || ForeignJs.Get(s, "private") is { ValueKind: JsonValueKind.True }) continue;
            if (LonLat(ForeignJs.Get(s, "longitude"), ForeignJs.Get(s, "latitude")) is not { } at) continue;
            out_[id] = at;
        }
        return out_;
    }

    /// <summary>1 件を読む。heartbeat や読めないものは null</summary>
    public static SeisReading? Parse(JsonElement doc)
    {
        if (doc.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return null;
        if (ForeignJs.Str(ForeignJs.Get(doc, "type")) is not { } id || id is "heartbeat" or "pong") return null;
        if (ForeignJs.Num(ForeignJs.Get(doc, "CalcShindo")) is not { } i) return null;
        var hide = ForeignJs.Get(doc, "private") is { ValueKind: JsonValueKind.True };
        return new SeisReading(id, i, hide ? null : LonLat(ForeignJs.Get(doc, "longitude"), ForeignJs.Get(doc, "latitude")), hide);
    }

    /// <summary>一覧と観測で知った観測点を合わせ、隠すものを除く。変わったときだけ画面に配る</summary>
    void Publish()
    {
        OrderedDictionary<string, RtsStation> m;
        lock (gate)
        {
            m = [];
            foreach (var (id, at) in listed.Concat(found))
                if (!hidden.Contains(id)) m[id] = at;
            var look = new StringBuilder();
            foreach (var (id, at) in m.OrderBy(p => p.Key, StringComparer.Ordinal))
                look.Append(id).Append('\n').Append(Json.NumberText(at.Lon)).Append(',').Append(Json.NumberText(at.Lat)).Append('\n');
            var text = look.ToString();
            if (text == shown) return;
            shown = text;
        }
        board.SetStations(m);
    }

    /// <summary>観測点の一覧を取る。変わっていなければ (304) 何もしない。取れたら true</summary>
    async Task<bool> LoadList(CancellationToken stop)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(20_000);
            using var req = new HttpRequestMessage(HttpMethod.Get, o.ListUrl);
            req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
            string? tag;
            lock (gate) tag = etag;
            if (tag is not null) req.Headers.TryAddWithoutValidation("if-none-match", tag);
            using var res = await http.SendAsync(req, timeout.Token);
            if ((int)res.StatusCode == 304) return true;
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"{o.ListUrl} が {(int)res.StatusCode} を返しました");
            var list = ParseList(ForeignJs.ParseJson(await Fetching.ReadTextCapped(res, o.ListUrl, timeout.Token)));
            lock (gate)
            {
                listed = list;
                etag = res.Headers.ETag?.ToString() is { Length: > 0 } e ? e : null;
                foreach (var id in listed.Keys) found.Remove(id);
            }
            Publish();
            return true;
        }
        catch (Exception e)
        {
            if (!stop.IsCancellationRequested) log($"[seisjs] 観測点の一覧を取れませんでした: {Fetching.Describe(e)}");
            return false;
        }
    }

    /// <summary>
    /// 受けた値を 1 つ入れる。一覧に無い観測点も、位置が付いていれば足す (上限 <see cref="MaxFound"/>)。
    /// 観測点の表の変わり目は、次のまとめ (<see cref="Flush"/>) で画面に配る
    /// </summary>
    void Take(SeisReading r)
    {
        lock (gate)
        {
            if (r.Private)
            {
                // 位置を隠すよう求められた観測点は出さない (一覧を取り直しても外したまま)
                latest.Remove(r.Id);
                hidden.Add(r.Id);
                return;
            }
            hidden.Remove(r.Id);
            if (!listed.ContainsKey(r.Id) && r.At is { } at && (found.ContainsKey(r.Id) || found.Count < MaxFound)) found[r.Id] = at;
            // JS の Map.set と同じく、ある鍵は置き場を変えない
            latest[r.Id] = (r.I, now());
        }
    }

    /// <summary>新しい値だけをまとめて board に入れる</summary>
    void Flush()
    {
        Publish();
        var i = new List<KeyValuePair<string, double>>();
        lock (gate)
        {
            var t = now();
            foreach (var (id, v) in latest.ToList())
            {
                if (t - v.At < ValueTtlMs) i.Add(new(id, v.I));
                else latest.Remove(id);
            }
        }
        if (i.Count > 0) board.Put(i);
    }

    public async Task RunAsync(CancellationToken stop)
    {
        // 1 日ごとに観測点の一覧を取り直す
        _ = Refresh(stop);
        using var timer = TimeProvider.System.CreateTimer(_ =>
        {
            try
            {
                Flush();
            }
            catch (Exception e)
            {
                log($"[seisjs] まとめて配れませんでした: {Fetching.Describe(e)}");
            }
        }, null, TimeSpan.FromMilliseconds(o.FlushMs), TimeSpan.FromMilliseconds(o.FlushMs));
        await SocketLoop.Run(new SocketLoopOptions
        {
            Url = o.Url,
            Status = status,
            Connect = o.Connect,
            Backoff = o.Backoff,
            Sleep = o.Sleep,
            Log = o.Log,
            OnClose = _ =>
            {
                lock (gate) latest.Clear();
            },
            OnMessage = (text, _) =>
            {
                status.Seen(false);
                var r = Parse(ForeignJs.ParseJson(text));
                if (r is null) return;
                status.Seen(true);
                Take(r);
            },
        }, stop);
    }

    async Task Refresh(CancellationToken stop)
    {
        try
        {
            await RefreshLoop.Run(LoadList, o.ListEveryMs, wait, stop);
        }
        catch (Exception e)
        {
            log($"[seisjs] 観測点の一覧の取得が止まりました: {Fetching.Describe(e)}");
        }
    }
}
