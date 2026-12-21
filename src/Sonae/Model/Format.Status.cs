using Sonae.Sources;

namespace Sonae.Model;

// 受信の状態の字 (format.ts の sourceStateText・transportText と relay-view.ts)。「出典と注意」の受信の状態と、注意の印のメニューに使う
public static partial class Format
{
    static string SourceStateLabel(string state) => state switch
    {
        "connecting" => "接続中",
        "connected" => "受信中",
        "retrying" => "再接続中",
        "stopped" => "停止",
        "off" => "オフ",
        "standby" => "待機中",
        _ => state,
    };

    /// <summary>情報源の受信の状態の 1 行 (「受信中・11/13 08:43:12」「オフ (授権碼がありません)」「待機中 (…)」)</summary>
    public static string SourceStateText(SourceStatus s)
    {
        var state = SourceStateLabel(s.State);
        if (s.State is "off" or "standby") return string.IsNullOrEmpty(s.Reason) ? state : $"{state} ({s.Reason})";
        if (RoadDiscoverText(s, state) is { } road) return road;
        return string.IsNullOrEmpty(s.LastSeenAt) ? state : $"{state}・{JstSeconds(s.LastSeenAt)}";
    }

    /// <summary>「1 分ごと」「30 分ごと」「1 日ごと」(割り切れるいちばん大きい単位で)</summary>
    static string EveryText(double ms)
    {
        foreach (var (unit, name) in new[] { (24 * 60 * 60_000.0, "日"), (60 * 60_000.0, "時間"), (60_000.0, "分") })
            if (ms >= unit && ms % unit == 0) return $"{Json.NumberText(ms / unit)} {name}ごと";
        return $"{Json.NumberText(Math.Floor(ms / 1000 + 0.5))} 秒ごと";
    }

    /// <summary>情報源へのつなぎ方の一言 (受信の状態の名前の下)。「WebSocket」「SSE」「1 分ごとに取得」</summary>
    public static string TransportText(SourceTransport? t) => t?.Kind switch
    {
        null => "",
        "websocket" => "WebSocket",
        "sse" => "SSE",
        _ => $"{EveryText(t.EveryMs ?? double.NaN)}に取得",
    };

    /// <summary>災害時の通行止めを自動で見つけているときの 1 行 (docs/design.md の 2.12)。自動の発見を使っていなければ null</summary>
    static string? RoadDiscoverText(SourceStatus s, string state)
    {
        var r = s.Roads;
        if (s.Id != "roads" || r is not { Discover: true } || s.State == "stopped") return null;
        if (!string.IsNullOrEmpty(r.Problem))
            return !string.IsNullOrEmpty(r.CheckedAt) ? $"{r.Problem} (最後に読めたのは {JstSeconds(r.CheckedAt)})" : r.Problem;
        if (string.IsNullOrEmpty(r.CheckedAt)) return "一覧を確かめています";
        var at = JstSeconds(r.CheckedAt);
        var manual = r.Manual > 0 ? $"登録した URL {r.Manual} 件" : null;
        var n = r.Disasters.Count;
        if (n == 0)
            return manual is not null
                ? $"{state}・{manual}・一覧に災害はありません ({at} に確かめた)"
                : $"災害の通行止めはありません ({at} に確かめた)";
        var found = $"{string.Join("、", r.Disasters)} ({n} 件)";
        return $"{state}・{(manual is not null ? $"{found}、{manual}" : found)}・{at} に一覧を確かめた";
    }

    /// <summary>中継の源の受信の状態の行の名前 (relay-view.ts の RELAY_LABEL)</summary>
    public static string RelayLabel(string id) => id switch
    {
        "jmatile" => "気象庁 (雨雲などの図)",
        "volcam" => "気象庁 (火山の監視カメラ)",
        "gsi" => "国土地理院 (写真・避難場所など)",
        "gsi-vector" => "国土地理院 (地図の下地)",
        "gsi-search" => "国土地理院 (住所の検索)",
        "disaportal" => "ハザードマップポータルサイト",
        "disaportal-legend" => "ハザードマップポータルサイト (凡例)",
        "gibs" => "NASA GIBS (引いたときの下地)",
        "jshis" => "防災科研 J-SHIS (地震の備えの図)",
        _ => id,
    };

    /// <summary>受信の状態の行の、中継のつなぎ方の一言</summary>
    public const string RelayVia = "サーバーで中継";

    /// <summary>中継の源の受信の状態の行の右の一言 (relay-view.ts の relayStateText)</summary>
    public static string RelayStateText(RelayStatus s)
    {
        var stale = !string.IsNullOrEmpty(s.StaleAt) ? "・古いものを出しています" : "";
        return s.State switch
        {
            "idle" => "まだ読んでいません",
            "ok" => !string.IsNullOrEmpty(s.LastOkAt) ? $"取得できています・{JstSeconds(s.LastOkAt)}" : "取得できています",
            "failing" => $"取れません{(!string.IsNullOrEmpty(s.Since) ? $" ({Jst(s.Since)} から)" : "")}{stale}",
            "blocked" => $"混んでいるので控えています{(!string.IsNullOrEmpty(s.RetryAt) ? $" ({JstSeconds(s.RetryAt)} まで)" : "")}{stale}",
            _ => "undefined",
        };
    }
}
