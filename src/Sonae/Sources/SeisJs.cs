using System.Text;
using System.Text.Json;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>1 件の観測の値。<c>I</c> は観測点が計算した計測震度。<c>At</c> は位置 (位置を隠した観測点は無し)</summary>
public sealed record SeisReading(string Id, double I, RtsStation? At, bool Private);

public sealed record SeisOptions
{
    public string Url { get; init; } = "wss://seisjs.wolfx.jp/all_seis";
    public Func<string, ISocket>? Connect { get; init; }
    /// <summary>まとめて配る間隔 (1 秒)</summary>
    public double FlushMs { get; init; } = 1_000;
    /// <summary>この間なにも送ってこない観測点は地図から外す (1 日)</summary>
    public double StationTtlMs { get; init; } = 24 * 60 * 60_000;
    public Func<long>? Now { get; init; }
    public Action<SourceStatus>? OnStatus { get; init; }
    public Action<string>? Log { get; init; }
    public Backoff? Backoff { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
}

/// <summary>
/// Wolfx SeisJS (有志の観測点のいまの揺れ)。docs/design.md の 2.10。
///
/// - 家族用も公開モードも、個別の許諾は要らない。出典は「Wolfx Project (SeisJS)」
/// - 接続はサーバーごとに 1 本を使い回し、切れたら P2P・Wolfx と同じ <see cref="SocketLoop"/> で張り直す。90 秒何も来なければ張り直す
/// - 観測点はそれぞれ約 1 秒ごとに送ってくる。受けた値は 1 秒ごとにまとめて <see cref="RtsBoard"/> に入れる
/// - 観測点の位置は、観測に付いてくるものを使う。観測点の一覧 (<c>seis_list.json</c>) は 2026-12 に配信元から消えた
/// - <b>通知には使わない。</b> DB にも Broker にも入れない (地図の点の色だけ。TREM-RTS と同じ)
/// - 値は観測点が計算した <c>CalcShindo</c>。非公式で、気象庁の震度ではない
/// - <c>private</c> の観測点 (持ち主が位置を隠すよう求めたもの) は出さない
/// </summary>
public sealed class SeisSource : ISource
{
    /// <summary>これより古い観測点の値は、まとめに入れない (ミリ秒)</summary>
    const long ValueTtlMs = 5_000;

    /// <summary>観測で位置を知った観測点を覚える数の上限</summary>
    const int MaxStations = 200;

    readonly RtsBoard board;
    readonly SeisOptions o;
    readonly StatusTracker status;
    readonly Func<long> now;
    readonly Action<string> log;
    readonly Lock gate = new();
    /// <summary>観測で位置を知った観測点と、最後に送ってきた時刻</summary>
    readonly OrderedDictionary<string, (RtsStation At, long Seen)> stations = [];
    string shown = "";
    readonly OrderedDictionary<string, (double I, long At)> latest = [];

    public SeisSource(RtsBoard board, SeisOptions? options = null)
    {
        this.board = board;
        o = options ?? new SeisOptions();
        status = new StatusTracker("seisjs", o.OnStatus, new SourceTransport { Kind = "websocket" });
        now = o.Now ?? (() => Time.NowMs());
        log = o.Log ?? Console.WriteLine;
    }

    public string Id => "seisjs";
    public SourceStatus Status() => status.Get();

    /// <summary>位置として使える数か。配信元は、位置を隠したときと分からないときに両方 0 を送る</summary>
    static RtsStation? LonLat(JsonElement? x, JsonElement? y) =>
        ForeignJs.Num(x) is { } lon && ForeignJs.Num(y) is { } lat && Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180 && (lon, lat) != (0, 0) ? new RtsStation(lon, lat) : null;

    /// <summary>1 件を読む。heartbeat や読めないものは null</summary>
    public static SeisReading? Parse(JsonElement doc)
    {
        if (doc.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return null;
        if (ForeignJs.Str(ForeignJs.Get(doc, "type")) is not { } id || id is "heartbeat" or "pong") return null;
        if (ForeignJs.Num(ForeignJs.Get(doc, "CalcShindo")) is not { } i) return null;
        var hide = ForeignJs.Get(doc, "private") is { ValueKind: JsonValueKind.True };
        return new SeisReading(id, i, hide ? null : LonLat(ForeignJs.Get(doc, "longitude"), ForeignJs.Get(doc, "latitude")), hide);
    }

    /// <summary>しばらく送ってこない観測点を外し、変わったときだけ画面に配る</summary>
    void Publish()
    {
        OrderedDictionary<string, RtsStation> m;
        lock (gate)
        {
            var t = now();
            foreach (var (id, s) in stations.ToList())
                if (t - s.Seen >= o.StationTtlMs) stations.Remove(id);
            m = [];
            foreach (var (id, s) in stations) m[id] = s.At;
            var look = new StringBuilder();
            foreach (var (id, at) in m.OrderBy(p => p.Key, StringComparer.Ordinal))
                look.Append(id).Append('\n').Append(JsNumber.Text(at.Lon)).Append(',').Append(JsNumber.Text(at.Lat)).Append('\n');
            var text = look.ToString();
            if (text == shown) return;
            shown = text;
        }
        board.SetStations(m);
    }

    /// <summary>
    /// 受けた値を 1 つ入れる。位置が付いていれば観測点を足す (上限 <see cref="MaxStations"/>)。
    /// 観測点の表の変わり目は、次のまとめ (<see cref="Flush"/>) で画面に配る
    /// </summary>
    void Take(SeisReading r)
    {
        lock (gate)
        {
            if (r.Private || r.At is not { } at)
            {
                // 位置を隠すよう求められた観測点と位置の分からない観測点は出さない (前に知った位置も使わない)
                latest.Remove(r.Id);
                stations.Remove(r.Id);
                return;
            }
            if (!stations.ContainsKey(r.Id) && stations.Count >= MaxStations) return;
            // ある鍵は置き場を変えない (並びは初めて知った順のまま)
            stations[r.Id] = (at, now());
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
        try
        {
            await Listen(stop);
        }
        finally
        {
            // 管理画面で止めたら、地図の点も外す
            lock (gate)
            {
                stations.Clear();
                latest.Clear();
            }
            Publish();
        }
    }

    async Task Listen(CancellationToken stop)
    {
        await using var timer = TimeProvider.System.CreateTimer(_ =>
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
}
