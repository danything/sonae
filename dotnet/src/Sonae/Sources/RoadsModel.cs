using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sonae.Sources;

// 災害時の通行止めの線と YouTube のライブカメラの答えの形 (src/lib/map/roads.ts・livecams.ts)。DB の layer_cache と API の JSON

/// <summary>線の properties。<c>closed</c> は全面通行止め、<c>speed</c> は ETC2.0 の平均速度 (通れた道の目安)。無い項目は書かない</summary>
public sealed record RoadLine
{
    public required string Kind { get; init; }
    /// <summary>通行止め: 路線名。無ければ道路種別</summary>
    public string? Route { get; init; }
    /// <summary>通行止め: 区間 (「八代JCT〜八代南IC」)</summary>
    public string? Section { get; init; }
    /// <summary>通行止め: 規制の内容 (「全面通行止め」)</summary>
    public string? Rule { get; init; }
    public string? Reason { get; init; }
    /// <summary>通行止め: 規制を始めた時刻 (元の書き方のまま)</summary>
    public string? Since { get; init; }
    public double? LengthKm { get; init; }
    /// <summary>速度: 平均速度が時速 20 km 以下か</summary>
    public bool? Slow { get; init; }
    /// <summary>元のファイルの更新の時刻 (Last-Modified。無ければ取った時刻)</summary>
    public required string Updated { get; init; }
}

/// <summary>LineString か MultiLineString。座標は [経度, 緯度]</summary>
[JsonConverter(typeof(RoadGeometryConverter))]
public sealed record RoadGeometry(List<double[]>? Line, List<List<double[]>>? Lines)
{
    public string Type => Line is not null ? "LineString" : "MultiLineString";
}

public sealed record RoadFeature
{
    public string Type { get; init; } = "Feature";
    public required RoadLine Properties { get; init; }
    public required RoadGeometry Geometry { get; init; }
}

public sealed record RoadCollection
{
    public string Type { get; init; } = "FeatureCollection";
    public required List<RoadFeature> Features { get; init; }
}

/// <summary><c>/api/roads</c> の答え</summary>
public sealed record RoadResponse(bool Enabled, RoadCollection Data);

/// <summary>layer_cache に置く 1 つの URL の線</summary>
public sealed record CachedRoads
{
    public string? Etag { get; init; }
    public string? Modified { get; init; }
    public required RoadCollection Data { get; init; }
}

public sealed record Disaster
{
    public required string Slug { get; init; }
    public required string Name { get; init; }
    public required List<string> Urls { get; init; }
    public string? Etag { get; init; }
    public string? Modified { get; init; }
}

/// <summary>layer_cache に置く、自動で見つけたもの</summary>
public sealed record Discovered
{
    public string? Etag { get; init; }
    public string? Modified { get; init; }
    /// <summary>最後にトップページを読めた時刻 (304 も含む)</summary>
    public required string CheckedAt { get; init; }
    public required List<Disaster> Disasters { get; init; }
}

public sealed record LivecamState(string? VideoId, string? CheckedAt);

/// <summary><c>/api/livecams</c> の答え。カメラの id → いまの配信</summary>
public sealed record LivecamResponse(bool Enabled, Dictionary<string, LivecamState> Cams);

sealed class RoadGeometryConverter : JsonConverter<RoadGeometry>
{
    public override RoadGeometry Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var g = doc.RootElement;
        static double[] Pt(JsonElement p) => [p[0].GetDouble(), p[1].GetDouble()];
        static List<double[]> Ln(JsonElement l) => [.. l.EnumerateArray().Select(Pt)];
        var c = g.GetProperty("coordinates");
        return g.GetProperty("type").GetString() == "LineString"
            ? new RoadGeometry(Ln(c), null)
            : new RoadGeometry(null, [.. c.EnumerateArray().Select(Ln)]);
    }

    public override void Write(Utf8JsonWriter w, RoadGeometry value, JsonSerializerOptions options)
    {
        static void Ln(Utf8JsonWriter w, List<double[]> l)
        {
            w.WriteStartArray();
            foreach (var p in l)
            {
                w.WriteStartArray();
                foreach (var v in p) w.WriteNumberValue(v);
                w.WriteEndArray();
            }
            w.WriteEndArray();
        }
        w.WriteStartObject();
        w.WriteString("type", value.Type);
        w.WritePropertyName("coordinates");
        if (value.Line is { } line) Ln(w, line);
        else
        {
            w.WriteStartArray();
            foreach (var l in value.Lines ?? []) Ln(w, l);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(List<RoadFeature>))]
[JsonSerializable(typeof(RoadResponse))]
[JsonSerializable(typeof(CachedRoads))]
[JsonSerializable(typeof(Discovered))]
[JsonSerializable(typeof(LivecamResponse))]
public sealed partial class RoadsJson : JsonSerializerContext
{
    /// <summary>日本語を逃がさずに書く (JSON.stringify に寄せる)</summary>
    public static readonly RoadsJson Relaxed = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
