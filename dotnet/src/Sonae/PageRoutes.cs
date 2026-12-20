using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Sonae.Model;

namespace Sonae;

/// <summary>
/// 画面 (`/`) と、そのデータ (`/api/page`)。データの中身は Bun 版の +layout.server.ts と +page.server.ts の load を
/// 合わせたもの (`user`・`snapshot` と、選んだもの)。画面は本文に同じ JSON を埋め込み、選び直しと取り直しは `/api/page?<同じ query>` を読む。
/// 一覧や詳しい内容はサーバーでは描かない (描くのは src/web の部品)
/// </summary>
public static class PageRoutes
{
    /// <summary>府県予報区の警報・注意報を指す、気象の選んだものの id の前置き (view.ts の OFFICE_PREFIX)</summary>
    const string OfficePrefix = "office-";

    /// <summary>選ぶものの種類と query の名前 (view.ts の KINDS の並びと SELECT_KEYS)</summary>
    static readonly (string Kind, string Key)[] Kinds =
    [
        ("quake", "q"), ("tsunami", "t"), ("eew", "e"), ("volcano", "v"), ("weather", "w"), ("foreign", "f"), ("info", "i"),
    ];

    public static void Map(WebApplication app)
    {
        app.MapMethods("/", ["GET", "HEAD"], IResult (HttpContext http, Store store, Receiver receiver, Relay relay, Settings settings, WebAssets assets) =>
            Page(new PageModel(assets, http.Items[typeof(User)] as User, Data(http, store, receiver, relay, settings))));
        app.MapMethods("/api/page", ["GET", "HEAD"], (HttpContext http, Store store, Receiver receiver, Relay relay, Settings settings) =>
        {
            http.Response.ContentType = "application/json";
            http.Response.Headers.CacheControl = "private, no-store";
            var bytes = Encoding.UTF8.GetBytes(Data(http, store, receiver, relay, settings));
            http.Response.ContentLength = bytes.Length;
            return HttpMethods.IsHead(http.Request.Method) ? Task.CompletedTask : http.Response.Body.WriteAsync(bytes).AsTask();
        });
    }

    /// <summary>画面の slice (型は Bun 版と同じ text/html)。model.Data が無ければ 404 の画面</summary>
    public static RazorSlices.RazorSlice Page(PageModel model)
    {
        var slice = Slices.Page.Create(model);
        slice.ContentType = "text/html";
        if (model.Data is null) slice.StatusCode = StatusCodes.Status404NotFound;
        return slice;
    }

    /// <summary>view.ts の readView の選んだもの (query で最初に値のある種類)</summary>
    internal static (string Kind, string Id)? Selected(IReadOnlyList<KeyValuePair<string, string>> query)
    {
        foreach (var (kind, key) in Kinds)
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
    internal static string? LiftedOffice(IReadOnlyList<WeatherWarning> ws)
    {
        var normal = ws.Where(w => w.Status == "normal").ToList();
        if (normal.Count == 0 || normal.Any(w => w.Areas.Count > 0)) return null;
        var reportedAt = normal.Aggregate(normal[0].ReportedAt, (t, w) => Sources.Time.Parse(w.ReportedAt) > Sources.Time.Parse(t) ? w.ReportedAt : t);
        return $"{{\"office\":{{\"code\":{Str(normal[0].Office.Code)},\"name\":{Str(normal[0].Office.Name)}}},\"reportedAt\":{Str(reportedAt)}}}";
    }

    static string Str(string s) => $"\"{JsonEncodedText.Encode(s, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).Value}\"";

    static string Arr<T>(IEnumerable<T> items) => $"[{string.Join(",", items.Select(Json.Write))}]";

    static string OrNull<T>(T? item) where T : class => item is null ? "null" : Json.Write(item);

    /// <summary>画面のデータ (JSON。JSON.stringify と同じ書き方)</summary>
    internal static string Data(HttpContext http, Store store, Receiver receiver, Relay relay, Settings settings)
    {
        var user = http.Items[typeof(User)] as User;
        var selected = Selected(WebUrl.ParseQuery(App.RawTarget(http).Query));
        var training = settings.Env("SONAE_TRAINING")?.Trim() == "on";
        var kind = selected?.Kind;
        var id = selected?.Id ?? "";
        var quake = kind == "quake" ? store.Quake(id) : null;
        var lp = quake?.EventId is { Length: > 0 } eventId ? store.LongPeriodOf(eventId, quake.Status) : null;
        var office = kind == "weather" && id.StartsWith(OfficePrefix, StringComparison.Ordinal)
            ? LiftedOffice(store.OfficeWarnings(id[OfficePrefix.Length..]))
            : null;
        var sb = new StringBuilder();
        sb.Append("{\"user\":").Append(user is null ? "null" : $"{{\"subject\":{Str(user.Subject)},\"name\":{Str(user.Name)}}}");
        sb.Append(",\"snapshot\":{\"lastSeq\":").Append(store.LastSeq());
        sb.Append(",\"eews\":").Append(Arr(store.Eews(20)));
        sb.Append(",\"quakes\":").Append(Arr(store.Quakes(100)));
        sb.Append(",\"tsunamis\":").Append(Arr(store.Tsunamis(20)));
        sb.Append(",\"advisories\":").Append(Arr(store.Advisories(50)));
        sb.Append(",\"foreignQuakes\":").Append(Arr(store.ForeignQuakes(100)));
        sb.Append(",\"volcanoes\":").Append(Arr(store.Volcanoes(50)));
        sb.Append(",\"volcanoLevels\":").Append(Arr(store.VolcanoLevels()));
        sb.Append(",\"longPeriods\":").Append(Arr(store.LongPeriods(50)));
        // 解除された市町村等 (released) は通知にだけ使うので、画面には渡さない (大きさを抑える)
        sb.Append(",\"warnings\":").Append(Arr(store.CurrentWarnings().Where(w => w.Areas.Count > 0).Select(w => w with { Released = [] })));
        sb.Append(",\"weatherInfos\":").Append(Arr(store.WeatherInfos(100)));
        sb.Append(",\"outlooks\":").Append(Arr(store.Outlooks()));
        sb.Append(",\"statuses\":").Append(Json.Write(receiver.Statuses()));
        sb.Append(",\"relay\":").Append(Json.Write(relay.Statuses()));
        sb.Append("},\"training\":").Append(training ? "true" : "false");
        sb.Append(",\"eewHistory\":").Append(Arr(store.Eews(50, training)));
        sb.Append(",\"quake\":").Append(OrNull(quake));
        sb.Append(",\"longPeriod\":").Append(OrNull(lp));
        sb.Append(",\"tsunami\":").Append(OrNull(kind == "tsunami" ? store.Tsunami(id) : null));
        sb.Append(",\"volcano\":").Append(OrNull(kind == "volcano" ? store.Volcano(id) : null));
        sb.Append(",\"advisory\":").Append(OrNull(kind == "info" ? store.Advisory(id) : null));
        sb.Append(",\"liftedOffice\":").Append(office ?? "null");
        sb.Append(",\"weatherInfo\":").Append(OrNull(kind == "weather" && !id.StartsWith(OfficePrefix, StringComparison.Ordinal) ? store.WeatherInfo(id) : null));
        sb.Append(",\"foreign\":").Append(OrNull(kind == "foreign" ? store.ForeignQuake(id) : null));
        // 訓練・試験は SONAE_TRAINING がオフでも、リンクで開けば出す (docs/design.md の 2.2)
        sb.Append(",\"eew\":").Append(OrNull(kind == "eew" ? store.Eew(id) ?? store.Eew(id, "training") ?? store.Eew(id, "test") : null));
        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>
    /// 本文の `&lt;script type="application/json"&gt;` に埋める形。配信元の字に `&lt;/script&gt;` などが入っても壊れないよう、
    /// `&lt;`・`&gt;`・`&amp;`・U+2028・U+2029 を \u で書く (JSON の中で、これらの字は字列の中にしか出ない)
    /// </summary>
    public static string Embed(string json)
    {
        var sb = new StringBuilder(json.Length + 16);
        foreach (var c in json)
            sb.Append(c switch
            {
                '<' => "\\u003c",
                '>' => "\\u003e",
                '&' => "\\u0026",
                '\u2028' => "\\u2028",
                '\u2029' => "\\u2029",
                _ => c.ToString(),
            });
        return sb.ToString();
    }

    /// <summary>HTML の中で使う文字の符号化 (日本語は逃がさない)</summary>
    public static readonly HtmlEncoder Html = HtmlEncoder.Create(System.Text.Unicode.UnicodeRanges.All);
}

/// <summary>画面の slice に渡すもの。Data が null なら 404 の画面</summary>
public sealed record PageModel(WebAssets Assets, User? User, string? Data)
{
    /// <summary>先に読ませる JS (入口と、入口が読み込みで読むもの)</summary>
    public IEnumerable<string> Preloads => Assets.Entry is { } e ? Assets.Preload.Prepend(e) : Assets.Preload;
}
