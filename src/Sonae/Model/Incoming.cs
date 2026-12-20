namespace Sonae.Model;

// 情報源から受けたもの (src/lib/server/sources/types.ts と同じ形)。まとめ方は Merge、保存は Store。

/// <summary>1 つの情報源の、緊急地震速報の 1 つの報 (Eew から sources・updatedAt を外し、source を足したもの)</summary>
public sealed record EewReport
{
    public required string EventId { get; init; }
    public required int Serial { get; init; }
    public required string IssuedAt { get; init; }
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
    /// <summary>wolfx / p2p / axis</summary>
    public required string Source { get; init; }
    /// <summary>警報の電文 (AXIS)。報数で新旧を決めない</summary>
    public bool? WarningTelegram { get; init; }
}

public sealed record TsunamiReport
{
    /// <summary>VTSE41 / VTSE51 / VTSE52 / P2P552</summary>
    public required string Code { get; init; }
    /// <summary>jma / jma-bosai-eqvol / p2p / wolfx</summary>
    public required string Source { get; init; }
    public required List<string> EventIds { get; init; }
    public required string Status { get; init; }
    public required string InfoType { get; init; }
    public required string ReportedAt { get; init; }
    public string? Headline { get; init; }
    /// <summary>予報区の状態。VTSE52 には無い (null)。P2P の解除と Wolfx の取消は空の並び</summary>
    public List<TsunamiArea>? Areas { get; init; }
    public required List<TsunamiObservation> Observations { get; init; }
}

/// <summary>長周期地震動に関する観測情報の 1 つの報 (LongPeriod から id・cancelled・updatedAt を外したもの)</summary>
public sealed record LongPeriodReport
{
    public required string EventId { get; init; }
    public required string Status { get; init; }
    public required string ReportedAt { get; init; }
    public int? Serial { get; init; }
    public required string InfoType { get; init; }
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
}

/// <summary>正規化した 1 件 (TS の Normalized の和)</summary>
public abstract record Normalized
{
    public abstract string Type { get; }
}

public sealed record EewItem(EewReport Report) : Normalized
{
    public override string Type => "eew";
}

public sealed record QuakeItem(string? EventId, string Status, QuakeReport Report) : Normalized
{
    public override string Type => "quake";
}

public sealed record TsunamiItem(TsunamiReport Report) : Normalized
{
    public override string Type => "tsunami";
}

/// <summary>advisory は updatedAt・cancelled を持たない形で来る (Store が埋める)</summary>
public sealed record AdvisoryItem(Advisory Advisory) : Normalized
{
    public override string Type => "advisory";
}

/// <summary>volcano は updatedAt・cancelled を持たない形で来る。ash は降灰予報の範囲 (別の表に置く)</summary>
public sealed record VolcanoItem(Volcano Volcano, List<AshWindow>? Ash = null) : Normalized
{
    public override string Type => "volcano";
}

public sealed record ForeignItem(ForeignReport Report) : Normalized
{
    public override string Type => "foreign";
}

public sealed record LongPeriodItem(LongPeriodReport Report) : Normalized
{
    public override string Type => "longperiod";
}

/// <summary>warning は updatedAt を持たない形で来る</summary>
public sealed record WarningItem(WeatherWarning Warning) : Normalized
{
    public override string Type => "warning";
}

/// <summary>weather は updatedAt・cancelled を持たない形で来る</summary>
public sealed record WeatherItem(WeatherInfo Info) : Normalized
{
    public override string Type => "weather";
}

/// <summary>outlook は updatedAt を持たない形で来る</summary>
public sealed record OutlookItem(WarningOutlook Outlook) : Normalized
{
    public override string Type => "outlook";
}

public sealed record TyphoonProbItem(string InfoType, TyphoonProbability Probability) : Normalized
{
    public override string Type => "typhoonprob";
}

/// <summary>原文を保存するだけで、読まない電文</summary>
public sealed record OtherItem(string Code) : Normalized
{
    public override string Type => "other";
}

/// <summary>情報源から受けたもの。Body は原文 (Wolfx は原文を残さないので無い)</summary>
public sealed record Incoming
{
    public required string Source { get; init; }
    /// <summary>情報源の中での重複の除去の鍵</summary>
    public required string Key { get; init; }
    public required string Code { get; init; }
    public string? Body { get; init; }
    public required List<Normalized> Items { get; init; }
    /// <summary>読めなかったときの理由 (原文だけ残す)</summary>
    public string? Error { get; init; }
}
