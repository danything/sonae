using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;
using static Sonae.Sources.ForeignJs;

namespace Sonae.Sources;

/// <summary>
/// GeoNet (ニュージーランド) の地震の API (geonet.ts)。改正メルカリ震度 4 以上が見込まれた地震 (新しい 100 件まで) を 2 分ごとに取る。
/// Accept に version=2 を付ける。取り消された地震 (quality が deleted) は採らない。
/// 鍵は publicID・時刻・M・位置 (更新の時刻が無いので、値が変われば別の鍵)。CC BY 3.0 NZ
/// </summary>
public static partial class Geonet
{
    public const string Url = "https://api.geonet.org.nz/quake?MMI=4";

    [GeneratedRegex("^[0-9a-z]+\\z", RegexOptions.IgnoreCase)]
    private static partial Regex IdPattern();

    static string R1(double? v) => v is { } x ? ToFixed(x, 1) : "";

    /// <summary>GeoJSON を読む。形式が違えば例外 (その回を捨てる)</summary>
    public static List<Incoming> Parse(string text)
    {
        var doc = ParseJson(text);
        if (Str(Get(doc, "type")) != "FeatureCollection" || Get(doc, "features") is not { ValueKind: JsonValueKind.Array } features)
            throw new FormatException("GeoJSON の FeatureCollection ではありません");
        var list = new List<Incoming>();
        foreach (var f in features.EnumerateArray())
        {
            var p = Get(f, "properties");
            var g = Get(f, "geometry");
            var c = Get(g, "coordinates") is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().ToList() : [];
            var id = StrTrim(Get(p, "publicID"));
            var time = StrTrim(Get(p, "time"));
            var lon = c.Count > 0 ? Num(c[0]) : null;
            var lat = c.Count > 1 ? Num(c[1]) : null;
            if (id is null || time is null || lat is null || lon is null) continue;
            if (!double.IsFinite(Time.Parse(time)) || Str(Get(p, "quality")) == "deleted") continue;
            var mag = Num(Get(p, "magnitude"));
            var depth = Num(Get(p, "depth"));
            var report = new ForeignReport
            {
                Source = "geonet",
                SourceId = id,
                Url = IdPattern().IsMatch(id) ? $"https://www.geonet.org.nz/earthquake/{id}" : null,
                OriginTime = Iso(Time.Parse(time)),
                Lat = lat.Value,
                Lon = lon.Value,
                DepthKm = depth,
                Magnitude = mag is { } m ? Round(m * 10) / 10 : null,
                Place = StrTrim(Get(p, "locality")) ?? "New Zealand",
            };
            list.Add(new Incoming
            {
                Source = "geonet",
                Key = $"{id}@{report.OriginTime}:{R1(mag)}:{ToFixed(lat.Value, 2)}:{ToFixed(lon.Value, 2)}:{R1(depth)}",
                Code = "geojson",
                Body = Stringify(f),
                Items = [new ForeignItem(report)],
            });
        }
        return list;
    }

    public static PollSource Source(ISourceContext ctx, HttpClient http, Func<PollOptions, PollOptions>? with = null)
    {
        var o = new PollOptions
        {
            Id = "geonet",
            Url = Url,
            IntervalMs = 120_000,
            MinIntervalMs = 60_000,
            Headers = new Dictionary<string, string> { ["accept"] = "application/vnd.geo+json;version=2" },
            Parse = (text, _, _) => Task.FromResult(Parse(text)),
            Http = http,
        };
        return new PollSource(ctx, with is null ? o : with(o));
    }
}
