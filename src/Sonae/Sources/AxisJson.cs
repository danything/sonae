using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>
/// AXIS の WebSocket の 1 通。Type は hello・heartbeat・error (Text)・eew (Report・Key)・jmx (Channel・Message)・
/// other (Channel)・unknown (Why はログに出し、原文と一緒に残す訳)
/// </summary>
public sealed record AxisMessage(string Type, string? Text = null, EewReport? Report = null, string? Key = null, string? Channel = null, JmxMessage? Message = null, string? Why = null);

/// <summary>
/// AXIS (合同会社プリオリス) の WebSocket で受けるものを読む。読むのは緊急地震速報のチャンネル (<c>eew</c>) と、
/// 気象庁の電文のチャンネル (<c>jmx-*</c>。<see cref="AxisJmx"/>)。
/// - つながると、まず文字の <c>hello</c> が来る。JSON はその後から読む
/// - 同時接続の上限を超えると <c>error: Connection limit exceeded. max=2</c> のような文字が来る
/// - ほかは <c>{ "channel": …, "message": { … } }</c> の JSON
///
/// <c>eew</c> の中身の形はログインしないと見られない文書にあり、確かめられていない。公開されている受信の例
/// (tests/fixtures/axis/README.md) の形に合わせ、知らない形のものは読まずに訳と原文を残す。
/// 警報の電文の報数は警報だけの数え方なので warningTelegram の印を付ける (Merge は報数で新旧を決めない)。
/// 地域ごとに警報か予報かの区別が形に無いので、警報の地域 (warnAreas) は持たない
/// </summary>
public static partial class AxisJson
{
    /// <summary>つながったときにサーバーが送る文字</summary>
    const string Hello = "hello";
    /// <summary>接続を保つために送る文字 (文書の受信の例が hb を送る)</summary>
    public const string Heartbeat = "hb";

    /// <summary>空白を除いて空でない文字</summary>
    static string? Str(JsonElement v) =>
        v.ValueKind == JsonValueKind.String && JsJson.Trim(JsJson.StringOf(v)) is { Length: > 0 } t ? t : null;

    [GeneratedRegex(@"^-?[0-9]+(\.[0-9]+)?\z")]
    private static partial Regex NumberPattern();

    /// <summary>数か、数の文字列 (「5.5」) を数に。読めなければ null</summary>
    static double? Num(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Number) return JsJson.Num(v);
        var s = Str(v) is { } t ? JsJson.Nfkc(t) : null;
        return s is not null && NumberPattern().IsMatch(s) ? JsNumber.TryParse(s, out var n) ? n : null : null;
    }

    [GeneratedRegex(@"(?:[zZ]|[+-][0-9]{2}:[0-9]{2})\z")]
    private static partial Regex ZonePattern();

    /// <summary>ISO 8601 の時刻 (時差つき) だけを通す</summary>
    static string? TimeOf(JsonElement v) =>
        Str(v) is { } s && ZonePattern().IsMatch(s) && double.IsFinite(Time.Parse(s)) ? s : null;

    static (string Int, bool Over)? Predicted(JsonElement v) => WolfxJson.Predicted(JsJson.Str(v));

    /// <summary>
    /// Forecast[] の地域ごとの予測震度。上限 (To) が読めない地域は除く (over なら下限 From を上限にする)。
    /// 「〜程度以上」は To が over か、値に「以上」が付いて来ると見る (形が確かめられていないため両方を受ける)
    /// </summary>
    static List<PredictedArea> PredictedAreas(List<JsonElement> list)
    {
        var out_ = new List<PredictedArea>();
        foreach (var a in list)
        {
            var name = Str(JsJson.Get(a, "Name"));
            var i = JsJson.Get(a, "Intensity");
            var from = Predicted(JsJson.Get(i, "From"));
            var toOver = Str(JsJson.Get(i, "To"))?.ToLowerInvariant() == "over";
            var to = toOver ? from : Predicted(JsJson.Get(i, "To"));
            if (name is null || to is not { } t) continue;
            var lower = from?.Int;
            out_.Add(new PredictedArea
            {
                Name = name,
                Upper = t.Int,
                Lower = lower is not null && lower != t.Int ? lower : null,
                Over = toOver || t.Over ? true : null,
            });
        }
        return out_;
    }

    [GeneratedRegex(@"^([0-9]+(?:\.[0-9]+)?)" + ForeignJs.Space + @"*km\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DepthPattern();

    /// <summary>「40km」「ごく浅い」。読めなければ null</summary>
    static double? DepthOf(JsonElement v)
    {
        var s = Str(v) is { } t ? JsJson.Nfkc(t) : null;
        if (s == "ごく浅い") return 0;
        var m = s is null ? null : DepthPattern().Match(s);
        return m is { Success: true } ? JsNumber.TryParse(m.Groups[1].Value, out var n) ? n : null : null;
    }

    /// <summary>eew チャンネルの message を読む</summary>
    public static AxisMessage ParseEew(JsonElement o)
    {
        var title = Str(JsJson.Get(o, "Title")) ?? "";
        var kind = title.Contains("警報", StringComparison.Ordinal) ? "warning" : title.Contains("予報", StringComparison.Ordinal) ? "forecast" : null;
        var eventId = Str(JsJson.Get(o, "EventID"));
        var serial = Num(JsJson.Get(o, "Serial"));
        var issuedAt = TimeOf(JsJson.Get(o, "ReportDateTime"));
        if (kind is null || eventId is null || serial is not { } sn || issuedAt is null)
            return new("unknown", Why: "緊急地震速報の形が違います (タイトル・地震識別番号・報数・発表の時刻のどれかが読めません)");
        var flag = JsJson.Get(o, "Flag");
        var h = JsJson.Get(o, "Hypocenter");
        var name = Str(JsJson.Get(h, "Name"));
        var coord = JsJson.Arr(JsJson.Get(h, "Coordinate")).ToList();
        // 並びは [経度, 緯度] (受信の例で、説明の文と並びが逆なことを確かめた)
        var lon = coord.Count > 0 ? Num(coord[0]) : null;
        var lat = coord.Count > 1 ? Num(coord[1]) : null;
        var located = lat is { } la && lon is { } lo && Math.Abs(la) <= 90 && Math.Abs(lo) <= 180;
        var depth = DepthOf(JsJson.Get(h, "Depth"));
        var magnitude = Num(JsJson.Get(o, "Magnitude"));
        // 仮定震源要素を示す項目が形に無い。気象庁は仮定震源要素を M1.0・深さ 10km の決まった値で出すので、その組を仮定震源とみなす。
        // M が 0 なのも値が無いときの値とみなす。形の文書を読めていないための仮の決め方 (本物の形と照らしたら見直す)
        var assumed = magnitude == 1 && depth == 10;
        var placeholder = assumed || magnitude == 0;
        var forecast = JsJson.Arr(JsJson.Get(o, "Forecast")).ToList();
        var cancelled = JsJson.IsTrue(JsJson.Get(flag, "is_cancel"));
        var max = Predicted(JsJson.Get(o, "Intensity"));
        var areaInts = PredictedAreas(forecast);
        var report = new EewReport
        {
            Source = "axis",
            EventId = eventId,
            Serial = (int)sn,
            IssuedAt = issuedAt,
            Kind = kind,
            Final = JsJson.IsTrue(JsJson.Get(flag, "is_final")),
            Cancelled = cancelled,
            Status = JsJson.IsTrue(JsJson.Get(flag, "is_training")) ? "training" : "normal",
            Assumed = assumed,
            OriginTime = TimeOf(JsJson.Get(o, "OriginDateTime")),
            Hypocenter = name is null ? null : new Hypocenter
            {
                Name = name,
                Lat = located ? lat : null,
                Lon = located ? lon : null,
                DepthKm = !placeholder && depth is >= 0 ? depth : null,
            },
            Magnitude = placeholder ? null : magnitude,
            WarnAreas = [],
            Areas = [.. forecast.Select(a => Str(JsJson.Get(a, "Name"))).OfType<string>()],
            WarningTelegram = kind == "warning" ? true : null,
            MaxInt = max?.Int,
            MaxIntOver = max is { Over: true } ? true : null,
            AreaInts = areaInts.Count > 0 ? areaInts : null,
        };
        return new("eew", Report: report, Key: $"{eventId}-{kind}-{JsJson.NumberText(sn)}{(cancelled ? "-cancel" : "")}");
    }

    [GeneratedRegex(@"^error(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorPattern();

    /// <summary>WebSocket の 1 通を読む。hello の前かどうかは呼ぶ側が見る</summary>
    public static AxisMessage Parse(string text)
    {
        var t = JsJson.Trim(text);
        if (t == Hello) return new("hello");
        if (t == Heartbeat) return new("heartbeat");
        if (ErrorPattern().IsMatch(t)) return new("error", Text: t.Length > 200 ? t[..200] : t);
        JsonElement o;
        try
        {
            using var doc = JsonDocument.Parse(t);
            o = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return new("unknown", Why: "JSON ではないものを受けました");
        }
        var channel = Str(JsJson.Get(o, "channel"));
        if (channel is null || o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("message", out var message))
            return new("unknown", Why: "channel と message の無いメッセージを受けました");
        if (AxisJmx.Channels.Contains(channel)) return new("jmx", Channel: channel, Message: AxisJmx.Parse(message));
        if (channel != "eew") return new("other", Channel: channel);
        return ParseEew(message);
    }

    /// <summary>読めない形のものの鍵。前の版 (Bun 版) の <c>Bun.hash(text).toString(36)</c> と同じ値で、DB に入った鍵とそろう</summary>
    public static string HashKey(string text)
    {
        var h = Wyhash.Hash(Encoding.UTF8.GetBytes(text));
        if (h == 0) return "0";
        var sb = new StringBuilder();
        while (h > 0)
        {
            var d = (int)(h % 36);
            sb.Insert(0, (char)(d < 10 ? '0' + d : 'a' + d - 10));
            h /= 36;
        }
        return sb.ToString();
    }
}
