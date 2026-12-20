using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sonae.Sources;

/// <summary>
/// 型の決まっていない JSON を TS の読み手と同じに読む道具 (p2p-json.ts・wolfx-json.ts の obj・arr・str・num)。
/// 無い値は <c>default(JsonElement)</c> (ValueKind が Undefined) で表す
/// </summary>
internal static class JsJson
{
    /// <summary><c>obj(o)[key]</c>。o がオブジェクトでなければ無い値</summary>
    public static JsonElement Get(JsonElement o, string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) ? v : default;

    /// <summary><c>arr(v)</c>。並びでなければ空</summary>
    public static IEnumerable<JsonElement> Arr(JsonElement v) =>
        v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    /// <summary><c>str(v)</c>。空でない文字だけ</summary>
    public static string? Str(JsonElement v) =>
        v.ValueKind == JsonValueKind.String && StringOf(v) is { Length: > 0 } s ? s : null;

    /// <summary>文字ならそのまま (空も)。<c>typeof v === "string"</c></summary>
    public static string? Text(JsonElement v) => v.ValueKind == JsonValueKind.String ? StringOf(v) : null;

    /// <summary><c>num(v)</c>。有限の数だけ</summary>
    public static double? Num(JsonElement v) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    /// <summary><c>v === true</c></summary>
    public static bool IsTrue(JsonElement v) => v.ValueKind == JsonValueKind.True;

    /// <summary>JS の <c>Number(v)</c></summary>
    public static double Number(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number => v.TryGetDouble(out var d) ? d : double.PositiveInfinity,
        JsonValueKind.String => JsNumber.TryParse(StringOf(v), out var s) ? s : double.NaN,
        JsonValueKind.True => 1,
        JsonValueKind.False or JsonValueKind.Null => 0,
        // [] は 0、[x] は x を文字にして読む。ほかは NaN
        JsonValueKind.Array => v.GetArrayLength() switch
        {
            0 => 0,
            1 => v[0].ValueKind is JsonValueKind.Number or JsonValueKind.String or JsonValueKind.Array ? Number(v[0]) : v[0].ValueKind == JsonValueKind.Null ? 0 : double.NaN,
            _ => double.NaN,
        },
        _ => double.NaN,
    };

    /// <summary>JS の空白 (<c>String.prototype.trim</c> が外すもの)</summary>
    public static bool IsJsSpace(char c) => c is '\t' or '\n' or '\v' or '\f' or '\r' or ' ' or '\u00a0' or '\u1680'
        or (>= '\u2000' and <= '\u200a') or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';

    /// <summary>JS の <c>trim()</c></summary>
    public static string Trim(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsJsSpace(s[a])) a++;
        while (b > a && IsJsSpace(s[b - 1])) b--;
        return s[a..b];
    }

    /// <summary>JS の <c>normalize("NFKC").trim()</c></summary>
    public static string NfkcTrim(string s) => Trim(Nfkc(s));

    /// <summary>
    /// JS の <c>normalize("NFKC")</c>。ICU の無い InvariantGlobalization では Normalize が ASCII の外を変えないので、
    /// 情報源の数・震度・深さに出る互換の文字 (全角の英数字と記号・全角と半角の空白・半角の長音・㎞) は自分で畳む
    /// </summary>
    public static string Nfkc(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is >= '\uff01' and <= '\uff5e') sb.Append((char)(c - 0xfee0));
            else if (c is '\u3000' or '\u00a0' or (>= '\u2000' and <= '\u200a') or '\u202f' or '\u205f') sb.Append(' ');
            else if (c == '\uff70') sb.Append('\u30fc');
            else if (c == '\u339e') sb.Append("km");
            else sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormKC);
    }

    /// <summary>JSON の文字の値。対でないサロゲート (\ud800 など) も JS と同じに読む (GetString は投げる)</summary>
    public static string StringOf(JsonElement v)
    {
        try
        {
            return v.GetString()!;
        }
        catch (InvalidOperationException)
        {
            var raw = v.GetRawText();
            var sb = new StringBuilder(raw.Length);
            for (var i = 1; i < raw.Length - 1; i++)
            {
                var c = raw[i];
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                var e = raw[++i];
                switch (e)
                {
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        sb.Append((char)Convert.ToUInt16(raw.Substring(i + 1, 4), 16));
                        i += 4;
                        break;
                    default: sb.Append(e); break;
                }
            }
            return sb.ToString();
        }
    }

    /// <summary>JS の <c>JSON.stringify(v)</c> (受けたものをそのまま書き直す。無い値は "null")</summary>
    public static string Stringify(JsonElement v)
    {
        var sb = new StringBuilder();
        Write(sb, v);
        return sb.ToString();
    }

    public static void Write(StringBuilder sb, JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.Object:
                {
                    // JS のオブジェクトは配列の添字の形の鍵を先に (小さい順に)、ほかは入った順に並べる。同じ鍵は後の値で、置き場は最初の所
                    var keys = new List<string>();
                    var values = new Dictionary<string, JsonElement>();
                    foreach (var p in v.EnumerateObject())
                    {
                        if (!values.ContainsKey(p.Name)) keys.Add(p.Name);
                        values[p.Name] = p.Value;
                    }
                    var ordered = keys.Where(IsIndex).OrderBy(k => uint.Parse(k, CultureInfo.InvariantCulture)).Concat(keys.Where(k => !IsIndex(k)));
                    sb.Append('{');
                    var first = true;
                    foreach (var k in ordered)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteString(sb, k);
                        sb.Append(':');
                        Write(sb, values[k]);
                    }
                    sb.Append('}');
                    break;
                }
            case JsonValueKind.Array:
                {
                    sb.Append('[');
                    var first = true;
                    foreach (var x in v.EnumerateArray())
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        Write(sb, x);
                    }
                    sb.Append(']');
                    break;
                }
            case JsonValueKind.String:
                WriteString(sb, StringOf(v));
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

    /// <summary>
    /// JS の <c>Object.entries</c> (配列の添字の形の鍵を先に小さい順、ほかは入った順。同じ鍵は後の値で、置き場は最初の所)。
    /// 並びなら添字を鍵にする。オブジェクトでも並びでもなければ空
    /// </summary>
    public static List<KeyValuePair<string, JsonElement>> Entries(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Array)
            return [.. v.EnumerateArray().Select((x, i) => new KeyValuePair<string, JsonElement>(i.ToString(CultureInfo.InvariantCulture), x))];
        if (v.ValueKind != JsonValueKind.Object) return [];
        var keys = new List<string>();
        var values = new Dictionary<string, JsonElement>();
        foreach (var p in v.EnumerateObject())
        {
            if (!values.ContainsKey(p.Name)) keys.Add(p.Name);
            values[p.Name] = p.Value;
        }
        return [.. keys.Where(IsIndex).OrderBy(k => uint.Parse(k, CultureInfo.InvariantCulture)).Concat(keys.Where(k => !IsIndex(k)))
            .Select(k => new KeyValuePair<string, JsonElement>(k, values[k]))];
    }

    /// <summary>配列の添字の形の鍵 (0〜2^32-2 の 10 進、先頭の 0 なし)</summary>
    static bool IsIndex(string k) =>
        k.Length is > 0 and <= 10 && k.All(char.IsAsciiDigit) && (k == "0" || k[0] != '0') && ulong.Parse(k, CultureInfo.InvariantCulture) < uint.MaxValue;

    /// <summary>JSON.stringify の文字の書き方 (逃がすのは " と \ と制御文字と対でないサロゲートだけ)</summary>
    public static void WriteString(StringBuilder sb, string s)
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
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) sb.Append(c).Append(s[++i]);
                    else if (char.IsSurrogate(c)) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    /// <summary>JS の <c>String(number)</c> (Number::toString。1e21 以上と 1e-7 以下は指数の形)</summary>
    public static string NumberText(double v)
    {
        if (double.IsNaN(v)) return "NaN";
        if (double.IsInfinity(v)) return v > 0 ? "Infinity" : "-Infinity";
        if (v == 0) return "0";
        var sign = v < 0 ? "-" : "";
        // 一番短い往復できる桁と、小数点の位置 n (値 = 0.digits × 10^n)
        var shortest = Math.Abs(v).ToString("R", CultureInfo.InvariantCulture);
        string mant;
        var exp = 0;
        var e = shortest.IndexOfAny(['E', 'e']);
        if (e >= 0)
        {
            mant = shortest[..e];
            exp = int.Parse(shortest[(e + 1)..], CultureInfo.InvariantCulture);
        }
        else mant = shortest;
        var dot = mant.IndexOf('.');
        var intPart = dot >= 0 ? mant[..dot] : mant;
        var frac = dot >= 0 ? mant[(dot + 1)..] : "";
        var digits = (intPart + frac).TrimStart('0');
        var lead = (intPart + frac).Length - digits.Length;
        var n = intPart.Length - lead + exp;
        digits = digits.TrimEnd('0');
        var k = digits.Length;
        string body;
        if (k <= n && n <= 21) body = digits + new string('0', n - k);
        else if (0 < n && n <= 21) body = digits[..n] + "." + digits[n..];
        else if (-6 < n && n <= 0) body = "0." + new string('0', -n) + digits;
        else
        {
            var x = n - 1;
            var es = x < 0 ? "-" : "+";
            body = (k == 1 ? digits : digits[..1] + "." + digits[1..]) + "e" + es + Math.Abs(x).ToString(CultureInfo.InvariantCulture);
        }
        return sign + body;
    }
}

/// <summary>
/// Bun.hash (Zig の std.hash.Wyhash、種は 0) の 64 ビットの値。Bun 版と同じ鍵を作るため
/// (Wolfx の地震情報の一覧・津波の鍵。store の raw_messages に残っている鍵と揃える)
/// </summary>
internal static class Wyhash
{
    static readonly ulong[] Secret = [0xa0761d6478bd642f, 0xe7037ed1a0b428db, 0x8ebc6af09c88c6e3, 0x589965cc75374cc3];

    static ulong Read8(ReadOnlySpan<byte> s) => System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(s);
    static ulong Read4(ReadOnlySpan<byte> s) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(s);

    static void Mum(ref ulong a, ref ulong b)
    {
        var hi = Math.BigMul(a, b, out var lo);
        a = lo;
        b = hi;
    }

    static ulong Mix(ulong a, ulong b)
    {
        Mum(ref a, ref b);
        return a ^ b;
    }

    public static ulong Hash(ReadOnlySpan<byte> input, ulong seed = 0)
    {
        var s0 = seed ^ Mix(seed ^ Secret[0], Secret[1]);
        ulong s1 = s0, s2 = s0;
        ulong a, b;
        if (input.Length <= 16)
        {
            if (input.Length >= 4)
            {
                var end = input.Length - 4;
                var quarter = (input.Length >> 3) << 2;
                a = (Read4(input) << 32) | Read4(input[quarter..]);
                b = (Read4(input[end..]) << 32) | Read4(input[(end - quarter)..]);
            }
            else if (input.Length > 0)
            {
                a = ((ulong)input[0] << 16) | ((ulong)input[input.Length >> 1] << 8) | input[^1];
                b = 0;
            }
            else
            {
                a = 0;
                b = 0;
            }
        }
        else
        {
            var i = 0;
            if (input.Length >= 48)
            {
                for (; i + 48 < input.Length; i += 48)
                {
                    var r = input[i..];
                    s0 = Mix(Read8(r) ^ Secret[1], Read8(r[8..]) ^ s0);
                    s1 = Mix(Read8(r[16..]) ^ Secret[2], Read8(r[24..]) ^ s1);
                    s2 = Mix(Read8(r[32..]) ^ Secret[3], Read8(r[40..]) ^ s2);
                }
                s0 ^= s1 ^ s2;
            }
            var rest = input[i..];
            for (var j = 0; j + 16 < rest.Length; j += 16)
                s0 = Mix(Read8(rest[j..]) ^ Secret[1], Read8(rest[(j + 8)..]) ^ s0);
            a = Read8(input[^16..]);
            b = Read8(input[^8..]);
        }
        a ^= Secret[1];
        b ^= s0;
        Mum(ref a, ref b);
        return Mix(a ^ Secret[0] ^ (ulong)input.Length, b ^ Secret[1]);
    }

    /// <summary><c>Bun.hash(text).toString(16)</c></summary>
    public static string Hex(string text) => Hash(Encoding.UTF8.GetBytes(text)).ToString("x", CultureInfo.InvariantCulture);
}
