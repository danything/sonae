using System.Text.Json;
using System.Text.Json.Serialization;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>観測点の位置 [経度, 緯度] (src/lib/rts.ts の RtsStation)</summary>
public readonly record struct RtsStation(double Lon, double Lat);

/// <summary>画面に送る観測点の表 (<c>event: rts-stations</c>)。使える観測点だけ。点は [経度, 緯度]</summary>
public sealed record RtsStations(List<double[]> Stations);

/// <summary>
/// 画面に送るいまの揺れ (<c>event: rts</c>)。<c>At</c> はサーバーが受けた時刻 (ISO 8601)。
/// <c>Points</c> は値の来た観測点の [経度, 緯度, 計測震度]。空なら、いま揺れの値は無い
/// </summary>
public sealed record RtsFrame(string At, List<double[]> Points);

/// <summary>画面に送るときの SSE の event の名前</summary>
public sealed record RtsEvents(string Stations, string Frame);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RtsFrame))]
[JsonSerializable(typeof(RtsStations))]
internal sealed partial class RtsJson : JsonSerializerContext;

/// <summary>
/// 観測点のいまの揺れ (メモリだけ。rts-board.ts)。台湾の TREM-RTS (docs/design.md の 2.9) と Wolfx SeisJS (2.10) で 1 つずつ持つ。
/// 開いている画面の SSE (<c>/api/stream</c> の notices) が購読する。値は DB に入れず、Broker にも流さない
/// (Web Push・Webhook・読み上げに届かない)。
/// </summary>
/// <param name="clock">いまの時刻 (ミリ秒)</param>
/// <param name="events">既定は TREM-RTS の <c>rts-stations</c>・<c>rts</c></param>
/// <param name="minRepeatMs">
/// 見た目 (観測点ごとの震度の階級) が前と同じなら、前に配ってからこの時間たつまで配らない。
/// 0 なら受けるたびに配る (TREM-RTS)。画面は <see cref="StaleMs"/> 届かなければ灰色に戻すので、それより短くする
/// </param>
public sealed class RtsBoard(Func<long>? clock = null, RtsEvents? events = null, double minRepeatMs = 0)
{
    /// <summary>
    /// これより古い値は捨てる (ミリ秒。rts.ts の RTS_STALE_MS)。ExpTech の既定 (sleep) は、地震の間だけ 0.5 秒ごとに送り、
    /// 揺れが収まると送らなくなる。最後の色が残り続けないよう、10 秒届かなければ消す
    /// </summary>
    public const double StaleMs = 10_000;

    readonly Func<long> clock = clock ?? (() => Time.NowMs());
    readonly Lock gate = new();
    readonly List<Action<string>> listeners = [];
    IReadOnlyDictionary<string, RtsStation> stationsById = new Dictionary<string, RtsStation>();
    (long ReceivedAt, RtsFrame Frame)? last;
    (long At, string Look)? sent;

    public RtsEvents Events { get; } = events ?? new RtsEvents("rts-stations", "rts");

    public void SetStations(IReadOnlyDictionary<string, RtsStation> m)
    {
        lock (gate) stationsById = m;
        Emit("stations");
    }

    public RtsStations Stations()
    {
        lock (gate) return new RtsStations([.. stationsById.Values.Select(s => new[] { s.Lon, s.Lat })]);
    }

    /// <summary>揺れを受けた。位置の分かる観測点だけを、画面に送る形式にする</summary>
    public RtsFrame Put(IEnumerable<KeyValuePair<string, double>> i)
    {
        RtsFrame frame;
        lock (gate)
        {
            var points = new List<double[]>();
            foreach (var (id, v) in i)
                if (stationsById.TryGetValue(id, out var at)) points.Add([at.Lon, at.Lat, ForeignJs.Round(v * 10) / 10]);
            var now = clock();
            frame = new RtsFrame(Time.Iso(now), points);
            last = (now, frame);
            var look = minRepeatMs > 0 ? LookOf(points) : "";
            if (minRepeatMs > 0 && sent is { } s && s.Look == look && now - s.At < minRepeatMs) return frame;
            sent = (now, look);
        }
        Emit("frame");
        return frame;
    }

    /// <summary>いまの揺れ。古ければ無し</summary>
    public RtsFrame? Current(double staleMs = StaleMs)
    {
        lock (gate)
        {
            if (last is not { } l) return null;
            return clock() - l.ReceivedAt < staleMs ? l.Frame : null;
        }
    }

    public static string StationsJson(RtsStations s) => JsonSerializer.Serialize(s, RtsJson.Default.RtsStations);
    public static string FrameJson(RtsFrame f) => JsonSerializer.Serialize(f, RtsJson.Default.RtsFrame);

    /// <summary>変わったら呼ぶ (event の名前と、data に載せる JSON)。やめる関数を返す</summary>
    public Action Subscribe(Action<string, string> fn)
    {
        void Relay(string kind)
        {
            if (kind == "frame")
            {
                RtsFrame? f;
                lock (gate) f = last?.Frame;
                if (f is not null) fn(Events.Frame, JsonSerializer.Serialize(f, RtsJson.Default.RtsFrame));
            }
            else fn(Events.Stations, JsonSerializer.Serialize(Stations(), RtsJson.Default.RtsStations));
        }
        Action<string> relay = Relay;
        lock (gate) listeners.Add(relay);
        return () =>
        {
            lock (gate) listeners.Remove(relay);
        };
    }

    void Emit(string kind)
    {
        Action<string>[] now;
        lock (gate) now = [.. listeners];
        foreach (var fn in now)
        {
            try
            {
                fn(kind);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[rts] 配れませんでした: {Fetching.Describe(e)}");
            }
        }
    }

    /// <summary>
    /// 計測震度から震度の階級 (気象庁の階級の境と同じ切り方。rts.ts の rtsClass) を引く。0.5 未満は無し。
    /// TREM-net・SeisJS の観測点の値で、気象庁の震度ではない。色を引くためだけに使う
    /// </summary>
    public static string? Class(double i)
    {
        if (!double.IsFinite(i) || i < 0.5) return null;
        if (i < 1.5) return "1";
        if (i < 2.5) return "2";
        if (i < 3.5) return "3";
        if (i < 4.5) return "4";
        if (i < 5.0) return "5-";
        if (i < 5.5) return "5+";
        if (i < 6.0) return "6-";
        if (i < 6.5) return "6+";
        return "7";
    }

    /// <summary>画面での見た目 (観測点ごとの震度の階級)。同じなら配り直さなくてよい</summary>
    static string LookOf(List<double[]> points)
    {
        var parts = points.Select(p => $"{Json.NumberText(p[0])},{Json.NumberText(p[1])}:{Class(p[2]) ?? ""}").ToList();
        parts.Sort(string.CompareOrdinal);
        return string.Join(";", parts);
    }
}
