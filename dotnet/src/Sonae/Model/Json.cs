using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sonae.Model;

/// <summary>
/// モデルの JSON (JSON.stringify と同じ書き方に寄せる: camelCase・無い値は書かない・日本語は逃がさない)。
/// リフレクションを使わないよう、書き読みする型は <see cref="ModelJson"/> に並べる
/// </summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = ModelJson.Default,
    };

    /// <summary>JsonNode を書くとき (日本語を逃がさない)</summary>
    public static readonly JsonSerializerOptions NodeOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Write<T>(T value) =>
        JsonSerializer.Serialize(value, (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)Options.GetTypeInfo(typeof(T)));

    public static T? Read<T>(string json) =>
        JsonSerializer.Deserialize(json, (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)Options.GetTypeInfo(typeof(T)));

    /// <summary>JS の数の書き方 (整数は小数点なし)</summary>
    public static void WriteNumber(Utf8JsonWriter w, double v)
    {
        if (v == Math.Floor(v) && Math.Abs(v) < 1e15) w.WriteNumberValue((long)v);
        else w.WriteNumberValue(v);
    }

    /// <summary>JS の String(number)</summary>
    public static string NumberText(double v) =>
        v == Math.Floor(v) && Math.Abs(v) < 1e15 ? ((long)v).ToString(CultureInfo.InvariantCulture) : v.ToString("R", CultureInfo.InvariantCulture);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Eew))]
[JsonSerializable(typeof(Quake))]
[JsonSerializable(typeof(Tsunami))]
[JsonSerializable(typeof(Advisory))]
[JsonSerializable(typeof(Volcano))]
[JsonSerializable(typeof(LongPeriod))]
[JsonSerializable(typeof(ForeignQuake))]
[JsonSerializable(typeof(WeatherWarning))]
[JsonSerializable(typeof(WeatherInfo))]
[JsonSerializable(typeof(WarningOutlook))]
[JsonSerializable(typeof(VolcanoAshMap))]
[JsonSerializable(typeof(TyphoonProbability))]
[JsonSerializable(typeof(List<AshWindow>))]
[JsonSerializable(typeof(List<SourceStatus>))]
[JsonSerializable(typeof(List<RelayStatus>))]
[JsonSerializable(typeof(EewReport))]
[JsonSerializable(typeof(TsunamiReport))]
[JsonSerializable(typeof(LongPeriodReport))]
[JsonSerializable(typeof(QuakeReport))]
[JsonSerializable(typeof(ForeignReport))]
[JsonSerializable(typeof(List<PredictedArea>))]
public sealed partial class ModelJson : JsonSerializerContext;
