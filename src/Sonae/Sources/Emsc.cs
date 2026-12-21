using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;
using static Sonae.Sources.ForeignJs;

namespace Sonae.Sources;

public sealed record EmscOptions
{
    public string? Url { get; init; }
    public Func<string, ISocket>? Connect { get; init; }
    public Backoff? Backoff { get; init; }
    public Action<string>? Log { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public TimeProvider? Time { get; init; }
}

/// <summary>
/// EMSC (欧州地中海地震センター) の Seismic Portal の WebSocket。世界の地震の発表と更新を、そのたびに送ってくる。
/// M4.5 以上 (USGS のフィードと同じ) だけを受ける。鍵は unid と更新の時刻。張り直しは 5 秒から倍々、上限 2 分 (半分までの揺らぎ)。
/// 10 分何も来なければ張り直す。CC BY 4.0、出典「Credit: EMSC-CSEM SeismicPortal」。
/// 丸ごと・大部分を配り直すには書面の許可が要る (docs/design.md の 1 章)
/// </summary>
public sealed partial class EmscSource(ISourceContext ctx, EmscOptions? opts = null) : ISource
{
    public const string Ws = "wss://www.seismicportal.eu/standing_order/websocket";
    /// <summary>受ける M の下限 (USGS の 4.5_hour と同じ)</summary>
    const double MinMagnitude = 4.5;

    readonly EmscOptions o = opts ?? new EmscOptions();
    readonly StatusTracker status = new("emsc", ctx.OnStatus, new SourceTransport { Kind = "websocket" }, opts?.Time);

    public string Id => "emsc";
    public SourceStatus Status() => status.Get();

    [GeneratedRegex("^[0-9A-Za-z_]+\\z")]
    private static partial Regex UnidPattern();

    /// <summary>1 通を読む。M が下限より小さいもの・地震でないもの・読めないものは null。JSON でなければ例外 (その 1 通を捨てる)</summary>
    public static Incoming? Parse(string text)
    {
        var msg = ParseJson(text);
        if (msg.ValueKind == JsonValueKind.Null) throw new FormatException("null は読めません");
        var action = Str(Get(msg, "action"));
        if (action is not ("create" or "update")) return null;
        var data = Get(msg, "data");
        var p = Get(data, "properties");
        var unid = StrTrim(Get(p, "unid")) ?? StrTrim(Get(data, "id"));
        var time = StrTrim(Get(p, "time"));
        var lat = NumOrText(Get(p, "lat"));
        var lon = NumOrText(Get(p, "lon"));
        var mag = NumOrText(Get(p, "mag"));
        if (unid is null || time is null || lat is null || lon is null) return null;
        var at = Time.Parse(time);
        if (!double.IsFinite(at)) return null;
        // ke は地震、se は地震らしいもの。爆破 (km・kx) などは採らない。印が無ければ地震とみなす
        var evtype = StrTrim(Get(p, "evtype"));
        if (evtype is not null && evtype != "ke" && evtype != "se") return null;
        if (mag is null || mag < MinMagnitude) return null;
        var depth = NumOrText(Get(p, "depth"));
        var updated = StrTrim(Get(p, "lastupdate"));
        var updatedMs = updated is null ? double.NaN : Time.Parse(updated);
        var report = new ForeignReport
        {
            Source = "emsc",
            SourceId = unid,
            Url = UnidPattern().IsMatch(unid) ? $"https://www.seismicportal.eu/eventdetails.html?unid={unid}" : null,
            OriginTime = Iso(at),
            Lat = lat.Value,
            Lon = lon.Value,
            DepthKm = depth is { } d ? Math.Abs(d) : null,
            Magnitude = mag,
            MagType = StrTrim(Get(p, "magtype")),
            // 地域の名前は Flinn-Engdahl の地域名 (大文字) のまま
            Place = StrTrim(Get(p, "flynn_region")) ?? "",
            UpdatedAt = double.IsFinite(updatedMs) ? Iso(updatedMs) : null,
        };
        return new Incoming
        {
            Source = "emsc",
            // 更新の時刻が無い続報でも、M・位置・深さが変われば別の鍵にする
            Key = $"{unid}@{report.UpdatedAt ?? $"{report.OriginTime}:{JsNumber.Text(mag.Value)}:{JsNumber.Text(lat.Value)}:{JsNumber.Text(lon.Value)}:{(depth is { } x ? JsNumber.Text(x) : "")}"}",
            Code = "websocket",
            Body = text,
            Items = [new ForeignItem(report)],
        };
    }

    public Task RunAsync(CancellationToken stop)
    {
        var log = o.Log ?? Console.WriteLine;
        return SocketLoop.Run(new SocketLoopOptions
        {
            Url = o.Url ?? Ws,
            Status = status,
            Connect = o.Connect,
            // 揺らぎは半分まで (いつも 2.5 秒以上は空ける)
            Backoff = o.Backoff ?? new Backoff(5_000, 120_000, () => 0.5 + Random.Shared.NextDouble() / 2),
            IdleMs = 10 * 60_000,
            Sleep = o.Sleep,
            Log = o.Log,
            Time = o.Time,
            OnMessage = (text, _) =>
            {
                status.Seen(false);
                Incoming? m;
                try
                {
                    m = Parse(text);
                }
                catch (Exception e)
                {
                    log($"[emsc] 読めない 1 通を捨てました: {Fetching.Describe(e)}");
                    return;
                }
                if (m is null || ctx.Seen("emsc", m.Key)) return;
                status.Seen(true);
                ctx.Emit(m);
            },
        }, stop);
    }
}
