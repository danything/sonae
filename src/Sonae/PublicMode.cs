using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using Sonae.Model;

namespace Sonae;

/// <summary>
/// 公開モード (<c>SONAE_PUBLIC=on</c>)。ログイン無しで誰でも見られ、見るだけ。出さない情報源と機能、載せる文をここに集める。
/// 出さない理由は docs/design.md の 2.15
/// </summary>
public static class PublicMode
{
    /// <summary>P2P の緊急地震速報 (警報) を出すか。仕様書が無保証・警報としての利活用は非推奨とするので出さない</summary>
    static bool P2pEew => false;

    /// <summary>受けない源 (受信の状態にも並べない)</summary>
    public static bool Skips(string source) => source is "axis" or "trem" or "seisjs";

    /// <summary>出してよいものか (受けたものを DB に入れる前に見る)</summary>
    public static bool Accepts(Normalized item) => P2pEew || item is not EewItem { Report.Source: "p2p" };

    /// <summary>
    /// ブラウザに渡す緊急地震速報。画面の TS が使わない項目を外す (速報のデータをそのまま配る口にしない。字は Razor が描く)。
    /// 発生時刻は、揺れの広がりの円を描くのに要る。到達時刻は、家族用と同じくどこにも持たない (docs/design.md の 5 章)
    /// </summary>
    public static Eew Slim(Eew e) => e with { AreaInts = null };

    public static SonaeEvent Slim(SonaeEvent e) =>
        e.Type == "eew" && Json.Read<Eew>(e.Data) is { } eew ? e with { Data = Json.Write(Slim(eew)) } : e;

    /// <summary>中継する源。J-SHIS は家庭の外へ配れない。地名検索は答えを覚え、全体の回数を抑える</summary>
    public static readonly IReadOnlyDictionary<string, RelaySource> Relays = RelaySources.All
        .Where(kv => kv.Key != "jshis")
        .ToDictionary(kv => kv.Key, kv => kv.Key == "gsi-search" ? kv.Value with { Store = true, Ttl = 3600, PerMinute = 120 } : kv.Value);

    /// <summary>開ける道 (GET と HEAD だけ)。ほかは 404</summary>
    static readonly FrozenSet<string> Paths = new[]
    {
        "/", "/health", "/privacy", "/terms", "/api/page", "/api/snapshot", "/api/stream", "/api/speech", "/api/livecams", "/api/marine", "/api/roads",
        "/api/volcano-ash", "/api/typhoon-probability", "/api/typhoon-track", "/api/tide",
    }.ToFrozenSet();

    public static bool Opens(string method, string path) =>
        method is "GET" or "HEAD" && (Paths.Contains(path) || path.StartsWith("/relay/", StringComparison.Ordinal));

    /// <summary>答えを数秒覚えて使い回す道 (<see cref="App"/> の出力の控え)</summary>
    public static bool Shares(PathString path) =>
        path.Value is { } p && p is not ("/health" or "/privacy" or "/terms" or "/api/stream" or "/api/speech") && Paths.Contains(p);

    /// <summary>まだ無い音の合成を待たせる上限</summary>
    public static readonly TimeSpan SpeechWait = TimeSpan.FromSeconds(10);

    // 画面の文

    public const string About =
        "個人が自宅のサーバーで動かしている無料のサービスです。止まる・遅れる・欠けることがあり、稼働は保証しません。緊急地震速報も、届かないことや遅れることがあります。";
    public const string Advice =
        "災害のときは、いくつもの情報を見て自分で判断してください。避難は自治体の情報に従ってください。";
    public const string Purpose =
        "防災の情報は、誰でも無料で受け取れるものであってほしいと思って作っています。広告は付けません。";
    public const string EewNotice =
        "緊急地震速報は、Wolfx Project が中継したものを表示しています。気象庁の公式の配信ではなく、無保証です。遅れたり届かなかったりすることがあります。到達予測時刻は表示しません。";
}

/// <summary>公開モードの入口。見るだけの道だけを通す</summary>
public static class PublicGate
{
    public const string FrontHeader = "x-sonae-front";

    /// <summary>
    /// 前段 (CDN) を通ったものだけを受ける。/health は kubelet が直接読むので通す
    /// </summary>
    public static Func<HttpContext, RequestDelegate, Task> Front(string secret)
    {
        var want = Encoding.UTF8.GetBytes(secret);
        return (http, next) =>
        {
            if (http.Request.Path.Value == "/health" || CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(http.Request.Headers[FrontHeader].ToString()), want))
                return next(http);
            http.Response.Headers.CacheControl = "no-store";
            return App.Plain(http, 403, "この道からは開けません");
        };
    }

    public static async Task Invoke(HttpContext http, RequestDelegate next)
    {
        var path = http.Request.Path.Value ?? "/";
        var known = http.GetEndpoint() is { } e && e.DisplayName != App.NotFound;
        if (known && !PublicMode.Opens(http.Request.Method, path))
        {
            await App.Plain(http, 404, "ありません");
            return;
        }
        if (path == "/health")
        {
            await next(http);
            return;
        }
        var relay = path.StartsWith("/relay/", StringComparison.Ordinal);
        // 画面のための口なので、ほかのサイトのページからは読ませない
        if ((relay || path.StartsWith("/api/", StringComparison.Ordinal)) && http.Request.Headers["sec-fetch-site"] == "cross-site")
        {
            await App.Plain(http, 403, "ほかのサイトからは読めません");
            return;
        }
        http.Response.OnStarting(() =>
        {
            Share(http.Response, path);
            return Task.CompletedTask;
        });

        await next(http);
    }

    /// <summary>
    /// 誰にも同じ答えなので、CDN にも覚えさせる。no-transform は、CDN に解析のスクリプトを差し込ませないため (圧縮は sonae がする)。
    /// 打った字の入る地名検索は CDN に覚えさせない
    /// </summary>
    static void Share(HttpResponse res, string path)
    {
        if (res.StatusCode != 200) return;
        if (path is "/" or "/api/page") res.Headers.CacheControl = "public, max-age=0, s-maxage=5, no-transform";
        else if (!path.StartsWith("/relay/gsi-search/", StringComparison.Ordinal) &&
            res.Headers.CacheControl.ToString() is var cc && cc.StartsWith("private, max-age=", StringComparison.Ordinal))
            res.Headers.CacheControl = $"public{cc["private".Length..]}";
    }
}
