using System.Collections.Frozen;

namespace Sonae;

/// <summary>
/// 公開モードの管理画面 (docs/design.md の 2.16)。OIDC を設定した公開モードにだけある。
/// どの道も <see cref="Map(WebApplication)"/> の中の Guarded を通り、ログインしていない人とほかのサイトからの書き込みを断る
/// </summary>
public static class AdminRoutes
{
    public const string Path = "/admin";

    /// <summary>管理のログインの寿命 (秒)。役割を外した人が長く残らないよう 12 時間で切り、延ばさない</summary>
    public const long SessionTtl = 12 * 60 * 60;

    static readonly FrozenSet<string> Read = new[] { Path, "/auth/login", "/auth/callback" }.ToFrozenSet();
    static readonly FrozenSet<string> Write = new[] { $"{Path}/notice", $"{Path}/switch", "/auth/logout" }.ToFrozenSet();

    /// <summary>公開モードで開ける管理の道か (<see cref="PublicGate"/> が聞く)</summary>
    public static bool Opens(HttpContext http, string path) =>
        http.RequestServices.GetRequiredService<Settings>().Admin && http.Request.Method switch
        {
            "GET" or "HEAD" => Read.Contains(path),
            "POST" => Write.Contains(path),
            _ => false,
        };

    public static void AddAdmin(IServiceCollection services)
    {
        services.AddSingleton<SiteControls>();
        services.AddSingleton<UsageStats>();
        services.AddHostedService(sp => sp.GetRequiredService<UsageStats>());
    }

    public static void Map(WebApplication app)
    {
        void Guarded(string path, string[] methods, Func<HttpContext, string, Task> run) => app.MapMethods(path, methods, (RequestDelegate)(async http =>
        {
            if (Who(http) is not { } who)
            {
                // 画面の読み込みだけログインへ送る
                if (HttpMethods.IsGet(http.Request.Method) && http.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal))
                    http.Response.Redirect($"/auth/login?to={Path}");
                else await App.Plain(http, 401, "ログインしてください");
                return;
            }
            if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && !SameOrigin(http))
            {
                await App.Plain(http, 403, "ほかのサイトからの書き込みは受けません");
                return;
            }
            await run(http, who);
        }));

        Guarded(Path, ["GET", "HEAD"], async (http, who) =>
        {
            var html = await Slices.Markup.Render(Slices.Admin.Create(AdminView.Of(http.RequestServices, who)));
            http.Response.ContentType = "text/html; charset=utf-8";
            http.Response.Headers["Referrer-Policy"] = "same-origin";
            var bytes = System.Text.Encoding.UTF8.GetBytes(html);
            http.Response.ContentLength = bytes.Length;
            if (!HttpMethods.IsHead(http.Request.Method)) await http.Response.Body.WriteAsync(bytes);
        });
        Guarded($"{Path}/notice", ["POST"], async (http, who) =>
        {
            if (await Form(http) is not { } form) return;
            var controls = http.RequestServices.GetRequiredService<SiteControls>();
            var on = form["on"] == "true";
            if (controls.SetNotice(who, form["text"].ToString(), on) is { } problem) await App.Plain(http, 400, problem);
            else Back(http);
        });
        Guarded($"{Path}/switch", ["POST"], async (http, who) =>
        {
            if (await Form(http) is not { } form) return;
            if (form["on"].ToString() is not ("true" or "false") || !http.RequestServices.GetRequiredService<SiteControls>().Set(who, form["name"].ToString(), form["on"] == "true"))
                await App.Plain(http, 400, "切り替えられないものです");
            else Back(http);
        });
    }

    /// <summary>ログインしている人の名前。役割は <see cref="Oidc"/> がログインのときに確かめてあり、持たない人の控えは作らない</summary>
    static string? Who(HttpContext http)
    {
        var name = Sessions.CookieName(App.RequestOrigin(http, http.RequestServices.GetRequiredService<Settings>()).StartsWith("https:", StringComparison.Ordinal));
        return http.RequestServices.GetRequiredService<Sessions>().Find(http.Request.Cookies[name], extend: false) is { } s ? s.Name.Length > 0 ? s.Name : s.Subject : null;
    }

    /// <summary>この画面から送ったものか。ブラウザは POST にいつも Origin を付けるので、無いものも断る</summary>
    static bool SameOrigin(HttpContext http)
    {
        var header = App.HeaderOf(http.Request);
        return header("origin") == App.RequestOrigin(http, http.RequestServices.GetRequiredService<Settings>()) && header("sec-fetch-site") is null or "same-origin";
    }

    static async Task<IFormCollection?> Form(HttpContext http)
    {
        try
        {
            if (http.Request.HasFormContentType) return await http.Request.ReadFormAsync(http.RequestAborted);
        }
        catch (Exception e) when (e is InvalidDataException or BadHttpRequestException)
        {
            // 下で 400
        }
        await App.Plain(http, 400, "本文を読めません");
        return null;
    }

    static void Back(HttpContext http)
    {
        http.Response.StatusCode = StatusCodes.Status303SeeOther;
        http.Response.Headers.Location = Path;
    }
}
