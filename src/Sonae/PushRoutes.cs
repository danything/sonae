using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>
/// Web Push と Webhook の送り手。VAPID の鍵が無ければ Pusher は無い (機能を切る)。
/// Webhook は鍵が要らないので、いつもある
/// </summary>
public sealed class Notifiers
{
    public Pusher? Pusher { get; }
    public Webhooks Webhooks { get; }
    /// <summary>試しの通知の回数の制限</summary>
    public RateLimit PushTestLimit { get; } = RateLimit.PushTest();
    public RateLimit WebhookTestLimit { get; } = RateLimit.WebhookTest();

    public Notifiers(Database db, Settings settings, HttpClient http, Func<long>? now = null, SiteControls? controls = null, UsageStats? stats = null)
    {
        var (vapid, problem) = WebPush.FromEnv(settings.Env);
        if (problem is not null) Console.Error.WriteLine($"[push] {problem}。Web Push は切ります");
        Pusher = vapid is null ? null : new Pusher(db, vapid, http, now,
            settings.Public ? n => controls?.Sends(n) == false ? null : PublicMode.ForPush(n) : null)
        { Delivered = stats is null ? null : stats.Delivered };
        Webhooks = new Webhooks(db, http, settings.PublicOrigin, now);
    }

    /// <summary>
    /// 受けたものを Web Push と Webhook で知らせ始める。止める関数を返す。止める関数は、
    /// 知らせるのをやめてから、送っている途中のもの (送った控えを DB に書く) の終わりを待つ。
    /// 鍵が無ければ Web Push は切る
    /// </summary>
    public Func<Task> Start(Broker broker)
    {
        var pusher = Pusher;
        var sending = new System.Collections.Concurrent.ConcurrentDictionary<Task, byte>();
        void Send(Func<Task> send, string name)
        {
            var t = Run(send, name);
            sending.TryAdd(t, 0);
            _ = t.ContinueWith(done => sending.TryRemove(done, out _), TaskScheduler.Default);
        }
        var unpush = pusher is null ? null : broker.Subscribe(e => Send(() => pusher.HandleAsync(e), "push"));
        // 受けたものを Webhook (Discord・Slack など) にも送る (登録が無ければ何もしない)
        var unhook = broker.Subscribe(e => Send(() => Webhooks.HandleAsync(e), "webhook"));
        Console.WriteLine(pusher is not null
            ? "[push] Web Push を送ります"
            : "[push] VAPID の鍵 (VAPID_PRIVATE_JWK) が無いので、Web Push は切ってあります");
        return () =>
        {
            unpush?.Invoke();
            unhook();
            return Task.WhenAll(sending.Keys);
        };
    }

    static async Task Run(Func<Task> send, string name)
    {
        try
        {
            await send();
        }
        catch (Exception err)
        {
            Console.Error.WriteLine($"[{name}] 知らせられませんでした: {err.Message}");
        }
    }

    /// <summary>Web Push・Webhook の送った控えのうち古いものと、期限の過ぎたお出かけ先を捨てる (起動したときと 1 時間ごと)</summary>
    public void Prune()
    {
        Pusher?.PruneAway();
        Pusher?.Prune();
        Webhooks.Prune();
    }
}

/// <summary>
/// /api/push・/api/push/test・/api/webhooks・/api/webhooks/test (docs/design.md の 2.4)。
/// 答えは application/json の JSON。エラーは Accept に合わせて JSON {status, message} か HTML の画面
/// </summary>
public static partial class PushRoutes
{
    /// <summary>エラーの答え (投げて、Handle が答えにする)</summary>
    internal sealed class HttpError(int status, string message) : Exception(message)
    {
        public int Status { get; } = status;
    }

    public static void AddNotify(IServiceCollection services)
    {
        // Web Push と Webhook を送る HTTP。転送は追わない (受け付けた配信サービス・送り先の外へ送らない)。Cookie は送らない
        services.AddHttpClient("notify", Fetching.Named).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = false,
            UseCookies = false,
            // 1 本に載るのは 100 件ほどなので、足りなければ増やす
            EnableMultipleHttp2Connections = true,
        });
        services.AddSingleton(sp => new Notifiers(sp.GetRequiredService<Database>(), sp.GetRequiredService<Settings>(),
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("notify"),
            controls: sp.GetRequiredService<SiteControls>(), stats: sp.GetRequiredService<UsageStats>()));
    }

    /// <summary>道ごとの使えるメソッド (405 の allow に書く並び: GET POST PUT PATCH DELETE OPTIONS HEAD)</summary>
    public static readonly (string Path, string[] Methods)[] Routes =
    [
        ("/api/push", ["GET", "PUT", "DELETE", "HEAD"]),
        ("/api/push/away", ["PUT"]),
        ("/api/push/test", ["POST"]),
        ("/api/webhooks", ["GET", "POST", "PUT", "DELETE", "HEAD"]),
        ("/api/webhooks/test", ["POST"]),
    ];

    public static void Map(WebApplication app)
    {
        app.MapMethods("/api/push", ["GET", "HEAD"], (HttpContext http, Notifiers n) => Handle(http, () => PushGet(http, n)));
        app.MapMethods("/api/push", ["PUT"], (HttpContext http, Notifiers n, SiteControls c) => Handle(http, () => PushPut(http, n, c)));
        app.MapMethods("/api/push", ["DELETE"], (HttpContext http, Notifiers n) => Handle(http, () => PushDelete(http, n)));
        app.MapMethods("/api/push/away", ["PUT"], (HttpContext http, Notifiers n) => Handle(http, () => PushAway(http, n)));
        app.MapMethods("/api/push/test", ["POST"], (HttpContext http, Notifiers n) => Handle(http, () => PushTest(http, n)));
        app.MapMethods("/api/webhooks", ["GET", "HEAD"], (HttpContext http, Notifiers n) => Handle(http, () => WebhooksGet(http, n)));
        app.MapMethods("/api/webhooks", ["POST"], (HttpContext http, Notifiers n) => Handle(http, () => WebhooksPost(http, n)));
        app.MapMethods("/api/webhooks", ["PUT"], (HttpContext http, Notifiers n) => Handle(http, () => WebhooksPut(http, n)));
        app.MapMethods("/api/webhooks", ["DELETE"], (HttpContext http, Notifiers n) => Handle(http, () => WebhooksDelete(http, n)));
        app.MapMethods("/api/webhooks/test", ["POST"], (HttpContext http, Notifiers n) => Handle(http, () => WebhooksTest(http, n)));
        string[] all = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];
        foreach (var (path, methods) in Routes)
        {
            var others = all.Where(m => !methods.Contains(m)).ToArray();
            app.MapMethods(path, others, (HttpContext http) =>
                App.Text(http, 405, $"{http.Request.Method} method not allowed", ("allow", string.Join(", ", methods))));
        }
    }

    // --- 答えの形 ---

    /// <summary>JSON の答え (型は application/json。HEAD は本文を付けない)</summary>
    internal static Task Json(HttpContext http, Action<Utf8JsonWriter> write, int status = 200, params (string, string)[] headers)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Model.Json.Options.Encoder })) write(w);
        var bytes = ms.ToArray();
        var res = http.Response;
        res.StatusCode = status;
        res.ContentType = "application/json";
        res.ContentLength = bytes.Length;
        foreach (var (k, v) in headers) res.Headers[k] = v;
        return HttpMethods.IsHead(http.Request.Method) ? Task.CompletedTask : res.Body.WriteAsync(bytes).AsTask();
    }

    internal static async Task Handle(HttpContext http, Func<Task> handler)
    {
        try
        {
            await handler();
        }
        catch (HttpError e)
        {
            await Error(http, e.Status, e.Message);
        }
    }

    /// <summary>エラーの答え。Accept が JSON を選べば {status, message}、ほかは既定のエラーの画面</summary>
    internal static Task Error(HttpContext http, int status, string message)
    {
        var res = http.Response;
        res.StatusCode = status;
        if (Negotiate(App.HeaderOf(http.Request)("accept") is { Length: > 0 } a ? a : "text/html") == "application/json")
        {
            res.ContentType = "application/json;charset=utf-8";
            var sent = Json(http, w =>
            {
                w.WriteStartObject();
                w.WriteNumber("status", status);
                w.WriteString("message", message);
                w.WriteEndObject();
            }, status, ("content-type", "application/json;charset=utf-8"));
            // HEAD では Content-Length を付けない (Json と違う)
            if (HttpMethods.IsHead(http.Request.Method)) res.ContentLength = null;
            return sent;
        }
        var page = ErrorPage(status.ToString(System.Globalization.CultureInfo.InvariantCulture), message.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal));
        var bytes = Encoding.UTF8.GetBytes(page);
        res.ContentType = "text/html; charset=utf-8";
        // HEAD では Content-Length を付けない
        if (HttpMethods.IsHead(http.Request.Method)) return Task.CompletedTask;
        res.ContentLength = bytes.Length;
        return res.Body.WriteAsync(bytes).AsTask();
    }

    /// <summary>Accept から application/json と text/html のどちらを選ぶか。どちらも合わなければ null</summary>
    internal static string? Negotiate(string accept)
    {
        var parts = new List<(string Type, string Sub, double Q, int I)>();
        var i = 0;
        foreach (var str in accept.Split(','))
        {
            var m = AcceptPart().Match(str);
            if (m.Success)
            {
                var q = m.Groups[3].Success ? (JsNumber.TryParse(m.Groups[3].Value, out var v) ? v : double.NaN) : 1;
                parts.Add((m.Groups[1].Value, m.Groups[2].Value, q, i));
            }
            i++;
        }
        parts.Sort((a, b) =>
        {
            if (a.Q != b.Q) return b.Q.CompareTo(a.Q);
            if ((a.Sub == "*") != (b.Sub == "*")) return a.Sub == "*" ? 1 : -1;
            if ((a.Type == "*") != (b.Type == "*")) return a.Type == "*" ? 1 : -1;
            return a.I - b.I;
        });
        string? accepted = null;
        var min = int.MaxValue;
        foreach (var mime in new[] { "application/json", "text/html" })
        {
            var (type, sub) = (mime.Split('/')[0], mime.Split('/')[1]);
            var p = parts.FindIndex(x => (x.Type == type || x.Type == "*") && (x.Sub == sub || x.Sub == "*"));
            if (p != -1 && p < min)
            {
                accepted = mime;
                min = p;
            }
        }
        return accepted;
    }

    [GeneratedRegex(@"^[ \t]*([^/ \t]+)/([^; \t]+)[ \t]*(?:;[ \t]*q=([0-9.]+))?")]
    private static partial Regex AcceptPart();

    /// <summary>既定のエラーの画面。message は HTML に逃がしたもの</summary>
    static string ErrorPage(string status, string message) => $$"""
        <!doctype html>
        <html lang="en">
        	<head>
        		<meta charset="utf-8" />
        		<title>{{message}}</title>

        		<style>
        			body {
        				--bg: white;
        				--fg: #222;
        				--divider: #ccc;
        				background: var(--bg);
        				color: var(--fg);
        				font-family:
        					system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Oxygen, Ubuntu,
        					Cantarell, 'Open Sans', 'Helvetica Neue', sans-serif;
        				display: flex;
        				align-items: center;
        				justify-content: center;
        				height: 100vh;
        				margin: 0;
        			}

        			.error {
        				display: flex;
        				align-items: center;
        				max-width: 32rem;
        				margin: 0 1rem;
        			}

        			.status {
        				font-weight: 200;
        				font-size: 3rem;
        				line-height: 1;
        				position: relative;
        				top: -0.05rem;
        			}

        			.message {
        				border-left: 1px solid var(--divider);
        				padding: 0 0 0 1rem;
        				margin: 0 0 0 1rem;
        				min-height: 2.5rem;
        				display: flex;
        				align-items: center;
        			}

        			.message h1 {
        				font-weight: 400;
        				font-size: 1em;
        				margin: 0;
        			}

        			@media (prefers-color-scheme: dark) {
        				body {
        					--bg: #222;
        					--fg: #ddd;
        					--divider: #666;
        				}
        			}
        		</style>
        	</head>
        	<body>
        		<div class="error">
        			<span class="status">{{status}}</span>
        			<div class="message">
        				<h1>{{message}}</h1>
        			</div>
        		</div>
        	</body>
        </html>

        """;

    // --- 要求の読み方 ---

    /// <summary>ログインした人 (信頼するネットワークの人も) の subject。無ければ 401 (関所の内側なので、ふつうは来ない)</summary>
    static string SubjectOf(HttpContext http) =>
        http.Items[typeof(User)] is User u ? u.Subject : throw new HttpError(401, "login required");

    /// <summary>本文の JSON のオブジェクト (配列も JS ではオブジェクト)。読めなければ 400。jsonOnly なら、Content-Type が JSON でないと 415</summary>
    internal static async Task<JsonElement> JsonBody(HttpContext http, bool jsonOnly = false)
    {
        if (jsonOnly && !(App.HeaderOf(http.Request)("content-type") ?? "").StartsWith("application/json", StringComparison.Ordinal))
            throw new HttpError(415, "JSON の本文が要ります");
        try
        {
            using var doc = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
            if (doc.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array) return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            // 下で 400
        }
        throw new HttpError(400, "JSON の本文が要ります");
    }

    internal static JsonElement? Prop(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) ? v : null;

    /// <summary>試しの通知を続けて送ったときの 429。wait は送れるようになるまでの秒数</summary>
    static Task TooSoon(HttpContext http, long wait) => Json(http, w =>
    {
        w.WriteStartObject();
        w.WriteString("message", $"試しの通知は続けて送れません。{wait} 秒後に送れます");
        w.WriteEndObject();
    }, 429, ("retry-after", wait.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>試しの通知の中身 (Web Push と Webhook で見出しを同じにする)</summary>
    static PushPayload TestPayload(string body) => new("sonae の試しの通知", body, "test", "/", true, false, Time.NowMs());

    static Task Result(HttpContext http, string name, Action<Utf8JsonWriter> value) => Json(http, w =>
    {
        w.WriteStartObject();
        w.WritePropertyName(name);
        value(w);
        w.WriteEndObject();
    });

    // --- /api/push ---

    static Pusher PusherOr404(Notifiers n) => n.Pusher ?? throw new HttpError(404, "Web Push は切ってあります (VAPID の鍵がありません)");

    static bool IsPublic(HttpContext http) => http.RequestServices.GetRequiredService<Settings>().Public;

    /// <summary>
    /// 購読の持ち主。公開モードは人が分からないので、endpoint そのもの (推せない長い URL で、知っているのはその端末だけ)
    /// </summary>
    static string OwnerOf(HttpContext http, string endpoint) => IsPublic(http) ? endpoint : SubjectOf(http);

    /// <summary>この人の購読の一覧と、公開鍵。endpoint は自分のブラウザの購読を見分けるのに使う。公開モードは公開鍵だけ</summary>
    static Task PushGet(HttpContext http, Notifiers n)
    {
        var subject = IsPublic(http) ? null : SubjectOf(http);
        var p = n.Pusher;
        if (p is null) return Result(http, "enabled", w => w.WriteBooleanValue(false));
        var subs = subject is null ? [] : p.List(subject);
        return Json(http, w =>
        {
            w.WriteStartObject();
            w.WriteBoolean("enabled", true);
            w.WriteString("publicKey", p.Vapid.PublicKey);
            w.WriteStartArray("subscriptions");
            foreach (var s in subs)
            {
                w.WriteStartObject();
                w.WriteString("endpoint", s.Endpoint);
                w.WriteString("label", s.Label);
                w.WritePropertyName("prefs");
                PushPrefsJson.Write(w, s.Prefs);
                w.WriteNumber("createdAt", s.CreatedAt);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    /// <summary>登録・条件の更新。{ subscription: PushSubscription.toJSON(), prefs, label }</summary>
    static async Task PushPut(HttpContext http, Notifiers n, SiteControls controls)
    {
        var open = IsPublic(http);
        if (!open) SubjectOf(http);
        var p = PusherOr404(n);
        var b = await JsonBody(http);
        var sub = WebPush.ParseSubscription(Prop(b, "subscription")) ?? throw new HttpError(400, "購読の形式が違うか、対応していない配信サービスです");
        var label = !open && Prop(b, "label") is { ValueKind: JsonValueKind.String } l ? l.GetString()! : "";
        var prefs = PushPrefsJson.Normalize(Prop(b, "prefs"));
        if (open)
        {
            prefs = PublicMode.Keep(prefs);
            // 初めての宛先には先に 1 つ送り、届くものだけを預かる (作り物の宛先をためない)
            var known = p.Has(sub.Endpoint);
            if (!known && !controls.Now.Push) throw new HttpError(503, "いまは通知を止めています。しばらくしてからもう一度登録してください");
            if (!known)
                switch (await p.SendAsync(sub, TestPayload("このブラウザに通知が届きます。"), 60, "normal"))
                {
                    case "gone": throw new HttpError(400, "この宛先には届きません。もう一度登録してください");
                    case "error": throw new HttpError(502, "配信サービスが通知を受け付けませんでした");
                }
        }
        switch (p.Save(OwnerOf(http, sub.Endpoint), sub, prefs, label))
        {
            case "full": throw new HttpError(409, "登録できるブラウザの数の上限です。使っていないものを解除してください");
            case "other": throw new HttpError(409, "ほかの人が登録した購読です");
        }
        await Result(http, "ok", w => w.WriteBooleanValue(true));
    }

    /// <summary>解除。{ endpoint }。自分の購読だけ消せる</summary>
    static async Task PushDelete(HttpContext http, Notifiers n)
    {
        if (!IsPublic(http)) SubjectOf(http);
        var p = PusherOr404(n);
        var b = await JsonBody(http);
        if (Prop(b, "endpoint") is not { ValueKind: JsonValueKind.String } ep) throw new HttpError(400, "endpoint が要ります");
        var ok = p.Remove(OwnerOf(http, ep.GetString()!), ep.GetString()!);
        await Result(http, "ok", w => w.WriteBooleanValue(ok));
    }

    /// <summary>お出かけ先。{ endpoint, place, until } (place が null なら消す)。受けるのは市町村と、そこから引いた地域だけ</summary>
    static async Task PushAway(HttpContext http, Notifiers n)
    {
        var subject = SubjectOf(http);
        var p = PusherOr404(n);
        var b = await JsonBody(http);
        if (Prop(b, "endpoint") is not { ValueKind: JsonValueKind.String } ep) throw new HttpError(400, "endpoint が要ります");
        var place = Prop(b, "place");
        var home = PushPrefsJson.ReadPlace(place);
        if (home is null && place is not { ValueKind: JsonValueKind.Null }) throw new HttpError(400, "お出かけ先を読めません");
        var until = Prop(b, "until") is { ValueKind: JsonValueKind.Number } u && u.TryGetInt64(out var t) ? t : 0;
        if (home is not null && until <= Time.NowMs()) throw new HttpError(400, "期限を読めません");
        if (!p.SetAway(subject, ep.GetString()!, home, until)) throw new HttpError(404, "このブラウザは登録されていません");
        await Result(http, "ok", w => w.WriteBooleanValue(true));
    }

    /// <summary>試しの通知を、自分のブラウザの購読に 1 つ送る。{ endpoint }。1 人 10 分に 5 回まで</summary>
    static async Task PushTest(HttpContext http, Notifiers n)
    {
        var subject = SubjectOf(http);
        var p = PusherOr404(n);
        var b = await JsonBody(http);
        var endpoint = Prop(b, "endpoint") is { ValueKind: JsonValueKind.String } ep ? ep.GetString() : null;
        var sub = p.List(subject).FirstOrDefault(s => s.Endpoint == endpoint) ?? throw new HttpError(404, "このブラウザは登録されていません");
        var wait = n.PushTestLimit.Take(subject);
        if (wait > 0)
        {
            await TooSoon(http, wait);
            return;
        }
        var result = await p.SendAsync(sub, TestPayload("このブラウザに通知が届きます。"), 60, "normal");
        await Result(http, "result", w => w.WriteStringValue(result));
    }

    // --- /api/webhooks (URL は秘密なので、一覧にはホストだけを返す。本文は JSON だけ受ける) ---

    /// <summary>この人の Webhook の一覧 (ホストと直近の結果だけ)</summary>
    static Task WebhooksGet(HttpContext http, Notifiers n)
    {
        var subject = SubjectOf(http);
        var hooks = n.Webhooks.List(subject);
        return Json(http, w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("webhooks");
            foreach (var h in hooks)
            {
                w.WriteStartObject();
                w.WriteNumber("id", h.Id);
                w.WriteString("host", Webhooks.HostOf(h.Url));
                w.WriteNumber("createdAt", h.CreatedAt);
                if (h.LastStatus is null) w.WriteNull("lastStatus");
                else w.WriteString("lastStatus", h.LastStatus);
                if (h.LastSentAt is { } at) w.WriteNumber("lastSentAt", at);
                else w.WriteNull("lastSentAt");
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    /// <summary>足す。{ url, prefs }。条件は「通知」の条件</summary>
    static async Task WebhooksPost(HttpContext http, Notifiers n)
    {
        var subject = SubjectOf(http);
        var b = await JsonBody(http, true);
        var url = Prop(b, "url") is { ValueKind: JsonValueKind.String } u ? Sources.ForeignJs.Trim(u.GetString()!) : "";
        if (!Webhooks.ValidUrl(url)) throw new HttpError(400, "http か https の URL を入れてください");
        var id = n.Webhooks.Add(subject, url, PushPrefsJson.Normalize(Prop(b, "prefs")))
            ?? throw new HttpError(409, "Webhook の数の上限です。使っていないものを解除してください");
        await Result(http, "id", w => w.WriteNumberValue(id));
    }

    /// <summary>この人の Webhook 全部の条件を替える。{ prefs }</summary>
    static async Task WebhooksPut(HttpContext http, Notifiers n)
    {
        var subject = SubjectOf(http);
        var b = await JsonBody(http, true);
        var count = n.Webhooks.SetPrefs(subject, PushPrefsJson.Normalize(Prop(b, "prefs")));
        await Result(http, "count", w => w.WriteNumberValue(count));
    }

    /// <summary>解除。{ id }。自分の Webhook だけ消せる</summary>
    static async Task WebhooksDelete(HttpContext http, Notifiers n)
    {
        var subject = SubjectOf(http);
        var b = await JsonBody(http, true);
        if (Prop(b, "id") is not { ValueKind: JsonValueKind.Number } id) throw new HttpError(400, "id が要ります");
        // 整数でない id は、どの行にも当たらない
        var ok = id.TryGetInt64(out var v) && n.Webhooks.Remove(subject, v);
        await Result(http, "ok", w => w.WriteBooleanValue(ok));
    }

    /// <summary>試しの通知を、自分の Webhook に 1 つ送る。{ id }。返すのは結果だけで、相手の本文は返さない</summary>
    static async Task WebhooksTest(HttpContext http, Notifiers n)
    {
        var subject = SubjectOf(http);
        var b = await JsonBody(http, true);
        long? id = Prop(b, "id") is { ValueKind: JsonValueKind.Number } x && x.TryGetInt64(out var v) ? v : null;
        var hook = n.Webhooks.List(subject).FirstOrDefault(w => w.Id == id) ?? throw new HttpError(404, "この Webhook は登録されていません");
        var wait = n.WebhookTestLimit.Take(subject);
        if (wait > 0)
        {
            await TooSoon(http, wait);
            return;
        }
        var result = await n.Webhooks.SendAsync(hook, TestPayload("この Webhook に通知が届きます。"));
        await Result(http, "result", w => w.WriteStringValue(result));
    }
}
