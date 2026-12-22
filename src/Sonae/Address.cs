using System.Globalization;
using System.Text.RegularExpressions;

namespace Sonae;

/// <summary>
/// IP アドレスとネットワーク (CIDR) の小さな道具 (<see cref="Trust"/> が使う)。
/// .NET の IPAddress.Parse は 0 で始まる段 (<c>010.0.0.1</c>) を 8 進で読み、短い IPv4 (<c>10.1</c>) も読むので使わず、10 進の 4 つの段の形だけを読む
/// </summary>
public static partial class Address
{
    readonly record struct Parsed(bool V4, UInt128 Value);

    /// <summary>アドレスを正規の形式にそろえる。読めなければ null。IPv4 を写した IPv6 は IPv4 に戻す</summary>
    public static string? Normalize(string address)
    {
        var p = Parse(address);
        if (p is not { } v) return null;
        return v.V4 ? FormatV4(v.Value) : FormatV6(v.Value);
    }

    /// <summary>インターネットに出ないアドレス</summary>
    public static readonly string[] Private =
        ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "::1/128", "fc00::/7", "fe80::/10"];

    /// <summary>1 軒の単位にまとめる。IPv6 は /64、IPv4 はそのまま</summary>
    public static string Site(string address) => Parse(address) is { V4: false, Value: var v } ? FormatV6(v >> 64 << 64) : address;

    /// <summary>アドレスがそのネットワーク (CIDR かアドレスそのまま) の中か。IPv4 と IPv6 は互いに当たらない</summary>
    public static bool InNetwork(string address, string entry)
    {
        var target = Parse(address.Trim());
        var network = ParseEntry(entry);
        if (target is not { } t || network is not { } n || t.V4 != n.Net.V4) return false;
        var shift = (t.V4 ? 32 : 128) - n.Length;
        return shift >= 128 || (t.Value >> shift) == (n.Net.Value >> shift);
    }

    /// <summary>読めない項目 (書き損じ。起動時に知らせる)</summary>
    public static IEnumerable<string> Unreadable(IEnumerable<string> entries) => entries.Where(e => ParseEntry(e) is null);

    /// <summary>カンマ区切りの並びを項目に分ける</summary>
    public static string[] Networks(string list) =>
        [.. list.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0)];

    public static bool InAny(string address, IReadOnlyList<string> entries) => entries.Any(e => InNetwork(address, e));

    /// <summary>
    /// 本当の接続元を決める。直の相手が前段 (proxies) のときだけ X-Forwarded-For を右から読み、前段でない最初のアドレスを使う。
    /// 読めない項目に当たったらそこで止める。相手が読めなければ空文字
    /// </summary>
    public static string ResolveClient(string peer, string? forwardedFor, IReadOnlyList<string> proxies)
    {
        var client = Normalize(peer) ?? "";
        if (client.Length == 0 || !InAny(client, proxies) || string.IsNullOrEmpty(forwardedFor)) return client;
        var hops = forwardedFor.Split(',').Select(s => s.Trim()).ToArray();
        for (var i = hops.Length - 1; i >= 0; i--)
        {
            var hop = Normalize(hops[i]);
            if (hop is null) break;
            client = hop;
            if (!InAny(hop, proxies)) break;
        }
        return client;
    }

    static (Parsed Net, int Length)? ParseEntry(string entry)
    {
        var parts = entry.Trim().Split('/');
        if (parts.Length > 2) return null;
        if (Parse(parts[0]) is not { } b) return null;
        var width = b.V4 ? 32 : 128;
        if (parts.Length == 1) return (b, width);
        if (!BitsPattern().IsMatch(parts[1])) return null;
        var length = int.Parse(parts[1], CultureInfo.InvariantCulture);
        return length > width ? null : (b, length);
    }

    static Parsed? Parse(string raw)
    {
        if (ParseV4(raw) is { } v4) return new Parsed(true, v4);
        if (ParseV6(raw) is not { } v6) return null;
        // ::ffff:0:0/96 は IPv4 を写したもの
        if (v6 >> 32 == 0xffff) return new Parsed(true, v6 & 0xffffffff);
        return new Parsed(false, v6);
    }

    static UInt128? ParseV4(string raw)
    {
        var parts = raw.Split('.');
        if (parts.Length != 4) return null;
        UInt128 v = 0;
        foreach (var part in parts)
        {
            if (!OctetPattern().IsMatch(part)) return null;
            var b = int.Parse(part, CultureInfo.InvariantCulture);
            if (b > 255) return null;
            v = (v << 8) | (uint)b;
        }
        return v;
    }

    static UInt128? ParseV6(string raw)
    {
        if (!raw.Contains(':', StringComparison.Ordinal)) return null;
        var text = raw.ToLowerInvariant();
        // 末尾が IPv4 の書き方 (::ffff:10.0.0.1) なら 16bit 2 つに直す
        var tail = V4TailPattern().Match(text);
        if (tail.Success)
        {
            if (ParseV4(tail.Groups[2].Value) is not { } v4) return null;
            text = $"{tail.Groups[1].Value}{(ulong)(v4 >> 16):x}:{(ulong)(v4 & 0xffff):x}";
        }
        var halves = text.Split("::");
        if (halves.Length > 2) return null;
        static string[] Groups(string part) => part.Length > 0 ? part.Split(':') : [];
        var head = Groups(halves[0]);
        string[] all;
        if (halves.Length == 2)
        {
            var rest = Groups(halves[1]);
            var missing = 8 - head.Length - rest.Length;
            if (missing < 1) return null;
            all = [.. head, .. Enumerable.Repeat("0", missing), .. rest];
        }
        else all = head;
        if (all.Length != 8) return null;
        UInt128 v = 0;
        foreach (var g in all)
        {
            if (!HexGroupPattern().IsMatch(g)) return null;
            v = (v << 16) | uint.Parse(g, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        return v;
    }

    static string FormatV4(UInt128 v) =>
        string.Join('.', new[] { 24, 16, 8, 0 }.Select(s => ((ulong)(v >> s) & 0xff).ToString(CultureInfo.InvariantCulture)));

    static string FormatV6(UInt128 v)
    {
        var groups = new string[8];
        for (var i = 0; i < 8; i++)
            groups[i] = ((ulong)(v >> (112 - i * 16)) & 0xffff).ToString("x", CultureInfo.InvariantCulture);
        return string.Join(':', groups);
    }

    [GeneratedRegex(@"^[0-9]{1,3}\z")]
    private static partial Regex BitsPattern();

    [GeneratedRegex(@"^[0-9]{1,3}\z")]
    private static partial Regex OctetPattern();

    [GeneratedRegex(@"^(.*:)([0-9]{1,3}(?:\.[0-9]{1,3}){3})\z")]
    private static partial Regex V4TailPattern();

    [GeneratedRegex(@"^[0-9a-f]{1,4}\z")]
    private static partial Regex HexGroupPattern();
}
