using System.Text.RegularExpressions;

namespace Sonae;

/// <summary>
/// 信頼するネットワークの設定 (<c>TRUSTED_NETWORKS</c>・<c>TRUSTED_PROXIES</c>・<c>ALLOWED_HOSTS</c>・<c>HOST_HEADER</c>・<c>ADDRESS_HEADER</c>)。
/// 決まりは src/lib/server/trust.ts と同じ (docs/design.md の 2.6)
/// </summary>
public sealed record TrustConfig(string[] Networks, string[] Proxies, string[] AllowedHosts, string HostHeader, string AddressHeader)
{
    public static TrustConfig From(Func<string, string?> env) => new(
        Address.Networks(env("TRUSTED_NETWORKS") ?? ""),
        Address.Networks(env("TRUSTED_PROXIES") ?? ""),
        [.. Address.Networks(env("ALLOWED_HOSTS") ?? "")
            .Select(x => x.ToLowerInvariant().TrimEnd1('.'))
            .Where(x => x.Length > 0 && x != ".")],
        (env("HOST_HEADER") ?? "").Trim().ToLowerInvariant(),
        (env("ADDRESS_HEADER") ?? "").Trim());

    /// <summary>信頼するネットワークを使うか (書いてあり、ADDRESS_HEADER を設定していない)</summary>
    public bool Enabled => Networks.Length > 0 && AddressHeader.Length == 0;
}

/// <summary>信頼するネットワークの判定の結果。Ok でなければ Reason は network か host</summary>
public sealed record TrustResult(bool Ok, string Address, string? Reason = null, string? Host = null);

public static partial class Trust
{
    /// <summary>信頼するネットワークから来た人 (全員で 1 人)</summary>
    public const string TrustedSubject = "trusted-network";
    public const string TrustedName = "家のネットワーク";

    static readonly string[] LocalSuffixes = [".localhost", ".local", ".lan", ".home.arpa", ".internal"];

    /// <summary>起動のときに出す注意 (書き損じと、閉じた理由)</summary>
    public static IEnumerable<string> Warnings(TrustConfig c)
    {
        foreach (var e in Address.Unreadable(c.Networks)) yield return $"TRUSTED_NETWORKS の「{e}」は読めないので無視します";
        foreach (var e in Address.Unreadable(c.Proxies)) yield return $"TRUSTED_PROXIES の「{e}」は読めないので無視します";
        if (c.Networks.Length > 0 && c.AddressHeader.Length > 0)
            yield return $"ADDRESS_HEADER ({c.AddressHeader}) を設定しているので、TRUSTED_NETWORKS は使いません (接続元を誰でも名乗れるため)。前段の後ろなら、ADDRESS_HEADER を消して TRUSTED_PROXIES に前段のアドレスを書いてください";
    }

    /// <summary>ポートと [] を外し、小文字にして、最後のドットを落とす。空なら null</summary>
    static string? BareName(string host)
    {
        var name = host.Trim().ToLowerInvariant();
        if (name.StartsWith('['))
        {
            var end = name.IndexOf(']', StringComparison.Ordinal);
            return end > 1 ? name[1..end] : null;
        }
        var colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0) name = name[..colon];
        name = name.TrimEnd1('.');
        return name.Length == 0 ? null : name;
    }

    /// <summary>ログインなしで開いてよい名前か (Host の値。ポート付きでよい)。読めない形式なら通さない</summary>
    public static bool KnownHost(string host, IReadOnlyList<string> allowed)
    {
        if (BareName(host) is not { } name) return false;
        if (Address.Normalize(name) is not null) return true;
        if (!NamePattern().IsMatch(name)) return false;
        if (name == "localhost" || !name.Contains('.', StringComparison.Ordinal)) return true;
        if (LocalSuffixes.Any(s => name.Length > s.Length && name.EndsWith(s, StringComparison.Ordinal))) return true;
        return allowed.Any(entry => entry.StartsWith('.')
            ? name == entry[1..] || name.EndsWith(entry, StringComparison.Ordinal)
            : name == entry);
    }

    /// <summary>
    /// 信頼するネットワークの中から、ログインなしで開いてよい名前で来たか。名前は Host と、HOST_HEADER を設定していればそのヘッダも見る
    /// </summary>
    public static TrustResult Check(string peer, Func<string, string?> header, TrustConfig c)
    {
        var address = Address.ResolveClient(peer, header("x-forwarded-for"), c.Proxies);
        if (!c.Enabled || !Address.InAny(address, c.Networks)) return new(false, address, "network");
        var names = new List<string?> { header("host") };
        if (c.HostHeader.Length > 0 && c.HostHeader != "host" && header(c.HostHeader) is { } forwarded) names.Add(forwarded);
        foreach (var name in names)
            if (name is null || !KnownHost(name, c.AllowedHosts)) return new(false, address, "host", name ?? "");
        return new(true, address);
    }

    /// <summary>
    /// ほかのサイトから送らせた書き込みか (信頼するネットワークで通した人だけに使う)。Sec-Fetch-Site があればそれだけで決め、
    /// 無ければ Origin と比べる。どちらも無い (ブラウザでない道具) なら通す
    /// </summary>
    public static bool CrossSiteWrite(string method, Func<string, string?> header, string origin)
    {
        if (method is "GET" or "HEAD" or "OPTIONS") return false;
        if (header("sec-fetch-site") is { } site) return site != "same-origin" && site != "none";
        return header("origin") is { } from && from != origin;
    }

    static readonly HashSet<string> Reported = [];
    static readonly Lock ReportedLock = new();

    /// <summary>開いてよい名前ではない名前で来たとき、ログに理由を 1 度だけ出す (持つのは 64 まで)</summary>
    public static void ReportForeignHost(ILogger log, string address, string host)
    {
        lock (ReportedLock)
        {
            if (Reported.Contains(host) || Reported.Count > 64) return;
            Reported.Add(host);
            if (Reported.Count > 64)
            {
                log.LogWarning("[auth] 開いてよい名前ではない名前が多いので、これより後はログに出しません");
                return;
            }
        }
        log.LogWarning("[auth] 信頼するネットワーク ({Address}) から、開いてよい名前ではない「{Host}」で来たので、ログインなしでは通しません。この名前で開くなら ALLOWED_HOSTS に足してください (docs/install.md)",
            address, host.Length > 0 ? host : "(名前なし)");
    }

    [GeneratedRegex(@"^[a-z0-9_.-]+\z")]
    private static partial Regex NamePattern();
}

static class StringExtensions
{
    /// <summary>末尾の 1 文字だけを落とす (JS の <c>replace(/\.$/, "")</c>)</summary>
    public static string TrimEnd1(this string s, char c) => s.Length > 0 && s[^1] == c ? s[..^1] : s;
}
