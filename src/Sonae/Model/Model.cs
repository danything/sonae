using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sonae.Model;

// 正規化したイベントのモデル (src/lib/model.ts と同じ形。docs/design.md の 2.2)。
// JSON の名前は camelCase、無い値 (TS の undefined) は null にして書かない。文字の種類 (震度・状態など) は TS と同じ文字のまま持つ。
// 値が「無い」と「null」の 2 つある所 (magnitude) は MaybeNull で分ける。

/// <summary>TS の <c>number | null</c> の欄 (欄が無い = C# の null、JSON の null = <see cref="Value"/> が null)</summary>
[JsonConverter(typeof(MaybeNullConverter))]
public readonly record struct MaybeNull(double? Value)
{
    public static readonly MaybeNull Null = new(null);
    public static implicit operator MaybeNull(double v) => new(v);
}

public sealed class MaybeNullConverter : JsonConverter<MaybeNull>
{
    public override MaybeNull Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Null ? MaybeNull.Null : new MaybeNull(reader.GetDouble());

    public override void Write(Utf8JsonWriter writer, MaybeNull value, JsonSerializerOptions options)
    {
        if (value.Value is { } v) Json.WriteNumber(writer, v);
        else writer.WriteNullValue();
    }

    public override bool HandleNull => true;
}

public sealed record Hypocenter
{
    public required string Name { get; init; }
    public double? Lat { get; init; }
    public double? Lon { get; init; }
    public double? DepthKm { get; init; }
}

public sealed record PredictedArea
{
    public required string Name { get; init; }
    public required string Upper { get; init; }
    public string? Lower { get; init; }
    public bool? Over { get; init; }
}

public sealed record Eew
{
    public required string EventId { get; init; }
    public required int Serial { get; init; }
    public required string IssuedAt { get; init; }
    /// <summary>warning / forecast</summary>
    public required string Kind { get; init; }
    public required bool Final { get; init; }
    public required bool Cancelled { get; init; }
    public required string Status { get; init; }
    public required bool Assumed { get; init; }
    public string? OriginTime { get; init; }
    public Hypocenter? Hypocenter { get; init; }
    public double? Magnitude { get; init; }
    public string? MaxInt { get; init; }
    public bool? MaxIntOver { get; init; }
    public List<PredictedArea>? AreaInts { get; init; }
    public required List<string> WarnAreas { get; init; }
    public List<string>? Areas { get; init; }
    public required List<string> Sources { get; init; }
    public required string UpdatedAt { get; init; }
}

public sealed record AreaIntensity
{
    public string? Code { get; init; }
    public required string Name { get; init; }
    public string? Pref { get; init; }
    public required string Int { get; init; }
}

public sealed record StationIntensity
{
    public string? Code { get; init; }
    public required string Name { get; init; }
    public string? Pref { get; init; }
    public required string Int { get; init; }
}

public sealed record QuakeReport
{
    public required string Kind { get; init; }
    public string? Code { get; init; }
    public required string Source { get; init; }
    public required string InfoType { get; init; }
    public required string ReportedAt { get; init; }
    public bool? Cancelled { get; init; }
    public string? Headline { get; init; }
    public string? OriginTime { get; init; }
    public string? TargetTime { get; init; }
    public Hypocenter? Hypocenter { get; init; }
    public MaybeNull? Magnitude { get; init; }
    public string? MagnitudeText { get; init; }
    public string? MaxInt { get; init; }
    public required List<AreaIntensity> Areas { get; init; }
    public required List<StationIntensity> Stations { get; init; }
    public required List<string> Comments { get; init; }
}

public sealed record Quake
{
    public required string Id { get; init; }
    public string? EventId { get; init; }
    public required string Status { get; init; }
    public string? OriginTime { get; init; }
    public Hypocenter? Hypocenter { get; init; }
    public MaybeNull? Magnitude { get; init; }
    public string? MagnitudeText { get; init; }
    public string? MaxInt { get; init; }
    public required List<AreaIntensity> Areas { get; init; }
    public required List<StationIntensity> Stations { get; init; }
    public required List<string> Comments { get; init; }
    public required bool Foreign { get; init; }
    public required bool Cancelled { get; init; }
    public required bool Provisional { get; init; }
    public required List<string> Sources { get; init; }
    public string? HypocenterSource { get; init; }
    public required List<QuakeReport> Reports { get; init; }
    public required string UpdatedAt { get; init; }
}

public sealed record TsunamiArea
{
    public string? Code { get; init; }
    public required string Name { get; init; }
    public required string Grade { get; init; }
    public required string KindName { get; init; }
    public bool? Immediate { get; init; }
    public string? ArrivalTime { get; init; }
    public string? Condition { get; init; }
    public string? MaxHeightText { get; init; }
}

public sealed record TsunamiObservation
{
    public string? Area { get; init; }
    public required string Station { get; init; }
    public required bool Offshore { get; init; }
    public string? ArrivalTime { get; init; }
    public string? Initial { get; init; }
    public string? MaxHeightText { get; init; }
    public string? Condition { get; init; }
}

public sealed record Tsunami
{
    public required string Id { get; init; }
    public required List<string> EventIds { get; init; }
    public required string Status { get; init; }
    public required string IssuedAt { get; init; }
    public string? Headline { get; init; }
    public required List<TsunamiArea> Areas { get; init; }
    public required List<TsunamiObservation> Observations { get; init; }
    public required bool Cancelled { get; init; }
    public required bool Ended { get; init; }
    public required bool Provisional { get; init; }
    public required List<string> Sources { get; init; }
    public string? AreasSource { get; init; }
    public required string UpdatedAt { get; init; }
}

public sealed record AreaLongPeriod
{
    public string? Code { get; init; }
    public required string Name { get; init; }
    public string? Pref { get; init; }
    public required string Lg { get; init; }
    public string? MaxInt { get; init; }
}

public sealed record StationLongPeriod
{
    public required string Name { get; init; }
    public string? Pref { get; init; }
    public string? Area { get; init; }
    public required string Lg { get; init; }
    public string? Int { get; init; }
    public double? Sva { get; init; }
}

public sealed record LongPeriod
{
    public required string Id { get; init; }
    public required string EventId { get; init; }
    public required string Status { get; init; }
    public required string ReportedAt { get; init; }
    public int? Serial { get; init; }
    public required string InfoType { get; init; }
    public required bool Cancelled { get; init; }
    public string? Headline { get; init; }
    public string? OriginTime { get; init; }
    public Hypocenter? Hypocenter { get; init; }
    public MaybeNull? Magnitude { get; init; }
    public string? MagnitudeText { get; init; }
    public string? MaxInt { get; init; }
    public required string MaxLg { get; init; }
    public int? Category { get; init; }
    public required List<AreaLongPeriod> Areas { get; init; }
    public required List<StationLongPeriod> Stations { get; init; }
    public string? Url { get; init; }
    public required string UpdatedAt { get; init; }
}

public sealed record EarthquakeCount
{
    public required string Type { get; init; }
    public string? Start { get; init; }
    public string? End { get; init; }
    public int? Number { get; init; }
    public int? Felt { get; init; }
}

public sealed record Advisory
{
    public required string Id { get; init; }
    public required string Code { get; init; }
    public string? Source { get; init; }
    public string? Url { get; init; }
    public List<EarthquakeCount>? Counts { get; init; }
    public string? Next { get; init; }
    public required string EventId { get; init; }
    public required string Title { get; init; }
    public string? SerialName { get; init; }
    public required string Status { get; init; }
    public required string InfoType { get; init; }
    public required string ReportedAt { get; init; }
    public required string Headline { get; init; }
    public required string Text { get; init; }
    public required bool Cancelled { get; init; }
    public required string UpdatedAt { get; init; }
}

public sealed record VolcanoAsh
{
    public required string Name { get; init; }
    public string? Code { get; init; }
    public required List<string> Cities { get; init; }
    public required List<string> CityCodes { get; init; }
}

public sealed record AshArea
{
    public required string Name { get; init; }
    public string? Code { get; init; }
    public string? Size { get; init; }
    /// <summary>[経度, 緯度] の並びの多角形の並び</summary>
    public required List<List<double[]>> Polygons { get; init; }
    public string? Direction { get; init; }
    public string? Distance { get; init; }
}

public sealed record AshWindow
{
    public required string Label { get; init; }
    public string? Start { get; init; }
    public string? End { get; init; }
    public required List<AshArea> Areas { get; init; }
}

public sealed record VolcanoAshMap
{
    public required string Id { get; init; }
    public required string Code { get; init; }
    public required string ReportedAt { get; init; }
    public required List<AshWindow> Windows { get; init; }
}

public sealed record VolcanoWarning
{
    public required string Name { get; init; }
    public string? Code { get; init; }
    public string? Condition { get; init; }
}

public sealed record VolcanoPlume
{
    public string? Height { get; init; }
    public string? SeaLevel { get; init; }
    public string? Direction { get; init; }
}

public sealed record Volcano
{
    public required string Id { get; init; }
    public required string Code { get; init; }
    public required string EventId { get; init; }
    public required string Status { get; init; }
    public required string InfoType { get; init; }
    public required string ReportedAt { get; init; }
    public string? EventTime { get; init; }
    public required string Title { get; init; }
    public required string Headline { get; init; }
    public required List<VolcanoArea> Volcanoes { get; init; }
    public VolcanoWarning? Warning { get; init; }
    public required List<string> Cities { get; init; }
    public List<string>? CityCodes { get; init; }
    public string? Activity { get; init; }
    public string? Prevention { get; init; }
    public string? NextAdvisory { get; init; }
    public string? Appendix { get; init; }
    public string? ValidUntil { get; init; }
    public List<VolcanoAsh>? Ash { get; init; }
    public VolcanoPlume? Plume { get; init; }
    public string? Observation { get; init; }
    public string? Source { get; init; }
    public required bool Cancelled { get; init; }
    public required string UpdatedAt { get; init; }
}

public sealed record VolcanoArea
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public double? Lat { get; init; }
    public double? Lon { get; init; }
    public required string Kind { get; init; }
    public string? KindCode { get; init; }
    public string? Condition { get; init; }
    public string? LastKind { get; init; }
    public int? Level { get; init; }
}

public sealed record ForeignReport
{
    public required string Source { get; init; }
    public required string SourceId { get; init; }
    public string? Url { get; init; }
    public required string OriginTime { get; init; }
    public required double Lat { get; init; }
    public required double Lon { get; init; }
    public double? DepthKm { get; init; }
    public double? Magnitude { get; init; }
    public string? MagType { get; init; }
    public required string Place { get; init; }
    public bool? Tsunami { get; init; }
    public string? UpdatedAt { get; init; }
}

public sealed record ForeignQuake
{
    public required string Id { get; init; }
    public required string OriginTime { get; init; }
    public required double Lat { get; init; }
    public required double Lon { get; init; }
    public double? DepthKm { get; init; }
    public double? Magnitude { get; init; }
    public string? MagType { get; init; }
    public required string Place { get; init; }
    public required bool Tsunami { get; init; }
    public required List<ForeignReport> Reports { get; init; }
    public required string UpdatedAt { get; init; }
}

public sealed record WarningKind
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required int Level { get; init; }
    public required string Status { get; init; }
}

public sealed record WarningArea
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required List<WarningKind> Kinds { get; init; }
}

public sealed record CodeName
{
    public required string Code { get; init; }
    public required string Name { get; init; }
}

public sealed record WeatherWarning
{
    public required string Id { get; init; }
    public required string Code { get; init; }
    public required CodeName Office { get; init; }
    public required string Status { get; init; }
    public required string InfoType { get; init; }
    public required string ReportedAt { get; init; }
    public required string Title { get; init; }
    public required string Headline { get; init; }
    public required List<WarningArea> Areas { get; init; }
    public required List<WarningArea> Released { get; init; }
    public string? Source { get; init; }
    public required string UpdatedAt { get; init; }
}

public sealed record WeatherSection
{
    public required string Title { get; init; }
    public required List<string> Lines { get; init; }
}

public sealed record CircleAxis
{
    public string? Direction { get; init; }
    public required double Km { get; init; }
}

public sealed record TyphoonCircle
{
    public required double Lat { get; init; }
    public required double Lon { get; init; }
    public required List<CircleAxis> Axes { get; init; }
}

public sealed record TyphoonNow
{
    public string? Time { get; init; }
    public string? Number { get; init; }
    public string? Name { get; init; }
    public string? NameKana { get; init; }
    public string? Remark { get; init; }
    public string? ClassName { get; init; }
    public string? AreaClass { get; init; }
    public string? IntensityClass { get; init; }
    public double? Lat { get; init; }
    public double? Lon { get; init; }
    public string? Location { get; init; }
    public string? Direction { get; init; }
    public string? Speed { get; init; }
    public double? PressureHpa { get; init; }
    public double? MaxWindMs { get; init; }
    public double? MaxGustMs { get; init; }
    public TyphoonCircle? Storm { get; init; }
    public TyphoonCircle? Gale { get; init; }
}

public sealed record TyphoonForecast
{
    public required int Hours { get; init; }
    public required string Time { get; init; }
    public required TyphoonCircle Circle { get; init; }
    public List<CircleAxis>? StormWarning { get; init; }
    public string? ClassName { get; init; }
    public string? AreaClass { get; init; }
    public string? IntensityClass { get; init; }
    public string? Location { get; init; }
    public string? Direction { get; init; }
    public string? Speed { get; init; }
    public double? PressureHpa { get; init; }
    public double? MaxWindMs { get; init; }
    public double? MaxGustMs { get; init; }
}

public sealed record ProbabilityArea
{
    public required string Name { get; init; }
    public required List<double> Steps { get; init; }
    public required List<double> Days { get; init; }
}

public sealed record TyphoonProbability
{
    public required string Series { get; init; }
    public required string Status { get; init; }
    public required string ReportedAt { get; init; }
    public required string BaseTime { get; init; }
    public string? Number { get; init; }
    public string? Name { get; init; }
    public required List<string> StepTimes { get; init; }
    public required List<int> DayHours { get; init; }
    public required Dictionary<string, ProbabilityArea> Areas { get; init; }
}

public sealed record RiverLevel
{
    public required string Time { get; init; }
    public required string Label { get; init; }
    public double? M { get; init; }
}

public sealed record RiverCriterion
{
    public required string Name { get; init; }
    public required double M { get; init; }
}

public sealed record RiverStation
{
    public required string Name { get; init; }
    public required string Code { get; init; }
    public string? Location { get; init; }
    public required bool Base { get; init; }
    public required List<RiverLevel> Levels { get; init; }
    public required List<RiverCriterion> Criteria { get; init; }
}

public sealed record WeatherInfo
{
    public required string Id { get; init; }
    public required string Kind { get; init; }
    public required string Code { get; init; }
    public required string Series { get; init; }
    public required string Status { get; init; }
    public required string InfoType { get; init; }
    public required string ReportedAt { get; init; }
    public string? ValidUntil { get; init; }
    public required string Title { get; init; }
    public required string Headline { get; init; }
    public string? Text { get; init; }
    public List<WeatherSection>? Sections { get; init; }
    public int? Level { get; init; }
    public string? KindName { get; init; }
    public required List<CodeName> Areas { get; init; }
    public TyphoonNow? Typhoon { get; init; }
    public List<TyphoonForecast>? TyphoonForecasts { get; init; }
    public List<RiverStation>? Stations { get; init; }
    public string? Source { get; init; }
    public required bool Cancelled { get; init; }
    public required string UpdatedAt { get; init; }
}

public sealed record OutlookDay
{
    public required string Date { get; init; }
    public required string Rank { get; init; }
}

public sealed record OutlookKind
{
    public required string Name { get; init; }
    public required List<OutlookDay> Days { get; init; }
}

public sealed record OutlookArea
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required List<OutlookKind> Kinds { get; init; }
}

public sealed record WarningOutlook
{
    public required string Id { get; init; }
    public required string Code { get; init; }
    public required CodeName Office { get; init; }
    public required string Status { get; init; }
    public required string ReportedAt { get; init; }
    public required string Title { get; init; }
    public required List<string> Dates { get; init; }
    public required List<OutlookArea> Areas { get; init; }
    public required string UpdatedAt { get; init; }
}

/// <summary>SSE と DB の events に載る 1 件。中身 (data) はその時点のまるごとの姿を JSON にしたもの</summary>
public sealed record SonaeEvent(long Seq, string Type, string Data);

public sealed record RoadDiscoverStatus
{
    public required bool Discover { get; init; }
    public required List<string> Disasters { get; init; }
    public required int Manual { get; init; }
    public string? CheckedAt { get; init; }
    public string? Problem { get; init; }
}

public sealed record SourceTransport
{
    /// <summary>websocket / sse / poll</summary>
    public required string Kind { get; init; }
    public double? EveryMs { get; init; }
}

public sealed record SourceStatus
{
    public required string Id { get; init; }
    public required string State { get; init; }
    public string? Reason { get; init; }
    public string? LastSeenAt { get; init; }
    public string? LastMessageAt { get; init; }
    public string? LastError { get; init; }
    public required string Since { get; init; }
    public RoadDiscoverStatus? Roads { get; init; }
    public SourceTransport? Transport { get; init; }
}
