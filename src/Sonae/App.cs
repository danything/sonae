using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http.Features;

namespace Sonae;

/// <summary>アプリを組む。Program.cs とテストが同じものを使う (テストは設定を直に渡す)</summary>
public static class App
{
    /// <summary>ログイン無しで開けるところ (docs/design.md の 2.6)</summary>
    static readonly HashSet<string> Public =
    [
        "/health",
        "/auth/login",
        "/auth/callback",
        "/service-worker.js",
        "/manifest.webmanifest",
        "/manifest-light.webmanifest",
        "/privacy",
    ];

    const string SlashKey = "sonae.slash";

    public static WebApplication Build(Settings settings, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(settings.Urls);
        builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = settings.ShutdownTimeout);
        builder.Logging.AddSimpleConsole(o => o.SingleLine = true);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.Hosting", LogLevel.Warning);
        builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<Database>();
        builder.Services.AddSingleton<Sessions>();
        builder.Services.AddSingleton<UserSettings>();
        AdminRoutes.AddAdmin(builder.Services);
        // 配信元へ出る HTTP。gzip は gzip のまま受け (中継は中身を変えない)、転送は追わず、Cookie は送らない。
        // 起動時に作って持ち続けるので、接続は 5 分で作り直して DNS の変化を拾う
        builder.Services.AddHttpClient("upstream").ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            AllowAutoRedirect = false,
            UseCookies = false,
        });
        // J-SHIS のお知らせ (RSS)。圧縮を受けて開く
        builder.Services.AddHttpClient("feed").ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = false,
            UseCookies = false,
        });
        // 情報源から取る HTTP (圧縮を開き、転送を追い、Accept が無ければ */* を送る)。接続は 5 分で作り直して DNS の変化を拾う
        builder.Services.AddHttpClient("source", c => c.DefaultRequestHeaders.Accept.ParseAdd("*/*")).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            UseCookies = false,
        });
        builder.Services.AddSingleton(sp => new Store(sp.GetRequiredService<Database>()));
        builder.Services.AddSingleton<Broker>();
        builder.Services.AddSingleton<Receiver>();
        // 止めるときに受信と通知の終わりを待ってから DB を閉じる (Receiver.StopAsync)
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Receiver>());
        PushRoutes.AddNotify(builder.Services);
        ApiRoutes.AddApi(builder.Services);
        AuthRoutes.AddAuth(builder.Services);
        if (settings.Public)
        {
            builder.Services.AddSingleton<SharedPage>();
            builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
            // 同じ URL の答えを 5 秒使い回す (地震のときは、つないでいる全員が同じものを読み直す)
            builder.Services.AddOutputCache(o =>
            {
                o.SizeLimit = 32 * 1024 * 1024;
                o.AddBasePolicy(b => b.Expire(TimeSpan.FromSeconds(5)).SetVaryByHost(false).SetVaryByHeader("accept-encoding"));
            });
        }
        builder.Services.AddSingleton(sp => new Relay(
            settings.Public ? PublicMode.Relays : RelaySources.All,
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("upstream"),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("relay"),
            maxBytes: settings.RelayCacheBytes,
            maxTtl: settings.RelayMaxTtl));
        builder.Services.AddSingleton(sp =>
        {
            var relay = sp.GetRequiredService<Relay>();
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("jshis-news");
            return new JshisNews(sp.GetRequiredService<IHttpClientFactory>().CreateClient("feed"), log, async items =>
            {
                await relay.PurgeAsync("jshis");
                log.LogInformation("[jshis-news] J-SHIS のお知らせが出たので、覚えた J-SHIS の画像を捨てました: {Titles}", string.Join(" / ", items.Select(i => i.Title)));
            });
        });
        // 画面のファイル (bun src/web/build.ts の出力) と、slice の文字の符号化 (日本語は逃がさない)
        builder.Services.AddSingleton(_ => WebAssets.Load(settings.WebDir));
        builder.Services.AddSingleton(PageRoutes.Html);
        configure?.Invoke(builder);

        var app = builder.Build();
        Startup(app, settings);

        if (settings is { Public: true, FrontSecret.Length: > 0 }) app.Use(PublicGate.Front(settings.FrontSecret));

        // 画面のファイル (ログインより前に配る)
        var assets = app.Services.GetRequiredService<WebAssets>();
        app.Use(async (http, next) =>
        {
            if (!await assets.TryServe(http)) await next(http);
        });
        // CSRF の検査 (静的なファイルの次): 書き込みのメソッドで、前触れ (preflight) 無しに送れる型なのに Origin が違えば 403。
        // 型はフォームの 3 つと、<a ping> が送る text/ping (これも前触れ無しで届く)
        app.Use((http, next) =>
        {
            var req = http.Request;
            if (req.Method is not ("POST" or "PUT" or "PATCH" or "DELETE")) return next(http);
            var type = req.Headers.ContentType.ToString();
            var head = type.Split(';', 2)[0].Trim().ToLowerInvariant();
            var simple = type.Length == 0 || head is "application/x-www-form-urlencoded" or "multipart/form-data" or "text/plain" or "text/ping";
            var origin = HeaderOf(req)("origin");
            if (!simple || origin == RequestOrigin(http, http.RequestServices.GetRequiredService<Settings>())) return next(http);
            var message = $"Cross-site {req.Method} form submissions are forbidden";
            if (HeaderOf(req)("accept") == "application/json")
            {
                http.Response.StatusCode = 403;
                http.Response.ContentType = "application/json;charset=utf-8";
                return Write(http, $"{{\"message\":\"{message}\"}}");
            }
            return Text(http, 403, message);
        });
        // 末尾の / は相対の 308 で外させる (ログインより前。外した道があるときだけ)
        app.Use((http, next) =>
        {
            var path = http.Request.Path.Value ?? "/";
            if (path.Length > 1 && path.EndsWith('/'))
            {
                http.Items[SlashKey] = path;
                http.Request.Path = path[..^1];
            }
            return next(http);
        });
        app.UseRouting();
        app.Use((http, next) =>
        {
            if (http.Items[SlashKey] is not string path) return next(http);
            if (http.GetEndpoint() is { } e && e.DisplayName != NotFound)
            {
                var trimmed = path[..^1];
                var search = http.Request.QueryString.Value is { Length: > 1 } q ? q : "";
                http.Response.StatusCode = StatusCodes.Status308PermanentRedirect;
                http.Response.Headers.Location = $"../{trimmed[(trimmed.LastIndexOf('/') + 1)..]}{search}";
                return Task.CompletedTask;
            }
            http.Request.Path = path;
            return next(http);
        });
        app.Use(Guard);
        if (settings.Public)
        {
            app.Use(PublicGate.Invoke);
            app.UseWhen(http => PublicMode.Shares(http.Request.Path), b => b.UseOutputCache().UseResponseCompression());
        }

        // HEAD は本文も Content-Length も付けず、Content-Type も自分で書いたものだけ
        app.MapMethods("/health", ["GET", "HEAD"], (HttpContext http) =>
        {
            if (HttpMethods.IsHead(http.Request.Method)) return Task.CompletedTask;
            http.Response.ContentType = "text/plain;charset=utf-8";
            return Write(http, "ok");
        });
        static Task Document(HttpContext http, string html)
        {
            http.Response.Headers.CacheControl = "public, max-age=3600";
            http.Response.ContentType = "text/html; charset=utf-8";
            return HttpMethods.IsHead(http.Request.Method) ? Task.CompletedTask : Write(http, html);
        }
        app.MapMethods("/privacy", ["GET", "HEAD"], (HttpContext http) => Document(http, settings.Public ? PublicPages.Privacy : Privacy.Html));
        if (settings.Public) app.MapMethods("/terms", ["GET", "HEAD"], (HttpContext http) => Document(http, PublicPages.Terms));
        app.MapMethods("/api/stream", ["GET", "HEAD"], StreamEndpoint);
        app.MapMethods("/relay/{source}/{**path}", ["GET", "HEAD"], RelayEndpoint);
        PushRoutes.Map(app);
        ApiRoutes.Map(app);
        UserSettings.Map(app);
        AuthRoutes.Map(app);
        PageRoutes.Map(app);
        if (settings.Admin) AdminRoutes.Map(app);
        foreach (var pattern in new[] { "/health", "/privacy", "/relay/{source}/{**path}", "/api/stream" })
            app.MapMethods(pattern, ["POST", "PUT", "PATCH", "DELETE", "OPTIONS"], (HttpContext http) =>
                Text(http, 405, $"{http.Request.Method} method not allowed", ("allow", "GET, HEAD")));
        // 知らない道。画像などの読み込みには文字だけの 404、ほかは 404 の画面
        app.MapFallback("{**path}", async (HttpContext http, WebAssets web) =>
        {
            if (NonHtmlDestinations.Contains(http.Request.Headers["sec-fetch-dest"].ToString()))
            {
                await Text(http, 404, "Not Found", ("vary", "Sec-Fetch-Dest"));
                return;
            }
            await ((IResult)PageRoutes.Page(new PageModel(web, null, null) { Public = settings.Public })).ExecuteAsync(http);
        }).WithDisplayName(NotFound);
        return app;
    }

    internal const string NotFound = "not-found";

    /// <summary>エラーの画面を描けない読み込み (Sec-Fetch-Dest)</summary>
    static readonly FrozenSet<string> NonHtmlDestinations = new[]
    {
        "audio", "audioworklet", "font", "image", "json", "manifest", "paintworklet", "report", "script",
        "serviceworker", "sharedworker", "style", "track", "video", "webidentity", "worker", "xslt",
    }.ToFrozenSet();

    static Task Write(HttpContext http, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        http.Response.ContentLength = bytes.Length;
        return http.Response.Body.WriteAsync(bytes).AsTask();
    }

    /// <summary>起動したときに 1 回だけ、設定漏れを知らせる</summary>
    static void Startup(WebApplication app, Settings settings)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("sonae");
        foreach (var w in settings.Warnings) log.LogWarning("{Warning}", w);
        foreach (var w in Trust.Warnings(settings.Trust)) log.LogWarning("[auth] {Warning}", w);
        if (settings.Public)
            log.LogWarning("SONAE_PUBLIC=on なので、誰でもログインなしで見られます (見るだけ。docs/install.md の「公開モード」)。管理画面 (/admin) は{Admin}", settings.Admin ? "、OIDC でログインした人だけに開きます" : "ありません (OIDC の設定が無い)");
        else if (settings.Trust.Enabled)
            log.LogWarning("[auth] 信頼するネットワーク ({Networks}) からは、ログインなしで開けます。その中の誰でも設定を変えられます (docs/install.md の「ログイン」)", string.Join(", ", settings.Trust.Networks));
        if (!settings.Public && !settings.OidcEnabled && !settings.Trust.Enabled)
            log.LogWarning(settings.AuthSkipped
                ? "AUTH_DISABLED=1 なので、ログイン無しで開けます (手元の開発だけ)"
                : "OIDC_ISSUER / OIDC_CLIENT_ID / OIDC_CLIENT_SECRET が揃っていません。画面は開きません (/health など、ログイン無しで開ける所だけ答えます)");
        if (!settings.Public && settings.Production && settings.PublicUrl.Length == 0)
            log.LogWarning("PUBLIC_URL が空です。ログインの戻り先を要求の Host から組みます (本番では sonae を開く URL (例: https://sonae.example.com) を入れてください)");
        if (settings.PublicUrlBroken)
            log.LogWarning("PUBLIC_URL ({Url}) を URL として読めません。ログインできず、Webhook の本文にも URL を付けません (例: https://sonae.example.com)", settings.PublicUrl);
        // 読み上げの合成は、受信を止めていても動かす (「試しに鳴らす」で読み上げられるように)
        var speech = app.Services.GetRequiredService<Speech>();
        app.Lifetime.ApplicationStarted.Register(speech.Start);
        app.Lifetime.ApplicationStopping.Register(speech.Stop);
        if (settings.ReceiveOff)
        {
            log.LogWarning("SONAE_RECEIVE=off なので、情報源につながりません");
            return;
        }
        var receiver = app.Services.GetRequiredService<Receiver>();
        app.Lifetime.ApplicationStarted.Register(receiver.Start);
        // 受信のループを止めないと、入れ替えが遅れる。合図はすぐ出し、終わりはホストの StopAsync で待つ
        app.Lifetime.ApplicationStopping.Register(receiver.Stop);
    }

    /// <summary>要求のヘッダーを読む (同じ名前が並べば、fetch の Headers と同じく ", " でつなぐ)</summary>
    internal static Func<string, string?> HeaderOf(HttpRequest req) =>
        name => req.Headers.TryGetValue(name, out var v) && v.Count > 0 ? string.Join(", ", v.ToArray()) : null;

    /// <summary>% を開いていないパスと問い合わせ (Kestrel の Path は %XX を開くので、生の要求の行から取る)</summary>
    internal static (string Path, string Query) RawTarget(HttpContext http)
    {
        var raw = http.Features.Get<IHttpRequestFeature>()?.RawTarget ?? (http.Request.PathBase + http.Request.Path + http.Request.QueryString);
        var q = raw.IndexOf('?', StringComparison.Ordinal);
        return q < 0 ? (raw, "") : (raw[..q], raw[q..]);
    }

    /// <summary>url.searchParams.get(name)</summary>
    internal static string? Query(HttpContext http, string name) =>
        WebUrl.ParseQuery(RawTarget(http).Query).FirstOrDefault(p => p.Key == name).Value;

    /// <summary>
    /// 要求の origin (ORIGIN があればそれ、無ければ PROTOCOL_HEADER (既定 https) と HOST_HEADER か Host)
    /// </summary>
    internal static string RequestOrigin(HttpContext http, Settings s)
    {
        if (s.Origin.Length > 0 && WebUrl.Origin(s.Origin) is { } o) return o;
        var header = HeaderOf(http.Request);
        var protocol = (s.ProtocolHeader.Length > 0 ? header(s.ProtocolHeader) : null) ?? "https";
        var host = (s.Trust.HostHeader.Length > 0 ? header(s.Trust.HostHeader) : null) ?? header("host") ?? "";
        return WebUrl.Origin($"{protocol}://{host}") ?? $"{protocol}://{host}";
    }

    /// <summary>文字の応答 (型は application/octet-stream)</summary>
    internal static Task Text(HttpContext http, int status, string text, params (string, string)[] headers)
    {
        http.Response.StatusCode = status;
        // HEAD では型を付けない (Content-Length は付ける)
        if (!HttpMethods.IsHead(http.Request.Method)) http.Response.ContentType = "application/octet-stream";
        foreach (var (k, v) in headers) http.Response.Headers[k] = v;
        return Write(http, text);
    }

    /// <summary>道ごとに、使えないメソッドを 405 で断る (allow は methods の並び)</summary>
    internal static void Refuse(WebApplication app, (string Path, string[] Methods)[] routes)
    {
        string[] all = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];
        foreach (var (path, methods) in routes)
            app.MapMethods(path, all.Except(methods), (HttpContext http) =>
                Text(http, 405, $"{http.Request.Method} method not allowed", ("allow", string.Join(", ", methods))));
    }

    /// <summary>文字だけの応答。日本語の理由が文字化けしないよう charset を付ける</summary>
    internal static Task Plain(HttpContext http, int status, string text)
    {
        http.Response.StatusCode = status;
        http.Response.ContentType = "text/plain; charset=utf-8";
        // HEAD では Content-Length を付けない
        return HttpMethods.IsHead(http.Request.Method) ? Task.CompletedTask : Write(http, text);
    }

    /// <summary>
    /// ログインの関所。ロールを持ってログインした人と、信頼するネットワークの中から開いてよい名前で来た人だけを通す
    /// (手元の開発の AUTH_DISABLED=1 も)。返す答えはどれも、ほかのサイトの枠の中に出させない (X-Frame-Options。投げて送る 301・302 には付けない)
    /// </summary>
    static async Task Guard(HttpContext http, RequestDelegate next)
    {
        var settings = http.RequestServices.GetRequiredService<Settings>();
        var req = http.Request;
        var (rawPath, rawQuery) = RawTarget(http);
        var header = HeaderOf(req);
        var res = http.Response;

        // 投げて送る (redirect) のでなければ X-Frame-Options を付ける
        var redirected = false;
        res.OnStarting(() =>
        {
            if (!redirected) res.Headers.XFrameOptions = "DENY";
            return Task.CompletedTask;
        });

        Task Pass()
        {
            var to = LegacyRedirect.Of(rawPath, WebUrl.ParseQuery(rawQuery));
            if (to is null) return next(http);
            redirected = true;
            res.StatusCode = 301;
            res.Headers.Location = to;
            return Task.CompletedTask;
        }

        if (Public.Contains(req.Path.Value ?? ""))
        {
            await next(http);
            return;
        }
        // 公開モードはログインを使わない。通す道は次の PublicGate が決める
        if (settings.Public)
        {
            await Pass();
            return;
        }

        var https = RequestOrigin(http, settings).StartsWith("https:", StringComparison.Ordinal);
        var cookie = Sessions.CookieName(https);
        var session = settings.OidcEnabled ? http.RequestServices.GetRequiredService<Sessions>().Find(req.Cookies[cookie]) : null;

        var trust = settings.Trust;
        TrustResult? outside = null;
        if (trust.Enabled)
        {
            // スコープ付きのリンクローカル (fe80::1%eth0) も TRUSTED_NETWORKS と比べられるよう、%スコープは外す
            var peer = http.Connection.RemoteIpAddress?.ToString().Split('%')[0] ?? "";
            var r = Trust.Check(peer, header, trust);
            if (r.Ok)
            {
                // ログインなしで通すので、ほかのサイトから送らせた書き込みはここで断る
                if (Trust.CrossSiteWrite(req.Method, header, RequestOrigin(http, settings)))
                {
                    await Plain(http, 403, "ほかのサイトからの書き込みは受けません");
                    return;
                }
                // ログインしている人は、信頼するネットワークの中でもその人として扱う (設定と購読を人ごとに続ける)
                if (session is null)
                {
                    http.Items[typeof(User)] = new User(Trust.TrustedSubject, Trust.TrustedName);
                    await Pass();
                    return;
                }
            }
            if (r.Reason == "host")
                Trust.ReportForeignHost(http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("auth"), r.Address, r.Host ?? "");
            outside = r;
        }

        if (!settings.OidcEnabled)
        {
            if (settings.AuthSkipped)
            {
                http.Items[typeof(User)] = new User("dev", "開発", Account: true);
                await Pass();
                return;
            }
            if (outside is not null)
            {
                await Plain(http, 403, outside.Reason == "host"
                    ? "信頼するネットワークの中からでも、この名前ではログインなしで開けません。この名前で開くなら ALLOWED_HOSTS に足してください (docs/install.md)"
                    : $"信頼するネットワーク (TRUSTED_NETWORKS) の中からでないと開けません (接続元: {(outside.Address.Length > 0 ? outside.Address : "不明")})");
                return;
            }
            await Plain(http, 503, "ログインの設定 (OIDC) がまだです");
            return;
        }

        if (session is not null)
        {
            http.Items[typeof(User)] = new User(session.Subject, session.Name, Account: true);
            // 使うたびに延ばす (延ばしたときだけ Cookie を書き直す)
            if (session.Extended) res.Headers.Append("set-cookie", SetCookie(cookie, session.Id, Sessions.Ttl, https));
            await Pass();
            return;
        }

        // 画面の読み込みだけログインへ送る。fetch や SSE は 401 のほうが分かる
        var wantsHtml = header("accept")?.Contains("text/html", StringComparison.Ordinal) == true;
        if (req.Method != "GET" || !wantsHtml)
        {
            // HEAD では型も長さも付けない
            res.StatusCode = 401;
            if (HttpMethods.IsHead(req.Method)) return;
            res.ContentType = "text/plain;charset=utf-8";
            await Write(http, "login required");
            return;
        }
        redirected = true;
        res.StatusCode = 302;
        res.Headers.Location = $"/auth/login?to={WebUrl.EncodeUriComponent(rawPath + (rawQuery.Length > 1 ? rawQuery : ""))}";
    }

    /// <summary>Set-Cookie の値 (属性の並びは決まった順)</summary>
    internal static string SetCookie(string name, string value, long maxAge, bool secure) =>
        $"{name}={WebUrl.EncodeUriComponent(value)}; Max-Age={maxAge.ToString(CultureInfo.InvariantCulture)}; Path=/; HttpOnly{(secure ? "; Secure" : "")}; SameSite=Lax";

    /// <summary>
    /// SSE (docs/design.md の 2.3)。Last-Event-ID (張り直したとき) か ?after= (最初の接続) より後を DB から送ってから、
    /// 生の配信に移る。30 秒ごとに : ping と情報源の状況 (event: status) と中継の源の様子 (event: relay、2.14) を送る。
    /// 中継の源の様子は、変わったときにも送る。端末どうしでそろえる設定 (event: settings) は、つないだときと替わったときに、その人の画面にだけ送る。
    /// 公開モードの切り替え (event: site、2.16) も、つないだときと替わったときに送る。
    /// どれも番号を付けず、埋め直しもしない (いまの値だけ)
    /// </summary>
    static async Task StreamEndpoint(HttpContext http, Store store, Broker broker, Receiver receiver, Relay relay, UserSettings shared, Settings settings, SiteControls controls, UsageStats stats, ILoggerFactory logs)
    {
        if (HttpMethods.IsHead(http.Request.Method))
        {
            http.Response.ContentType = "text/event-stream; charset=utf-8";
            http.Response.Headers.CacheControl = "no-cache, no-transform";
            http.Response.Headers["x-accel-buffering"] = "no";
            http.Response.Headers.Connection = "keep-alive";
            return;
        }
        var raw = HeaderOf(http.Request)("last-event-id") ?? Query(http, "after");
        var after = raw is { Length: > 0 } && raw.All(char.IsAsciiDigit) && JsNumber.TryParse(raw, out var n) ? (long)n : store.LastSeq();
        string StatusFrame() => Sse.Frame(Sonae.Model.Json.Write(receiver.Statuses()), "status");
        string RelayFrame() => Sse.Frame(Sonae.Model.Json.Write(relay.Statuses()), "relay");
        using var counted = stats.Enter();
        await Sse.Stream(http, new SseOptions
        {
            Backlog = limit =>
            {
                var list = store.EventsAfter(after, limit);
                // 上限を超えた分は間引かない (数を減らすと、続きがあることに Sse が気づけない。超えた埋め直しは送られない)
                return settings.Public && list.Count < limit ? [.. list.Where(controls.Shows).Select(PublicMode.Slim)] : list;
            },
            LatestSeq = store.LastSeq,
            Subscribe = broker.Subscribe,
            Status = () => StatusFrame() + RelayFrame(),
            // 中継の源の様子は、変わったらすぐ送る (30 秒ごとの状況にも入れる)
            Notices = send =>
            {
                var stops = new List<Action> { relay.OnChange(() => send(RelayFrame())) };
                // 公開モードの切り替え (お知らせ・緊急地震速報・通知・止めた情報源) も、つないだときと替わったときに送る (2.16)
                if (settings.Public)
                {
                    // 送る間に替わっても取りこぼさず、古いほうを後に送らない
                    var turn = new Lock();
                    void Site()
                    {
                        lock (turn) send(Sse.Frame(controls.ViewJson, "site") + StatusFrame());
                    }
                    controls.Changed += Site;
                    stops.Add(() => controls.Changed -= Site);
                    Site();
                }
                // その人の端末どうしでそろえる設定も、つないだときと替わったときに送る (2.4)
                if (http.Items[typeof(User)] is User { Account: true } user)
                {
                    // 設定を読めなくても、情報の配信は続ける
                    try
                    {
                        stops.Add(shared.Connect(user.Subject, send));
                    }
                    catch (Exception err)
                    {
                        logs.CreateLogger("sse").LogWarning("[settings] 設定を送れませんでした: {Error}", err.Message);
                    }
                }
                // 観測点の表といまの揺れは、つないだときと替わったときに送る (2.9・2.10)
                foreach (var board in new[] { receiver.Rts, receiver.Seis })
                {
                    if (board.Stations() is { Stations.Count: > 0 } s) send(Sse.Frame(RtsBoard.StationsJson(s), board.Events.Stations));
                    if (board.Current() is { } now) send(Sse.Frame(RtsBoard.FrameJson(now), board.Events.Frame));
                    stops.Add(board.Subscribe((name, json) => send(Sse.Frame(json, name))));
                }
                return () => stops.ForEach(stop => stop());
            },
        }, logs.CreateLogger("sse"));
    }

    /// <summary>外のもの (地図のタイル・時刻の表など) の中継 (docs/design.md の 2.14)。要求のパスや問い合わせはログに出さない</summary>
    static async Task RelayEndpoint(HttpContext http, Relay relay, JshisNews news)
    {
        // パスの段は % を開く (読めない並びなら開かずに渡し、中継の表で断る)
        var (rawPath, rawQuery) = RawTarget(http);
        var rest = rawPath.Length > "/relay/".Length ? rawPath["/relay/".Length..] : "";
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        var rawSource = slash < 0 ? rest : rest[..slash];
        var rawRest = slash < 0 ? "" : rest[(slash + 1)..];
        var source = WebUrl.DecodeUriComponent(rawSource) ?? rawSource;
        var path = WebUrl.DecodeUriComponent(rawRest) ?? rawRest;
        if (source == "jshis" && relay.Has(source)) news.Poke();
        var r = await relay.HandleAsync(source, path, WebUrl.ParseQuery(rawQuery), HeaderOf(http.Request), http.RequestAborted);
        var res = http.Response;
        res.StatusCode = r.Status;
        foreach (var (k, v) in r.Headers) res.Headers[k] = v;
        // HEAD は本文も Content-Length も付けない
        if (r.Body is { } body && r.Status != 304 && !HttpMethods.IsHead(http.Request.Method))
        {
            res.ContentLength = body.Length;
            await res.Body.WriteAsync(body, http.RequestAborted);
        }
    }
}

/// <summary>
/// 通した人 (ログインした人・信頼するネットワークの人・手元の開発)。Account は 1 人の人と決まるか
/// (信頼するネットワークの人は全員で 1 人の扱いなので false。設定を端末どうしでそろえない)
/// </summary>
public sealed record User(string Subject, string Name, bool Account = false);
