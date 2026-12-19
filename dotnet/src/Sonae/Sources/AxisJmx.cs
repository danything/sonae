using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sonae.Sources;

/// <summary>
/// AXIS (合同会社プリオリス) の気象庁の電文のチャンネル (<c>jmx-seismology</c>・<c>jmx-volcanology</c>・<c>jmx-meteorology</c>) を、
/// 気象庁 XML に戻して、気象庁のフィードと同じ読み方 (ParseJmaXml・ParseWeatherXml) で読む (axis-jmx.ts、docs/design.md の 2.1)。
///
/// 形 (AXIS の文書と、公開されている受信の例 Kiriyashiki/WebQuake の <c>test/samples/</c> で確かめた):
/// - <c>message</c> は電文の <c>Report</c> の中身。<c>Control</c>・<c>Head</c>・<c>Body</c> と、AXIS が足す <c>uuid_</c>
/// - <c>uuid_</c> は気象庁のフィードの電文のファイル名から <c>.xml</c> を除いたもの。フィードの Atom の id と同じものを作れるので、
///   源をまたいだ重複の除去の鍵にする。UUID の形 (文書の例) のときは鍵が作れないので読まない
/// - 要素は子の名前をキーにしたオブジェクト。属性も同じ並びのキーで、名前の先頭が小文字 (<c>type</c> は <c>type_</c>)
/// - 属性のある要素の文字は <c>valueOf_</c>。属性も子も無い要素は文字列。幾つも来うる要素はいつも並び
/// - 名前空間の前置き (<c>jmx_eb:</c>) は落ちている。<c>jmx_eb:</c> の要素の名前の表で戻す
///
/// 読むのは、本物の組で確かめた種別だけ (<see cref="Codes"/>)。ほかは読まずに捨てる (気象庁のフィードから受ける)。
/// </summary>
public static partial class AxisJmx
{
    /// <summary>気象庁の電文のチャンネル</summary>
    public static readonly IReadOnlySet<string> Channels = new HashSet<string>(["jmx-seismology", "jmx-volcanology", "jmx-meteorology"]);

    /// <summary>気象庁のフィードの電文の置き場 (Atom の id とリンクの先頭)</summary>
    const string DataBase = "https://www.data.jma.go.jp/developer/xml/data/";

    /// <summary>
    /// AXIS で受けて読む種別。戻した XML を読んだ結果が気象庁の XML を読んだ結果と同じになると、本物の組で確かめたものだけ。
    /// AXIS の JSON は知らない要素を黙って落とす (VXSE62 は長周期地震動の階級・観測点などが落ちていた)。
    /// 落ちた形で先に入れると気象庁のフィードは同じ電文を取得しないので、確かめていない種別は読まない
    /// </summary>
    public static readonly IReadOnlyList<string> Codes = ["VXSE51", "VXSE52", "VXSE53", "VXSE61"];

    /// <summary><c>jmx_eb:</c> (基本要素) の要素の名前。表に無い名前は前置きなしで戻す</summary>
    static readonly HashSet<string> Eb =
    [
        "AreaClass", "Axes", "Axis", "BasePoint", "Circle", "Comparison", "Coordinate", "DateTime", "Direction", "Humidity",
        "IntensityClass", "Line", "Magnitude", "PlumeDirection", "PlumeHeightAboveCrater", "PlumeHeightAboveSeaLevel", "Polygon",
        "PossibilityRankOfWarning", "Precipitation", "Pressure", "ProbabilityOfSignificantlyAboveNormal", "Radius",
        "SignificantClimateElement", "SnowfallDepth", "Speed", "Temperature", "Text", "ThresholdOfSignificantlyAboveNormal",
        "TidalLevel", "TidalPeriod", "TsunamiHeight", "TyphoonClass", "Visibility", "WaterLevel", "WaveHeight", "WindDegree",
        "WindDirection", "WindHeightAboveSeaLevel", "WindSpeed",
    ];

    /// <summary>要素の名前に前置きを戻す。path は根 (Report) からの祖先の名前。同じ名前が両方の名前空間にあるものは形で決める</summary>
    static string ElementName(string local, List<string> path, string code)
    {
        if (!Eb.Contains(local)) return local;
        var parent = path.Count > 0 ? path[^1] : "";
        var eb = $"jmx_eb:{local}";
        return local switch
        {
            // 火山の電文の Body の地域の Coordinate は火山の名前空間。震源・台風の中心・Head の地域は jmx_eb
            "Coordinate" => code.StartsWith("VF", StringComparison.Ordinal) && path.Contains("Body") && parent == "Area" ? local : eb,
            // 震源の方向 (Hypocenter/Area/Direction) は地震の名前空間。台風の進む方向・軸の方向は jmx_eb
            "Direction" => parent == "Area" && path.Count >= 2 && path[^2] == "Hypocenter" ? local : eb,
            // jmx_eb:Text は天候の電文の SignificantClimateElement の中だけ
            "Text" => parent == "SignificantClimateElement" ? eb : local,
            // jmx_eb:DateTime は火山の火口上の風 (WindAboveCrater…) の中だけ
            "DateTime" => parent.StartsWith("WindAboveCrater", StringComparison.Ordinal) ? eb : local,
            _ => eb,
        };
    }

    /// <summary>属性か (名前の先頭が小文字)。valueOf_ は文字</summary>
    static bool IsAttr(string k) => k != "valueOf_" && k.Length > 0 && k[0] is >= 'a' and <= 'z';

    /// <summary>AXIS の JSON は Python の予約の名前と重なる type を type_ にしている (ほかの属性は名前のまま)</summary>
    static string AttrName(string k) => k == "type_" ? "type" : k;

    /// <summary>文字・数・真偽を文字に (JS の String(v))。ほかは null</summary>
    static string? Scalar(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => JsJson.StringOf(v),
        JsonValueKind.Number => JsJson.NumberText(JsJson.Number(v)),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    static string Esc(string s) => JmaXml.EscapeXml(s);

    /// <summary>1 つの要素を XML に。null・無い値は要素を出さない</summary>
    static void Element(string local, JsonElement value, List<string> path, string code, StringBuilder out_)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in value.EnumerateArray()) Element(local, v, path, code, out_);
            return;
        }
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return;
        var name = ElementName(local, path, code);
        if (Scalar(value) is { } s)
        {
            out_.Append('<').Append(name).Append('>').Append(Esc(s)).Append("</").Append(name).Append('>');
            return;
        }
        if (value.ValueKind != JsonValueKind.Object) return;
        var props = Entries(value);
        out_.Append('<').Append(name);
        foreach (var (k, v) in props)
            if (IsAttr(k) && Scalar(v) is { } a) out_.Append(' ').Append(AttrName(k)).Append("=\"").Append(Esc(a)).Append('"');
        out_.Append('>');
        if (props.Find(p => p.Key == "valueOf_") is { Key: not null } t && Scalar(t.Value) is { } text) out_.Append(Esc(text));
        List<string> inner = [.. path, local];
        foreach (var (k, v) in props)
            if (k != "valueOf_" && !IsAttr(k)) Element(k, v, inner, code, out_);
        out_.Append("</").Append(name).Append('>');
    }

    /// <summary>
    /// JS の Object.entries と同じ並び (同じ名前が 2 回あれば、値は後のもので位置は前のもの)。
    /// 数の名前を先に並べる JS の決まりは、要素の名前に数が無いので見ない
    /// </summary>
    internal static List<KeyValuePair<string, JsonElement>> Entries(JsonElement o)
    {
        var list = new List<KeyValuePair<string, JsonElement>>();
        var at = new Dictionary<string, int>();
        foreach (var p in o.EnumerateObject())
        {
            if (at.TryGetValue(p.Name, out var i)) list[i] = new(p.Name, p.Value);
            else
            {
                at[p.Name] = list.Count;
                list.Add(new(p.Name, p.Value));
            }
        }
        return list;
    }

    /// <summary>message を気象庁 XML (Report) に戻す。code は種別 (名前空間の決め方に使う)</summary>
    public static string ToXml(JsonElement message, string code)
    {
        var sb = new StringBuilder("""<?xml version="1.0" encoding="UTF-8"?><Report xmlns="http://xml.kishou.go.jp/jmaxml1/" xmlns:jmx_eb="http://xml.kishou.go.jp/jmaxml1/elementBasis1/">""");
        var props = message.ValueKind == JsonValueKind.Object ? Entries(message) : [];
        foreach (var k in new[] { "Control", "Head", "Body" })
            if (props.Find(p => p.Key == k) is { Key: not null } p) Element(k, p.Value, ["Report"], code, sb);
        sb.Append("</Report>");
        return sb.ToString();
    }

    [GeneratedRegex(@"^[0-9]{14}_[0-9]+_([A-Z]{4}[0-9]{2})_[0-9]{6}\z")]
    private static partial Regex UuidPattern();

    /// <summary>気象庁の電文のチャンネルの message を読む</summary>
    public static JmxMessage Parse(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object) return JmxMessage.Skip("気象庁の電文の形ではありません");
        var uuidValue = JsJson.Get(message, "uuid_");
        var uuid = uuidValue.ValueKind == JsonValueKind.String ? JsJson.Trim(JsJson.StringOf(uuidValue)) : "";
        // フィードの電文のファイル名 (<時刻14桁>_<番号>_<種別>_<編集官署>) と同じ形のときだけ鍵が作れる
        var m = UuidPattern().Match(uuid);
        if (!m.Success) return JmxMessage.Skip("電文の名前 (uuid_) が気象庁のフィードのファイル名の形でないので、読みません");
        var code = m.Groups[1].Value;
        var source = JmaXml.WantedCodes.Contains(code) ? "jma" : JmaWeather.WeatherCodes.Contains(code) ? "jma-weather" : null;
        if (source is null || !Codes.Contains(code))
            return JmxMessage.Skip($"{code} は AXIS では読まない種別です (気象庁のフィードから受けます)", quiet: true);
        if (JsJson.Get(message, "Head").ValueKind != JsonValueKind.Object || JsJson.Get(message, "Control").ValueKind != JsonValueKind.Object)
            return JmxMessage.Skip($"{code} に Control か Head がありません");
        return new JmxMessage("jmx", Source: source, Key: $"{DataBase}{uuid}.xml", Code: code, Xml: ToXml(message, code));
    }
}

/// <summary>
/// 気象庁の電文のチャンネルの 1 通。Type が jmx なら Source (jma / jma-weather)・Key (電文の URL)・Code・Xml がある。
/// skip は読まない電文 (Why はログに出す訳。Quiet は読まない種別と決めてあるもの)
/// </summary>
public sealed record JmxMessage(string Type, string? Source = null, string? Key = null, string? Code = null, string? Xml = null, string? Why = null, bool Quiet = false)
{
    public static JmxMessage Skip(string why, bool quiet = false) => new("skip", Why: why, Quiet: quiet);
}
