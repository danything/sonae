using System.Globalization;

namespace Sonae;

/// <summary>
/// 環境変数から読む設定。名前と意味は前の版 (Bun 版) のままにして、チャート・install.sh・sonae.env を
/// そのまま使えるようにする。読むのは起動時に 1 回 (Program.cs)。テストは <see cref="FromEnvironment"/> に辞書を渡す
/// </summary>
public sealed class Settings
{
    /// <summary>DB とファイルの置き場 (<c>SONAE_DATA</c>、既定は ./data)</summary>
    public string DataDir { get; init; } = "./data";
    /// <summary>聞くアドレス (<c>HOST</c>・<c>PORT</c>、既定は 0.0.0.0:3000)</summary>
    public string Urls { get; init; } = "http://0.0.0.0:3000";
    /// <summary><c>NODE_ENV=production</c> (AUTH_DISABLED を効かなくする)。イメージは production</summary>
    public bool Production { get; init; }
    public bool AuthDisabledRequested { get; init; }
    public string OidcIssuer { get; init; } = "";
    public string OidcClientId { get; init; } = "";
    public string OidcClientSecret { get; init; } = "";
    /// <summary><c>PUBLIC_URL</c> (前後の空白は外す。空なら "")</summary>
    public string PublicUrl { get; init; } = "";
    /// <summary><c>ORIGIN</c>。要求の URL の origin (Cookie の名前の https の判定など) に使う</summary>
    public string Origin { get; init; } = "";
    /// <summary><c>PROTOCOL_HEADER</c>・<c>HOST_HEADER</c> (ORIGIN が無いときに要求の origin を組む)</summary>
    public string ProtocolHeader { get; init; } = "";
    public TrustConfig Trust { get; init; } = TrustConfig.From(_ => null);
    /// <summary>中継の置き場の上限 (<c>SONAE_RELAY_CACHE_MB</c>、既定 64MB) と期限の上限 (<c>SONAE_RELAY_MAX_TTL</c>、既定 1 日)</summary>
    public long RelayCacheBytes { get; init; } = 64L * 1024 * 1024;
    public double RelayMaxTtl { get; init; } = 86_400;
    /// <summary><c>SONAE_PUBLIC=on</c> なら公開モード (<see cref="PublicMode"/>)</summary>
    public bool Public { get; init; }
    /// <summary><c>SONAE_FRONT_SECRET</c>。公開モードで、前段が <see cref="PublicGate.FrontHeader"/> に入れる合言葉。空なら確かめない</summary>
    public string FrontSecret { get; init; } = "";
    /// <summary>止めるとき、処理中の要求を待つ上限 (<c>SHUTDOWN_TIMEOUT</c>、秒、既定 30)。SSE は終わらないので、チャートは短くする</summary>
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary><c>SONAE_RECEIVE=off</c> なら情報源につながない</summary>
    public bool ReceiveOff { get; init; }
    /// <summary>起動時に出す注意 (読めない値など)</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
    /// <summary>
    /// 画面のファイル (bun src/web/build.ts の出力。assets.json と wwwroot/) の置き場 (<c>SONAE_WEB</c>。
    /// 既定は実行ファイルの隣の ../share/sonae。イメージでは /usr/local/share/sonae)
    /// </summary>
    public string WebDir { get; init; } = Path.Combine(AppContext.BaseDirectory, "../share/sonae");
    /// <summary>情報源が読む環境変数 (鍵や off の切り替え。情報源ごとに読む名前が違うので、そのまま渡す)</summary>
    public Func<string, string?> Env { get; init; } = _ => null;

    public bool OidcEnabled => OidcIssuer.Length > 0 && OidcClientId.Length > 0 && OidcClientSecret.Length > 0;

    /// <summary>公開モードの管理画面 (/admin) を出すか。OIDC を設定したときだけ</summary>
    public bool Admin => Public && OidcEnabled;

    /// <summary>手元の開発でだけ、ログインを飛ばせる (本番の NODE_ENV=production では効かない)</summary>
    public bool AuthSkipped => AuthDisabledRequested && !Production;

    public string DbPath => Path.Combine(DataDir, "sonae.db");

    public static Settings FromEnvironment(Func<string, string?> env)
    {
        var warnings = new List<string>();
        string Get(string name) => env(name) ?? "";
        double Positive(string name, double fallback)
        {
            var raw = env(name);
            if (raw is null || raw.Trim().Length == 0) return fallback;
            if (JsNumber.TryParse(raw, out var v) && double.IsFinite(v) && v > 0) return v;
            warnings.Add($"[relay] {name} は正の数ではないので、既定の {fallback.ToString(CultureInfo.InvariantCulture)} を使います");
            return fallback;
        }
        var host = Get("HOST");
        var port = Get("PORT");
        var data = Get("SONAE_DATA");
        var web = Get("SONAE_WEB");
        if (Get("SONAE_PUBLIC") is not ("" or "on" or "off"))
            warnings.Add("SONAE_PUBLIC は on か off です。公開モードにはしません");
        if (Get("SONAE_PUBLIC") == "on" && Get("SONAE_FRONT_SECRET").Trim().Length == 0)
            warnings.Add("SONAE_FRONT_SECRET が無いので、前段を通らない接続も受けます");
        return new Settings
        {
            DataDir = data.Length > 0 ? data : "./data",
            WebDir = web.Length > 0 ? web : Path.Combine(AppContext.BaseDirectory, "../share/sonae"),
            Urls = $"http://{(host.Length > 0 ? host : "0.0.0.0")}:{(port.Length > 0 ? port : "3000")}",
            Production = Get("NODE_ENV") == "production",
            AuthDisabledRequested = Get("AUTH_DISABLED") == "1",
            OidcIssuer = Get("OIDC_ISSUER").Trim(),
            OidcClientId = Get("OIDC_CLIENT_ID").Trim(),
            OidcClientSecret = Get("OIDC_CLIENT_SECRET").Trim(),
            PublicUrl = Get("PUBLIC_URL").Trim(),
            Origin = Get("ORIGIN"),
            ProtocolHeader = Get("PROTOCOL_HEADER").ToLowerInvariant(),
            Trust = TrustConfig.From(env),
            RelayCacheBytes = (long)(Positive("SONAE_RELAY_CACHE_MB", 64) * 1024 * 1024),
            RelayMaxTtl = Positive("SONAE_RELAY_MAX_TTL", 86_400),
            Public = Get("SONAE_PUBLIC") == "on",
            FrontSecret = Get("SONAE_FRONT_SECRET").Trim(),
            ShutdownTimeout = TimeSpan.FromSeconds(int.TryParse(Get("SHUTDOWN_TIMEOUT"), CultureInfo.InvariantCulture, out var s) && s >= 0 ? s : 30),
            ReceiveOff = Get("SONAE_RECEIVE") == "off",
            Warnings = warnings,
            Env = env,
        };
    }

    /// <summary><c>PUBLIC_URL</c> の origin。空か URL として読めなければ null</summary>
    public string? PublicOrigin => PublicUrl.Length > 0 && WebUrl.Origin(PublicUrl) is { } o ? o : null;

    /// <summary><c>PUBLIC_URL</c> が入っているのに URL として読めない</summary>
    public bool PublicUrlBroken => PublicUrl.Length > 0 && PublicOrigin is null;
}
