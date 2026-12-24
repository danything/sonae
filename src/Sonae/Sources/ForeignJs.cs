using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sonae.Sources;

/// <summary>
/// JSON の情報源の読み手で、JS と同じ読み方・書き方をする道具 (海外の地震・津波。前の版 (Bun 版) と同じ鍵と字を作る)。
/// 数の文字 (String(number)・toFixed)・Math.round・Number(string)・trim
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
    public static double ToNumber(string s) => JsNumber.TryParse(Trim(s), out var n) ? n : double.NaN;

    /// <summary>JS の <c>Number.prototype.toFixed</c></summary>
    public static string ToFixed(double x, int digits)
    {
        if (!double.IsFinite(x) || Math.Abs(x) >= 1e21) return JsNumber.Text(x);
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
}
