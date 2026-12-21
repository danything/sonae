using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sonae.Sources;

/// <summary>
/// JSON の情報源の読み手で、JS と同じ読み方・書き方をする道具 (海外の地震・津波。前の版 (Bun 版) と同じ鍵と字を作る)。
/// 数の文字 (String(number)・toFixed)・Math.round・Number(string)・trim・JSON.stringify
/// </summary>
internal static partial class ForeignJs
{
    /// <summary>JS の正規表現の <c>\s</c> と trim の空白 (.NET の <c>\s</c> と違い U+0085 を含まず U+FEFF を含む)</summary>
    public const string Space = @"[\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]";

    public static bool IsSpace(char c) => c is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00a0' or '\u1680' or (>= '\u2000' and <= '\u200a')
        or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';

    /// <summary>JS の <c>String.prototype.trim</c></summary>
    public static string Trim(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsSpace(s[a])) a++;
        while (b > a && IsSpace(s[b - 1])) b--;
        return s[a..b];
    }

    /// <summary>JSON を読む。読めなければ例外 (<c>JSON Parse error: …</c>)</summary>
    public static JsonElement ParseJson(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException e)
        {
            throw new FormatException($"JSON Parse error: {e.Message}", e);
        }
    }

    /// <summary>JS の <c>o.name</c>。o がオブジェクトでないか名前が無ければ null (undefined)。JSON の null は Null の値で返す</summary>
    public static JsonElement? Get(JsonElement? o, string name) =>
        o is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty(name, out var p) ? p : null;

    /// <summary>有限の数だけ</summary>
    public static double? Num(JsonElement? v) =>
        v is { ValueKind: JsonValueKind.Number } n && n.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    /// <summary>有限の数か、数として読める空でない文字 (JS の <c>Number(v)</c>)</summary>
    public static double? NumOrText(JsonElement? v)
    {
        if (Num(v) is { } d) return d;
        if (Str(v) is { } t && Trim(t) != "")
        {
            var n = ToNumber(t);
            return double.IsFinite(n) ? n : null;
        }
        return null;
    }

    /// <summary>文字ならそのまま</summary>
    public static string? Str(JsonElement? v) => v is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    /// <summary>空でない文字を trim して</summary>
    public static string? StrTrim(JsonElement? v) => Str(v) is { } s && Trim(s) is { Length: > 0 } t ? t : null;

    /// <summary>JS の <c>Number(string)</c>。読めなければ NaN</summary>
    public static double ToNumber(string s)
    {
        var t = Trim(s);
        if (t == "") return 0;
        if (t.Length > 2 && t[0] == '0' && t[1] is 'x' or 'X' or 'o' or 'O' or 'b' or 'B')
        {
            var radix = t[1] is 'x' or 'X' ? 16 : t[1] is 'o' or 'O' ? 8 : 2;
            double r = 0;
            foreach (var c in t.AsSpan(2))
            {
                var d = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'z' ? c - 'a' + 10 : c is >= 'A' and <= 'Z' ? c - 'A' + 10 : 99;
                if (d >= radix) return double.NaN;
                r = r * radix + d;
            }
            return r;
        }
        if (!DecimalPattern().IsMatch(t)) return double.NaN;
        if (t.TrimStart('+', '-') == "Infinity") return t[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
        return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^[+-]?(?:Infinity|(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?)\z")]
    private static partial Regex DecimalPattern();

    /// <summary>JS の <c>String(number)</c></summary>
    public static string NumberText(double x)
    {
        if (x == 0) return "0";
        if (double.IsNaN(x)) return "NaN";
        if (double.IsInfinity(x)) return x > 0 ? "Infinity" : "-Infinity";
        var sign = x < 0 ? "-" : "";
        // 最短で戻る桁 (R) から、桁の並びと小数点の位置を取り出し、JS の決まりで書き直す
        var r = Math.Abs(x).ToString("R", CultureInfo.InvariantCulture);
        var e = 0;
        var at = r.IndexOfAny(['E', 'e']);
        if (at >= 0)
        {
            e = int.Parse(r[(at + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            r = r[..at];
        }
        var dot = r.IndexOf('.');
        var digits = dot >= 0 ? r.Remove(dot, 1) : r;
        var n = (dot >= 0 ? dot : r.Length) + e;
        var trimmed = digits.TrimStart('0');
        n -= digits.Length - trimmed.Length;
        digits = trimmed.TrimEnd('0');
        var k = digits.Length;
        string s;
        if (k <= n && n <= 21) s = digits + new string('0', n - k);
        else if (0 < n && n <= 21) s = $"{digits[..n]}.{digits[n..]}";
        else if (-6 < n && n <= 0) s = $"0.{new string('0', -n)}{digits}";
        else
        {
            var exp = n - 1;
            var es = exp < 0 ? $"-{-exp}" : $"+{exp}";
            s = k == 1 ? $"{digits}e{es}" : $"{digits[0]}.{digits[1..]}e{es}";
        }
        return sign + s;
    }

    /// <summary>JS の <c>Number.prototype.toFixed</c></summary>
    public static string ToFixed(double x, int digits)
    {
        if (!double.IsFinite(x) || Math.Abs(x) >= 1e21) return NumberText(x);
        // .NET の F は丁度半分を偶数へ丸める。JS は大きい方へ丸めるので、正確な 10 進の展開から自分で丸める
        var exact = Math.Abs(x).ToString("F1100", CultureInfo.InvariantCulture);
        var dot = exact.IndexOf('.');
        var kept = (exact[..dot] + exact.Substring(dot + 1, digits)).ToCharArray();
        if (exact[dot + 1 + digits] >= '5')
        {
            var i = kept.Length - 1;
            for (; i >= 0 && kept[i] == '9'; i--) kept[i] = '0';
            if (i >= 0) kept[i]++;
            else kept = ['1', .. kept];
        }
        var s = new string(kept);
        var whole = s[..(s.Length - digits)];
        // -0 には符号を付けない (JS と同じ)。負の数は丸めて 0 になっても付ける
        return (x < 0 ? "-" : "") + (digits == 0 ? whole : $"{whole}.{s[^digits..]}");
    }

    /// <summary>JS の <c>Math.round</c> (半分は大きい方へ)。-0 は 0 にする (JSON では同じ)</summary>
    public static double Round(double x)
    {
        if (!double.IsFinite(x)) return x;
        var f = Math.Floor(x);
        var r = x - f >= 0.5 ? f + 1 : f;
        return r == 0 ? 0 : r;
    }

    /// <summary>JS の <c>new Date(ms).toISOString()</c> (ミリ秒の端は切り捨て)</summary>
    public static string Iso(double ms) => Time.Iso((long)Math.Truncate(ms));

    /// <summary>JS の <c>JSON.stringify</c> (読んだ JSON を詰めて書き直す。原文として残す)</summary>
    public static string Stringify(JsonElement v)
    {
        var sb = new StringBuilder();
        Write(sb, v);
        return sb.ToString();
    }

    static void Write(StringBuilder sb, JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.Object:
                {
                    // 同じ名前は後の値を先の位置に。配列の添字の形の名前は先に小さい順 (JS のオブジェクトの並び)
                    var props = new List<(string Key, JsonElement Value)>();
                    var index = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var p in v.EnumerateObject())
                    {
                        if (index.TryGetValue(p.Name, out var i)) props[i] = (p.Name, p.Value);
                        else
                        {
                            index[p.Name] = props.Count;
                            props.Add((p.Name, p.Value));
                        }
                    }
                    var ordered = props.Where(p => ArrayIndex(p.Key) is not null).OrderBy(p => ArrayIndex(p.Key))
                        .Concat(props.Where(p => ArrayIndex(p.Key) is null));
                    sb.Append('{');
                    var first = true;
                    foreach (var (k, val) in ordered)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteString(sb, k);
                        sb.Append(':');
                        Write(sb, val);
                    }
                    sb.Append('}');
                    break;
                }
            case JsonValueKind.Array:
                {
                    sb.Append('[');
                    var first = true;
                    foreach (var item in v.EnumerateArray())
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        Write(sb, item);
                    }
                    sb.Append(']');
                    break;
                }
            case JsonValueKind.String:
                WriteString(sb, v.GetString() ?? "");
                break;
            case JsonValueKind.Number:
                sb.Append(v.TryGetDouble(out var d) && double.IsFinite(d) ? NumberText(d) : "null");
                break;
            case JsonValueKind.True:
                sb.Append("true");
                break;
            case JsonValueKind.False:
                sb.Append("false");
                break;
            default:
                sb.Append("null");
                break;
        }
    }

    static uint? ArrayIndex(string k)
    {
        if (k.Length is 0 or > 10 || (k.Length > 1 && k[0] == '0')) return null;
        foreach (var c in k)
            if (c is < '0' or > '9') return null;
        var n = ulong.Parse(k, CultureInfo.InvariantCulture);
        return n < uint.MaxValue ? (uint)n : null;
    }

    static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        sb.Append(c).Append(s[i + 1]);
                        i++;
                    }
                    else if (c < 0x20 || char.IsSurrogate(c)) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}
