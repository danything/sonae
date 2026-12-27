using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.OutputCaching;
using Sonae.Model;

namespace Sonae;

/// <summary>
/// 画面 (`/`) と、そのデータ (`/api/page`)。データは `user`・`snapshot` と選んだもの。
/// 画面は本文に同じ JSON を埋め込み、選び直しと取り直しは `/api/page?<同じ query>` を読む。
/// 一覧や詳しい内容は画面の値 (Views.cs) から Razor (Slices/) が描き、TS は view=1 の値で埋め直す (src/web/bind.ts)
/// </summary>
public static class PageRoutes
{
    const string OfficePrefix = Format.OfficePrefix;

    public static void Map(WebApplication app)
    {
        app.MapMethods("/", ["GET", "HEAD"], async Task<IResult> (HttpContext http, Store store, Receiver receiver, Relay relay, Settings settings, WebAssets assets, TimeProvider time, Speech speech) =>
        {
            using var turn = await Turn(http, settings);
            var page = Read(http, store, settings, time, receiver, relay);
            speech.Voice?.Open(Spoken(page, store));
            var slice = Page(new PageModel(assets, http.Items[typeof(User)] as User, Data(http, page, store, receiver, relay))
            {
                Public = settings.Public,
                Site = page.Shared?.Site,
                View = Views.Of(page.View),
                // いま出ている緊急地震速報の箱は、最初の HTML では描かない (JS 無しでも同じ形)
                Detail = Views.Detail(page.View, DetailSources(store, page.View, _ => false)),
            });
            // 細切れに書き出すと圧縮が効かない (br では gzip より大きくなる) ので、公開モードではまとめて書く
            return settings.Public ? Results.Bytes(Encoding.UTF8.GetBytes(await Slices.Markup.Render(slice)), "text/html; charset=utf-8") : slice;
        });
        app.MapMethods("/api/page", ["GET", "HEAD"], async (HttpContext http, Store store, Receiver receiver, Relay relay, Settings settings, WebAssets assets, TimeProvider time, Speech speech) =>
        {
            http.Response.ContentType = "application/json";
            http.Response.Headers.CacheControl = "private, no-store";
            byte[] bytes;
            using (await Turn(http, settings))
            {
                var page = Read(http, store, settings, time, receiver, relay);
                speech.Voice?.Open(Spoken(page, store));
                var json = Data(http, page, store, receiver, relay, common: page.Shared is null);
                // view=1: 画面の値 (view) と詳しい内容の HTML (detail) を足す。選び直しと SSE の後に TS が読む (src/web/bind.ts で埋める)
                if (WebUrl.ParseQuery(App.RawTarget(http).Query).Any(p => p.Key == "view" && p.Value == "1"))
                    json = $"{json[..^1]},\"view\":{Views.Write(LiveView(page, store))},\"detail\":{Str(Detail(page, store, assets))}}}";
                bytes = Encoding.UTF8.GetBytes(json);
            }
            http.Response.ContentLength = bytes.Length;
            if (!HttpMethods.IsHead(http.Request.Method)) await http.Response.Body.WriteAsync(bytes);
        });
        // 公開モードで、誰が見ても同じ分。`/api/page` の lastSeq を seq に付けて読むので、CDN が 1 分覚えても、新しいものが来れば URL が変わる
        if (app.Services.GetRequiredService<Settings>().Public)
            app.MapMethods("/api/snapshot", ["GET", "HEAD"], (HttpContext http, SharedPage shared) =>
            {
                var now = shared.Get();
                // まだ無い番号の答えを覚えさせない (その番号になったときに、古いものが返る)
                bool Known(string name, long have) => long.TryParse(http.Request.Query[name], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= have;
                var early = !Known("seq", now.LastSeq) || (http.Request.Query.ContainsKey("site") && !Known("site", now.Site.Rev));
                if (early && http.Features.Get<IOutputCacheFeature>() is { } cache) cache.Context.AllowCacheStorage = false;
                http.Response.Headers.CacheControl = early ? "no-store" : "public, max-age=60, no-transform";
                return Results.Bytes(Encoding.UTF8.GetBytes($"{{{now.Snapshot}}}"), "application/json");
            });
    }

    /// <summary>公開モードで画面を組む順番 (<see cref="SharedPage.Enter"/>)。家族用は待たない</summary>
    static async Task<IDisposable?> Turn(HttpContext http, Settings settings) =>
        settings.Public ? await http.RequestServices.GetRequiredService<SharedPage>().Enter(http.RequestAborted) : null;

    /// <summary>ブラウザに渡す緊急地震速報。公開モードでは、いま出ているものだけを画面に要る項目で渡す
    /// (終わったものは、一覧をサーバーが描き、選んだ 1 つは eew で渡すので、要らない)</summary>
    static string EewsOf(ViewInput view, IReadOnlyList<Eew> eews) =>
        Arr(view.Public ? eews.Where(ActiveOf(view)).Select(PublicMode.Slim) : eews);

    /// <summary>画面の slice (型は text/html)。model.Data が無ければ 404 の画面</summary>
    public static RazorSlices.RazorSlice Page(PageModel model)
    {
        var slice = Slices.Page.Create(model);
        slice.ContentType = "text/html";
        if (model.Data is null) slice.StatusCode = StatusCodes.Status404NotFound;
        return slice;
    }

    /// <summary>画面が開いた後の値 (view=1)。いま出ている緊急地震速報を入れ、スマホの形の地図のタブの dock (選んだもの) を足す</summary>
    internal static PageView LiveView(PageRead page, Store store)
    {
        var v = page.View with { Live = true };
        var (selected, quake) = Views.Dock(v, DetailSources(store, v, ActiveOf(v)));
        return Views.Of(v) with { DockSelected = selected, DockQuake = quake };
    }

    /// <summary>いま出ている緊急地震速報か (通常の報で、出てから 3 分)</summary>
    internal static Func<Eew, bool> ActiveOf(ViewInput v) =>
        e => v.Eews.Any(x => x.EventId == e.EventId && x.Status == "normal" && v.Now - Sources.Time.Parse(x.UpdatedAt) < Views.EewShowMs);

    /// <summary>view.ts の readView の選んだもの (query で最初に値のある種類)</summary>
    internal static (string Kind, string Id)? Selected(IReadOnlyList<KeyValuePair<string, string>> query)
    {
        foreach (var (kind, key) in Format.Kinds)
        {
            // URLSearchParams.get は最初の値
            var hit = query.FirstOrDefault(p => p.Key == key);
            if (hit.Key is not null && hit.Value.Length > 0) return (kind, hit.Value);
        }
        return null;
    }

    /// <summary>
    /// 府県予報区の報 (種別ごと) から、警報・注意報が全部解除されたと分かるか (model.ts の liftedOffice)。
    /// 分からない・まだ出ていれば null。分かれば `{"office":…,"reportedAt":…}`
    /// </summary>
    internal static string? LiftedOffice(IReadOnlyList<WeatherWarning> ws) =>
        LiftedOfficeOf(ws) is { } l
            ? $"{{\"office\":{{\"code\":{Str(l.Office.Code)},\"name\":{Str(l.Office.Name)}}},\"reportedAt\":{Str(l.ReportedAt)}}}"
            : null;

    /// <summary>LiftedOffice の値の形</summary>
    internal static LiftedOffice? LiftedOfficeOf(IReadOnlyList<WeatherWarning> ws)
    {
        var normal = ws.Where(w => w.Status == "normal").ToList();
        if (normal.Count == 0 || normal.Any(w => w.Areas.Count > 0)) return null;
        var reportedAt = normal.Aggregate(normal[0].ReportedAt, (t, w) => Sources.Time.Parse(w.ReportedAt) > Sources.Time.Parse(t) ? w.ReportedAt : t);
        return new LiftedOffice(normal[0].Office, reportedAt);
    }

    static string Str(string s) => $"\"{JsonEncodedText.Encode(s, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).Value}\"";

    static string Arr<T>(IEnumerable<T> items) => $"[{string.Join(",", items.Select(Json.Write))}]";

    static string OrNull<T>(T? item) where T : class => item is null ? "null" : Json.Write(item);

    /// <summary>画面のデータと値の材料を Store から 1 回で読む</summary>
    internal static PageRead Read(HttpContext http, Store store, Settings settings, TimeProvider time, Receiver? receiver = null, Relay? relay = null)
    {
        // view=1 は /api/page の読み方の印で、画面の query ではない (行や「出典と注意」のリンクに入れない)
        // only・find・home・now は TS が足す端末に覚えるものと端末の時計 (ClientPrefs)。これも画面の query ではない
        var controls = http.RequestServices.GetRequiredService<SiteControls>();
        var (query, client) = ClientPrefs.Split([.. WebUrl.ParseQuery(App.RawTarget(http).Query).Where(p => p.Key != "view" && !(settings.Public && p.Key is "seq" or "site")
            // 緊急地震速報を止めている間は、リンクで開いても選んでいないのと同じにする
            && (controls.Now.Eew || p.Key != "eew"))]);
        var shared = settings.Public ? http.RequestServices.GetRequiredService<SharedPage>().Get() : null;
        var view = (shared?.View ?? Stored(store, settings)) with
        {
            Query = query,
            // 端末の時計 (view=1 で TS が足す) があればそれで「いま出ている」を決める
            Now = client.Now ?? Sources.Time.NowMs(time),
            Statuses = receiver?.Statuses() ?? [],
            Relay = relay?.Statuses() ?? [],
            PickedAt = PickedAt(store, Selected(query)),
            Client = client,
        };
        return new PageRead(Selected(query), view, shared);
    }

    /// <summary>誰が見ても同じ材料 (Store の分。ほかは空)</summary>
    internal static ViewInput Stored(Store store, Settings settings)
    {
        var training = settings.Env("SONAE_TRAINING")?.Trim() == "on";
        return new ViewInput
        {
            Quakes = store.Quakes(100),
            Tsunamis = store.Tsunamis(20),
            Eews = store.Eews(20),
            EewHistory = store.Eews(50, training),
            Training = training,
            Volcanoes = store.Volcanoes(50),
            Advisories = store.Advisories(50),
            ForeignQuakes = store.ForeignQuakes(100),
            LongPeriods = store.LongPeriods(50),
            // 解除された市町村等 (released) は通知にだけ使うので、画面には渡さない (大きさを抑える)
            Warnings = [.. store.CurrentWarnings().Where(w => w.Areas.Count > 0).Select(w => w with { Released = [] })],
            WeatherInfos = store.WeatherInfos(100),
            Query = [],
            Now = 0,
            Statuses = [],
            Relay = [],
            VolcanoLevels = store.VolcanoLevels(),
            Outlooks = store.Outlooks(),
            Public = settings.Public,
        };
    }

    /// <summary>
    /// 選んだもの (詳しい内容の「読み上げを聞く」が読むもの)。府県予報区は出ている種別ごとの報。
    /// 続報が別の id になる火山と気象の報は、画面が新しいほうを読む (src/lib/listen.ts の newest) ので、続きになりうる報も入れる
    /// </summary>
    internal static List<NoticeEvent> Spoken(PageRead page, Store store)
    {
        if (page.Selected is not var (kind, id)) return [];
        static List<NoticeEvent> Of(string type, params IEnumerable<object?> data) => [.. data.OfType<object>().Select(d => new NoticeEvent(type, d))];
        switch (kind)
        {
            case "quake":
                return Of("quake", store.Quake(id));
            case "tsunami":
                return Of("tsunami", store.Tsunami(id));
            case "eew":
                return Of("eew", store.Eew(id));
            case "info":
                return Of("advisory", store.Advisory(id));
            case "volcano":
                return store.Volcano(id) is { } v
                    ? Of("volcano", [v, .. page.View.Volcanoes.Where(x => x.Volcanoes.Any(a => v.Volcanoes.Any(b => a.Code == b.Code)))])
                    : [];
            case "weather" when id.StartsWith(OfficePrefix, StringComparison.Ordinal):
                return Of("warning", page.View.Warnings.Where(w => w.Office.Code == id[OfficePrefix.Length..]));
            case "weather":
                return store.WeatherInfo(id) is { } i
                    ? Of("weather", [i, .. page.View.WeatherInfos.Where(x => x.Kind == i.Kind && x.Series == i.Series)])
                    : [];
            default:
                return [];
        }
    }

    /// <summary>選んだものの時刻 (カレンダーの選んだ日に使う)。府県予報区は引かない</summary>
    static string? PickedAt(Store store, (string Kind, string Id)? selected) => selected is not { } s ? null : s.Kind switch
    {
        "quake" => store.Quake(s.Id) is { } q ? Views.QuakeTime(q) : null,
        "tsunami" => store.Tsunami(s.Id)?.IssuedAt,
        "eew" => (store.Eew(s.Id) ?? store.Eew(s.Id, "training") ?? store.Eew(s.Id, "test"))?.IssuedAt,
        "volcano" => store.Volcano(s.Id) is { } x ? x.EventTime ?? x.ReportedAt : null,
        "weather" when !s.Id.StartsWith(OfficePrefix, StringComparison.Ordinal) => store.WeatherInfo(s.Id)?.ReportedAt,
        "info" => store.Advisory(s.Id)?.ReportedAt,
        "foreign" => store.ForeignQuake(s.Id)?.OriginTime,
        _ => null,
    };

    /// <summary>
    /// 詳しい内容の HTML (Slices/Details/Pane.cshtml。選んでいなければ空)。選び直しと SSE の後に TS が入れ物の中身を差し替える。
    /// いま出ている緊急地震速報は、画面の Live と同じく最後の報から 3 分の間 (訓練・試験を除く。src/lib/eew.ts の activeEews)
    /// </summary>
    internal static string Detail(PageRead page, Store store, WebAssets assets)
    {
        var detail = Views.Detail(page.View, DetailSources(store, page.View, ActiveOf(page.View)) with
        {
            TyphoonProbability = store.TyphoonProbability,
            ProbabilityArea = assets.ProbabilityArea,
        });
        // 詳しい内容の slice は await を持たず同期で描き終わるので、ここで待っても塞がない (非同期の部品を入れるなら呼び手ごと async に)
        return detail is null ? "" : Slices.Markup.Render(Slices.Details.Pane.Create(detail)).GetAwaiter().GetResult();
    }

    /// <summary>詳しい内容の材料のうち、Store から引くもの (Data の引き当てと同じ)</summary>
    internal static DetailSources DetailSources(Store store, ViewInput view, Func<Eew, bool> active) => new()
    {
        Quake = store.Quake,
        LongPeriod = q => q.EventId is { Length: > 0 } ev ? store.LongPeriodOf(ev, q.Status) : null,
        Tsunami = store.Tsunami,
        // 訓練・試験は SONAE_TRAINING がオフでも、リンクで開けば出す (docs/design.md の 2.2)
        Eew = id => store.Eew(id) ?? store.Eew(id, "training") ?? store.Eew(id, "test"),
        Volcano = store.Volcano,
        Foreign = store.ForeignQuake,
        Advisory = store.Advisory,
        WeatherInfo = store.WeatherInfo,
        Lifted = code => LiftedOfficeOf(store.OfficeWarnings(code)),
        Outlooks = view.Outlooks,
        Active = active,
    };

    /// <summary>Data の snapshot のうち、Store から読んだもの (外の {} は付けない)</summary>
    internal static string Snapshot(ViewInput v, long lastSeq)
    {
        var sb = new StringBuilder();
        sb.Append("\"lastSeq\":").Append(lastSeq);
        sb.Append(",\"eews\":").Append(EewsOf(v, v.Eews));
        sb.Append(",\"quakes\":").Append(Arr(v.Quakes));
        sb.Append(",\"tsunamis\":").Append(Arr(v.Tsunamis));
        sb.Append(",\"advisories\":").Append(Arr(v.Advisories));
        sb.Append(",\"foreignQuakes\":").Append(Arr(v.ForeignQuakes));
        sb.Append(",\"volcanoes\":").Append(Arr(v.Volcanoes));
        sb.Append(",\"volcanoLevels\":").Append(Arr(v.VolcanoLevels));
        sb.Append(",\"longPeriods\":").Append(Arr(v.LongPeriods));
        sb.Append(",\"warnings\":").Append(Arr(v.Warnings));
        sb.Append(",\"weatherInfos\":").Append(Arr(v.WeatherInfos));
        sb.Append(",\"outlooks\":").Append(Arr(v.Outlooks));
        return sb.ToString();
    }

    /// <summary>
    /// 画面のデータ (JSON。JSON.stringify と同じ書き方)。common が false なら、誰が見ても同じ分は番号だけにする
    /// (公開モードの画面は `/api/snapshot` から読む)
    /// </summary>
    internal static string Data(HttpContext http, PageRead page, Store store, Receiver receiver, Relay relay, bool common = true)
    {
        var user = http.Items[typeof(User)] as User;
        var selected = page.Selected;
        var v = page.View;
        var kind = selected?.Kind;
        var id = selected?.Id ?? "";
        var quake = kind == "quake" ? store.Quake(id) : null;
        var lp = quake?.EventId is { Length: > 0 } eventId ? store.LongPeriodOf(eventId, quake.Status) : null;
        var office = kind == "weather" && id.StartsWith(OfficePrefix, StringComparison.Ordinal)
            ? LiftedOffice(store.OfficeWarnings(id[OfficePrefix.Length..]))
            : null;
        var sb = new StringBuilder();
        sb.Append("{\"user\":").Append(user is null ? "null" : $"{{\"subject\":{Str(user.Subject)},\"name\":{Str(user.Name)}}}");
        sb.Append(",\"snapshot\":{").Append(!common && page.Shared is { } s ? $"\"lastSeq\":{s.LastSeq}" : page.Shared?.Snapshot ?? Snapshot(v, store.LastSeq()));
        sb.Append(",\"statuses\":").Append(Json.Write(receiver.Statuses()));
        sb.Append(",\"relay\":").Append(Json.Write(relay.Statuses()));
        sb.Append('}');
        // 公開モードの切り替え (管理画面で替える)
        if (page.Shared is { } now) sb.Append(",\"site\":").Append(SiteControls.Write(now.Site));
        sb.Append(",\"training\":").Append(v.Training ? "true" : "false");
        sb.Append(",\"eewHistory\":").Append(EewsOf(v, v.EewHistory));
        sb.Append(",\"quake\":").Append(OrNull(quake));
        sb.Append(",\"longPeriod\":").Append(OrNull(lp));
        sb.Append(",\"tsunami\":").Append(OrNull(kind == "tsunami" ? store.Tsunami(id) : null));
        sb.Append(",\"volcano\":").Append(OrNull(kind == "volcano" ? store.Volcano(id) : null));
        sb.Append(",\"advisory\":").Append(OrNull(kind == "info" ? store.Advisory(id) : null));
        sb.Append(",\"liftedOffice\":").Append(office ?? "null");
        sb.Append(",\"weatherInfo\":").Append(OrNull(kind == "weather" && !id.StartsWith(OfficePrefix, StringComparison.Ordinal) ? store.WeatherInfo(id) : null));
        sb.Append(",\"foreign\":").Append(OrNull(kind == "foreign" ? store.ForeignQuake(id) : null));
        // 訓練・試験は SONAE_TRAINING がオフでも、リンクで開けば出す (docs/design.md の 2.2)
        var eew = kind == "eew" ? store.Eew(id) ?? store.Eew(id, "training") ?? store.Eew(id, "test") : null;
        sb.Append(",\"eew\":").Append(OrNull(eew is not null && v.Public ? PublicMode.Slim(eew) : eew));
        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>
    /// 本文の `&lt;script type="application/json"&gt;` に埋める形。配信元の字に `&lt;/script&gt;` などが入っても壊れないよう、
    /// `&lt;`・`&gt;`・`&amp;`・U+2028・U+2029 を \u で書く (JSON の中で、これらの字は字列の中にしか出ない)
    /// </summary>
    public static string Embed(string json)
    {
        var sb = new StringBuilder(json.Length + 1024);
        // 逃がす字はまれなので、次に出るところまでをまとめて写す
        var rest = json.AsSpan();
        for (int i; (i = rest.IndexOfAny(Unsafe)) >= 0; rest = rest[(i + 1)..])
            sb.Append(rest[..i]).Append(rest[i] switch
            {
                '<' => "\\u003c",
                '>' => "\\u003e",
                '&' => "\\u0026",
                '\u2028' => "\\u2028",
                _ => "\\u2029",
            });
        return sb.Append(rest).ToString();
    }

    static readonly SearchValues<char> Unsafe = SearchValues.Create("<>&\u2028\u2029");

    /// <summary>HTML の中で使う文字の符号化 (日本語は逃がさない)</summary>
    public static readonly HtmlEncoder Html = HtmlEncoder.Create(System.Text.Unicode.UnicodeRanges.All);
}

/// <summary>画面のために Store から読んだもの (選んだものと、画面の値の材料)。Shared は公開モードだけ</summary>
public sealed record PageRead((string Kind, string Id)? Selected, ViewInput View, SharedRead? Shared = null);

/// <summary>公開モードで使い回すもの。最後の番号・材料と、snapshot の JSON (外の {} は付けない) と、切り替え</summary>
public sealed record SharedRead(long LastSeq, ViewInput View, string Snapshot, SiteView Site);

/// <summary>
/// 公開モードで、Store から読んだ材料を使い回す。人ごとに違うのは住んでいる地域や検索の字だけなので、DB を読んで JSON にするのは、
/// 新しいものを受けたときの 1 回にする。受けたら裏で先に作り、次に開いた人を待たせない
/// </summary>
public sealed class SharedPage(Store store, Settings settings, SiteControls controls, TimeProvider time, IHostApplicationLifetime life, ILogger<SharedPage> log)
{
    /// <summary>
    /// 使い回す長さ。材料が変わるときは、必ず番号 (events) か切り替えの Rev も進むので、それまでは同じ。時刻だけで変わるのは次の 2 つ:
    /// 並べる期間の端 (解説の情報の 3 日と、いつも出る火山の報の 2 日。10 分遅れてよい) と、緊急地震速報が「いま出ている」でなくなる 3 分 (出ている間は 5 秒で作り直す)
    /// </summary>
    const double KeepMs = 10 * 60_000, KeepEewMs = 5000;

    // 1 つ組むのに数 MB 使うので、大勢が一度に来てもメモリが足りるようにする
    readonly SemaphoreSlim turns = new(8);
    readonly Lock gate = new();
    (double Until, SharedRead Read)? last;
    int warming;

    /// <summary>いま持っている材料 (試験で見る)</summary>
    internal SharedRead? Kept
    {
        get
        {
            lock (gate) return last?.Read;
        }
    }

    /// <summary>組む順番を待つ。組み終わったら (書き出す前に) 返す</summary>
    public async Task<IDisposable> Enter(CancellationToken cancel)
    {
        await turns.WaitAsync(cancel);
        return new Turn(turns);
    }

    sealed record Turn(SemaphoreSlim Turns) : IDisposable
    {
        public void Dispose() => Turns.Release();
    }

    public SharedRead Get()
    {
        var now = Sources.Time.NowMs(time);
        // 材料より先に番号を読む (読む間に受けたものは、画面が SSE からもう 1 度受けるだけ)
        var seq = store.LastSeq();
        var site = controls.View;
        lock (gate)
        {
            if (last is { } l && l.Read.LastSeq >= seq && l.Read.Site.Rev >= site.Rev && now < l.Until) return l.Read;
            var view = PageRoutes.Stored(store, settings) with { Now = now };
            if (!site.Eew) view = view with { Eews = [], EewHistory = [] };
            var read = new SharedRead(seq, view, PageRoutes.Snapshot(view, seq), site);
            last = (now + (view.Eews.Any(PageRoutes.ActiveOf(view)) ? KeepEewMs : KeepMs), read);
            return read;
        }
    }

    /// <summary>材料を裏で作っておく。続けて届くものは 1 秒まとめる</summary>
    public void Warm()
    {
        if (Interlocked.Exchange(ref warming, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1000, life.ApplicationStopping);
                Volatile.Write(ref warming, 0);
                Get();
            }
            catch (Exception) when (life.ApplicationStopping.IsCancellationRequested)
            {
                // 止めるところ
            }
            catch (Exception err)
            {
                // 次に開いた人のときに作る
                log.LogWarning("画面の材料を先に作れませんでした: {Error}", err.Message);
            }
        });
    }
}

/// <summary>画面の slice に渡すもの。Data が null なら 404 の画面。View は Razor が描く値</summary>
public sealed record PageModel(WebAssets Assets, User? User, string? Data)
{
    public PageView? View { get; init; }

    /// <summary>公開モード (<see cref="PublicMode"/>)</summary>
    public bool Public { get; init; }

    /// <summary>公開モードの切り替え (お知らせの帯など)</summary>
    public SiteView? Site { get; init; }

    /// <summary>選んだものの詳しい内容 (Slices/Detail.cshtml)。選んでいなければ null</summary>
    public DetailView? Detail { get; init; }

    /// <summary>先に読ませる JS (入口と、入口が読み込みで読むもの)</summary>
    public IEnumerable<string> Preloads => Assets.Entry is { } e ? Assets.Preload.Prepend(e) : Assets.Preload;
}
