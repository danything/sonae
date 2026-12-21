using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sonae;

/// <summary>
/// WHATWG URL と JS の決まりに合わせた小さな道具。画面の TS (src/lib/view.ts など) と同じ URL・同じ鍵を組むために使う
/// (.NET の Uri や QueryHelpers は %7E を ~ に直す・重なった鍵をまとめるなど、JS と違うところがある)
/// </summary>
public static class WebUrl
{
    /// <summary><c>new URL(raw).origin</c>。http・https でなければ (と読めなければ) null</summary>
    public static string? Origin(string raw)
    {
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https") || u.Host.Length == 0)
            return null;
        var host = u.HostNameType == UriHostNameType.IPv6 ? $"[{u.IdnHost.Trim('[', ']')}]" : u.IdnHost;
        return u.IsDefaultPort ? $"{u.Scheme}://{host}" : $"{u.Scheme}://{host}:{u.Port.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// <c>new URLSearchParams(query)</c> の並び (重なった鍵もそのまま、出た順)。<c>+</c> は空白、<c>%XX</c> はバイトに戻して UTF-8 で読む
    /// (読めないバイトは U+FFFD)
    /// </summary>
    public static List<KeyValuePair<string, string>> ParseQuery(string? query)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrEmpty(query)) return list;
        if (query[0] == '?') query = query[1..];
        foreach (var part in query.Split('&'))
        {
            if (part.Length == 0) continue;
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            var name = eq < 0 ? part : part[..eq];
            var value = eq < 0 ? "" : part[(eq + 1)..];
            list.Add(new(FormDecode(name), FormDecode(value)));
        }
        return list;
    }

    static string FormDecode(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s.Replace('+', ' '));
        var outp = new List<byte>(bytes.Length);
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == '%' && i + 2 < bytes.Length && Uri.IsHexDigit((char)bytes[i + 1]) && Uri.IsHexDigit((char)bytes[i + 2]))
            {
                outp.Add((byte)Convert.ToInt32(Encoding.ASCII.GetString(bytes, i + 1, 2), 16));
                i += 2;
            }
            else outp.Add(bytes[i]);
        }
        return Encoding.UTF8.GetString([.. outp]);
    }

    /// <summary><c>URLSearchParams#toString</c> の 1 つの値 (空白は <c>+</c>、<c>*-._</c> と英数のほかは %XX)</summary>
    public static string FormEncode(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            if (b == ' ') sb.Append('+');
            else if (b is (byte)'*' or (byte)'-' or (byte)'.' or (byte)'_' || char.IsAsciiLetterOrDigit((char)b)) sb.Append((char)b);
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>WHATWG の URL が http(s) の問い合わせで逃がす文字 (制御文字・空白・<c>"#&lt;&gt;'</c>・ASCII の外) を %XX に</summary>
    public static string SpecialQuery(string s)
    {
        static bool Escape(char c) => c <= ' ' || c >= '\x7f' || c is '"' or '#' or '<' or '>' or '\'';
        if (!s.Any(Escape)) return s;
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (!Escape(c)) { sb.Append(c); continue; }
            var n = char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
            foreach (var b in Encoding.UTF8.GetBytes(s.Substring(i, n))) sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            i += n - 1;
        }
        return sb.ToString();
    }

    /// <summary>JS の <c>encodeURIComponent</c> (英数と <c>-_.!~*'()</c> のほかは UTF-8 の %XX)</summary>
    public static string EncodeUriComponent(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            if (char.IsAsciiLetterOrDigit((char)b) || b is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'!' or (byte)'~' or (byte)'*' or (byte)'\'' or (byte)'(' or (byte)')')
                sb.Append((char)b);
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>JS の <c>decodeURIComponent</c>。読めない % の並びや UTF-8 でないバイトなら null (JS は URIError)</summary>
    public static string? DecodeUriComponent(string s)
    {
        if (!s.Contains('%', StringComparison.Ordinal)) return s;
        var bytes = new List<byte>();
        var sb = new StringBuilder();
        var strict = new UTF8Encoding(false, true);
        void Flush()
        {
            if (bytes.Count == 0) return;
            sb.Append(strict.GetString([.. bytes]));
            bytes.Clear();
        }
        try
        {
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] != '%')
                {
                    Flush();
                    sb.Append(s[i]);
                    continue;
                }
                if (i + 2 >= s.Length || !Uri.IsHexDigit(s[i + 1]) || !Uri.IsHexDigit(s[i + 2])) return null;
                bytes.Add((byte)Convert.ToInt32(s.Substring(i + 1, 2), 16));
                i += 2;
            }
            Flush();
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        return sb.ToString();
    }
}

/// <summary>JS の数の読み方 (<c>Number(string)</c>) と書き方 (<c>String(number)</c>)</summary>
public static partial class JsNumber
{
    public static bool TryParse(string raw, out double value)
    {
        var s = raw.Trim(' ', '\t', '\n', '\v', '\f', '\r', '\u00a0', '\ufeff', '\u2028', '\u2029');
        value = 0;
        if (s.Length == 0) return true;
        switch (s)
        {
            case "Infinity" or "+Infinity": value = double.PositiveInfinity; return true;
            case "-Infinity": value = double.NegativeInfinity; return true;
        }
        var radix = s.Length > 2 && s[0] == '0' ? char.ToLowerInvariant(s[1]) switch { 'x' => 16, 'o' => 8, 'b' => 2, _ => 0 } : 0;
        if (radix > 0)
        {
            double v = 0;
            foreach (var ch in s[2..])
            {
                var d = char.IsAsciiDigit(ch) ? ch - '0' : char.IsAsciiLetter(ch) ? char.ToLowerInvariant(ch) - 'a' + 10 : 99;
                if (d >= radix) { value = double.NaN; return false; }
                v = v * radix + d;
            }
            value = v;
            return true;
        }
        if (!DecimalPattern().IsMatch(s)) { value = double.NaN; return false; }
        value = double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        return true;
    }

    [GeneratedRegex(@"^[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z")]
    private static partial Regex DecimalPattern();

    /// <summary>JS の <c>String(number)</c> (1e21 以上と 1e-7 未満は指数の形)</summary>
    public static string Text(double x)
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
}
