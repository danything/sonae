using Sonae.Sources;

namespace Sonae;

/// <summary>
/// ログインの道 (docs/design.md の 2.6)。/auth/login と /auth/callback はログイン無しで開ける (App.Public)。
/// Cookie の属性は App.SetCookie と DeleteCookie の決まった並びで書く
/// </summary>
public static class AuthRoutes
{
    /// <summary>ログインの途中を預ける Cookie の寿命 (秒)</summary>
    public const long PendingTtl = 10 * 60;

    public static readonly (string Path, string[] Methods)[] Routes =
    [
        ("/auth/login", ["GET", "HEAD"]),
        ("/auth/callback", ["GET", "HEAD"]),
        ("/auth/logout", ["POST"]),
    ];

    public static void AddAuth(IServiceCollection services)
    {
        // IdP への HTTP (discovery・token・jwks)。Cookie は送らない
        services.AddHttpClient("oidc", Fetching.Named).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false,
        });
        services.AddSingleton(sp => new Oidc(sp.GetRequiredService<Settings>(), sp.GetRequiredService<IHttpClientFactory>().CreateClient("oidc")));
    }

    /// <summary>IdP の設定を、起動した後に裏で読んでおく (最初にログインする人を待たせない)。試験から外へ出ないよう、Program.cs だけが呼ぶ</summary>
    public static void Prefetch(WebApplication app)
    {
        var oidc = app.Services.GetRequiredService<Oidc>();
        if (!oidc.Enabled) return;
        app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
        {
            try
            {
                await oidc.Prefetch();
            }
            catch (Exception cause)
            {
                Console.Error.WriteLine($"[auth] IdP の設定を先に読めませんでした: {Fetching.Describe(cause)}");
            }
        }));
    }

    public static void Map(WebApplication app)
    {
        app.MapMethods("/auth/login", ["GET", "HEAD"], Login);
        app.MapMethods("/auth/callback", ["GET", "HEAD"], Callback);
        app.MapMethods("/auth/logout", ["POST"], Logout);
        App.Refuse(app, Routes);
    }

    /// <summary>このサイトの origin。PUBLIC_URL があればそれ、無ければ要求の origin。入っているのに読めなければ失敗させる</summary>
    static string SiteOrigin(HttpContext http, Settings s)
    {
        if (s.PublicUrl.Length == 0) return App.RequestOrigin(http, s);
        return s.PublicOrigin ?? throw new InvalidOperationException("PUBLIC_URL を URL として読めません");
    }

    static bool Https(HttpContext http, Settings s) => App.RequestOrigin(http, s).StartsWith("https:", StringComparison.Ordinal);

    /// <summary>ログインの途中 (state・nonce・verifier) を預ける Cookie の名前。callback で使って捨てる</summary>
    static string PendingCookie(bool https) => Sessions.CookieName(https, "sonae_login");

    /// <summary>
    /// Cookie を消す Set-Cookie (HttpOnly・SameSite=Lax・Secure)。
    /// Secure は http の localhost のときだけ付けない
    /// </summary>
    static string DeleteCookie(HttpContext http, Settings s, string name)
    {
        var origin = App.RequestOrigin(http, s);
        var secure = !(origin.StartsWith("http:", StringComparison.Ordinal) && Uri.TryCreate(origin, UriKind.Absolute, out var u) && u.Host == "localhost");
        return $"{name}=; Max-Age=0; Path=/; HttpOnly{(secure ? "; Secure" : "")}; SameSite=Lax";
    }

    /// <summary>投げて送る (本文は無い)</summary>
    static Task Redirect(HttpContext http, int status, string location)
    {
        http.Response.StatusCode = status;
        http.Response.Headers.Location = location;
        return Task.CompletedTask;
    }

    /// <summary>ログインを始める。IdP へ送るだけで、こちらでは何も決めない</summary>
    static async Task Login(HttpContext http, Oidc oidc, Settings settings)
    {
        if (!oidc.Enabled)
        {
            await App.Plain(http, 404, "OIDC が設定されていません");
            return;
        }
        string url;
        Pending pending;
        try
        {
            (url, pending) = await oidc.Start(Oidc.RedirectUri(SiteOrigin(http, settings)), Oidc.SafeReturn(App.Query(http, "to")));
        }
        catch (Exception cause)
        {
            // IdP の設定 (discovery) を読めないとき。素の 500 では切り分けられない
            Console.Error.WriteLine($"[auth] ログインを始められませんでした: {Fetching.Describe(cause)}");
            await App.Plain(http, 502, $"ログインを始められませんでした: {cause.Message}");
            return;
        }
        http.Response.Headers.Append("set-cookie", App.SetCookie(PendingCookie(Https(http, settings)), pending.ToJson(), PendingTtl, Https(http, settings)));
        await Redirect(http, 302, url);
    }

    /// <summary>IdP から戻ってくるところ。state が合うことが「自分が始めたログイン」の証拠</summary>
    static async Task Callback(HttpContext http, Oidc oidc, Settings settings, Sessions sessions)
    {
        if (!oidc.Enabled)
        {
            await App.Plain(http, 404, "OIDC が設定されていません");
            return;
        }
        var https = Https(http, settings);
        var name = PendingCookie(https);
        var pending = Oidc.ReadPending(http.Request.Cookies[name]);
        http.Response.Headers.Append("set-cookie", DeleteCookie(http, settings, name));

        // 人が見る画面。何が起きたか読めないと、設定のどこが悪いのか追えない
        Task Failed(string message) => App.Plain(http, 403, $"ログインできませんでした: {message}");

        if (App.Query(http, "error") is { } error)
        {
            await Failed(ForeignJs.Trim($"{error} {App.Query(http, "error_description") ?? ""}"));
            return;
        }
        if (pending is null)
        {
            await Failed("ログインの途中の控えがありません。もう一度お試しください");
            return;
        }
        if (App.Query(http, "state") != pending.State)
        {
            await Failed("state が合いません");
            return;
        }
        if (App.Query(http, "code") is not { Length: > 0 } code)
        {
            await Failed("code がありません");
            return;
        }
        (string Subject, string Name) who;
        try
        {
            who = await oidc.Complete(code, Oidc.RedirectUri(SiteOrigin(http, settings)), pending);
        }
        catch (Exception cause)
        {
            Console.Error.WriteLine($"[auth] ログインを断りました: {Fetching.Describe(cause)}");
            await Failed(cause.Message);
            return;
        }
        var ttl = settings.Public ? AdminRoutes.SessionTtl : Sessions.Ttl;
        var session = sessions.Create(who.Subject, who.Name, ttl);
        Console.WriteLine($"[auth] ログイン: {(who.Name.Length > 0 ? who.Name : who.Subject)}");
        http.Response.Headers.Append("set-cookie", App.SetCookie(Sessions.CookieName(https), session.Id, ttl, https));
        await Redirect(http, 303, Oidc.SafeReturn(pending.To));
    }

    static string LoggedOut(bool open) => $"""<!doctype html><html lang="ja"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>sonae</title><p>ログアウトしました。<a href="/auth/login{(open ? $"?to={AdminRoutes.Path}" : "")}">もう一度ログインする</a></p></html>""";

    /// <summary>
    /// POST だけ。リンクを踏ませてログアウトさせられないように。
    /// ログインの画面へ送ると IdP がそのまま通してしまう (シングル サインオン) ので、ここで止まる
    /// </summary>
    static Task Logout(HttpContext http, Settings settings, Sessions sessions)
    {
        var name = Sessions.CookieName(Https(http, settings));
        sessions.Destroy(http.Request.Cookies[name]);
        // 関所が延ばした Cookie は書かない (同じ名前は消す Cookie だけにする)
        var others = http.Response.Headers.SetCookie.Where(c => c is not null && !c.StartsWith($"{name}=", StringComparison.Ordinal)).ToArray();
        http.Response.Headers.SetCookie = new Microsoft.Extensions.Primitives.StringValues([.. others, DeleteCookie(http, settings, name)]);
        http.Response.ContentType = "text/html; charset=utf-8";
        var bytes = System.Text.Encoding.UTF8.GetBytes(LoggedOut(settings.Public));
        http.Response.ContentLength = bytes.Length;
        return http.Response.Body.WriteAsync(bytes).AsTask();
    }
}
