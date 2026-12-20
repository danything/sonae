using System.Text.Json;
using Sonae.Model;
using static Sonae.Sources.ForeignJs;

namespace Sonae.Sources;

/// <summary>
/// USGS (米国地質調査所) の地震の GeoJSON フィード (usgs.ts)。M4.5 以上の 1 時間分を 60 秒ごとに取る。
/// フィードは毎分作り直され <c>max-age=60</c> なので 60 秒より短く取らない。起動したときと長く途切れた後に 1 日分を 1 回読む。
/// 鍵は id と更新の時刻 (続報で直ったら、もう一度受ける)。U.S. Public Domain、出典「Credit: U.S. Geological Survey」
/// </summary>
public static class Usgs
{
    const string FeedBase = "https://earthquake.usgs.gov/earthquakes/feed/v1.0/summary";
    public const string Feed = FeedBase + "/4.5_hour.geojson";
    public const string DayFeed = FeedBase + "/4.5_day.geojson";

    /// <summary>1 つの地震を読む。地震でないもの (爆破など) と読めないものは null</summary>
    static ForeignReport? ReadFeature(JsonElement f)
    {
        if (f.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return null;
        var p = Get(f, "properties");
        var g = Get(f, "geometry");
        var coords = Get(g, "coordinates") is { ValueKind: JsonValueKind.Array } c ? c.EnumerateArray().ToList() : [];
        JsonElement? At(int i) => i < coords.Count ? coords[i] : null;
        var id = Str(Get(f, "id"));
        var time = Num(Get(p, "time"));
        var lon = Num(At(0));
        var lat = Num(At(1));
        if (string.IsNullOrEmpty(id) || time is null || lon is null || lat is null) return null;
        // 種類が書いてあって地震でなければ採らない
        if (Get(p, "type") is { } type && Str(type) != "earthquake") return null;
        var updated = Num(Get(p, "updated"));
        return new ForeignReport
        {
            Source = "usgs",
            SourceId = id,
            Url = Str(Get(p, "url")),
            OriginTime = Iso(time.Value),
            Lat = lat.Value,
            Lon = lon.Value,
            DepthKm = Num(At(2)),
            Magnitude = Num(Get(p, "mag")),
            MagType = Str(Get(p, "magType")),
            Place = Str(Get(p, "place")) ?? Str(Get(p, "title")) ?? "",
            Tsunami = Get(p, "tsunami") is { ValueKind: JsonValueKind.Number } t && t.TryGetDouble(out var n) && n == 1,
            UpdatedAt = updated is { } u ? Iso(u) : null,
        };
    }

    /// <summary>フィード 1 つを読む。形式が違えば例外 (その回を捨てる)</summary>
    public static List<Incoming> Parse(string text)
    {
        var doc = ParseJson(text);
        if (Str(Get(doc, "type")) != "FeatureCollection" || Get(doc, "features") is not { ValueKind: JsonValueKind.Array } features)
            throw new FormatException("GeoJSON の FeatureCollection ではありません");
        var out_ = new List<Incoming>();
        foreach (var f in features.EnumerateArray())
        {
            if (ReadFeature(f) is not { } r) continue;
            out_.Add(new Incoming
            {
                Source = "usgs",
                Key = $"{r.SourceId}@{r.UpdatedAt ?? r.OriginTime}",
                Code = "geojson",
                Body = Stringify(f),
                Items = [new ForeignItem(r)],
            });
        }
        return out_;
    }

    public static PollSource Source(ISourceContext ctx, HttpClient http, Func<PollOptions, PollOptions>? with = null)
    {
        var o = new PollOptions
        {
            Id = "usgs",
            Url = Feed,
            BackfillUrl = DayFeed,
            IntervalMs = 60_000,
            MinIntervalMs = 60_000,
            Parse = (text, _, _) => Task.FromResult(Parse(text)),
            Http = http,
        };
        return new PollSource(ctx, with is null ? o : with(o));
    }
}
