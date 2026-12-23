using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Sources;
using HttpError = Sonae.PushRoutes.HttpError;

namespace Sonae;

/// <summary>
/// 残りの /api の道: 読み上げの音 (speech)・ライブカメラ・海しるの点・通行止め・降灰予報の範囲・
/// 台風の確率と経路・潮汐推算。答えの形は PushRoutes と同じ (JSON。エラーは Accept に合わせる)
/// </summary>
public static partial class ApiRoutes
{
    /// <summary>道ごとの使えるメソッド (405 の allow に書く並び)</summary>
    public static readonly (string Path, string[] Methods)[] Routes =
    [
        ("/api/speech", ["GET", "POST", "PUT", "HEAD"]),
        ("/api/livecams", ["GET", "HEAD"]),
        ("/api/marine", ["GET", "HEAD"]),
        ("/api/roads", ["GET", "HEAD"]),
        ("/api/volcano-ash", ["GET", "HEAD"]),
        ("/api/typhoon-probability", ["GET", "HEAD"]),
        ("/api/typhoon-track", ["GET", "HEAD"]),
        ("/api/tide", ["GET", "HEAD"]),
    ];

    public static void AddApi(IServiceCollection services)
    {
        // VOICEVOX のエンジンへの HTTP (同じクラスタの中。転送は追わない)
        services.AddHttpClient("voicevox", Fetching.Named).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = false,
            UseCookies = false,
        });
        services.AddSingleton(sp => new Speech(Voicevox.FromEnv(sp.GetRequiredService<Settings>(), sp.GetRequiredService<Database>(),
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("voicevox"), sp.GetRequiredService<WebAssets>())));
        services.AddSingleton<Tides>();
    }

    public static void Map(WebApplication app)
    {
        app.MapMethods("/api/speech", ["GET", "HEAD"], (HttpContext http, Speech s, Settings settings) =>
            PushRoutes.Handle(http, () => settings.Public && http.Request.Query["text"] is [{ } text] ? ServeSpeech(http, s.Voice, text, true) : SpeechGet(http, s)));
        app.MapMethods("/api/speech", ["PUT"], (HttpContext http, Speech s) => PushRoutes.Handle(http, () => ChangeVoice(http, s.Voice)));
        app.MapMethods("/api/speech", ["POST"], (HttpContext http, Speech s) => PushRoutes.Handle(http, () => SpeechPost(http, s)));
        // 引数が HttpContext だけだと RequestDelegate に読まれ、道の生成器と合わない。使わない Settings を受ける
        app.MapMethods("/api/livecams", ["GET", "HEAD"], (HttpContext http, Settings _) =>
            Raw(http, JsonSerializer.Serialize(YoutubeSource.CurrentResponse(), RoadsJson.Relaxed.LivecamResponse), "no-store"));
        // 揃うまでは短くする (キーを入れたすぐ後や初めて取る前の空の答えを、CDN とブラウザが 1 時間出し続けないように)
        app.MapMethods("/api/marine", ["GET", "HEAD"], (HttpContext http, Database db, Settings settings) =>
        {
            var marine = Msil.Response(db, Msil.Key(settings.Env) is not null);
            return Raw(http, JsonSerializer.Serialize(marine, MsilJson.Plain.MarineResponse),
                marine.FetchedAt.Count == Msil.Layers.Count ? "private, max-age=3600" : "private, max-age=60");
        });
        app.MapMethods("/api/roads", ["GET", "HEAD"], (HttpContext http, Database db, Settings settings) =>
        {
            var urls = Roads.ActiveUrls(db, Roads.Urls(settings.Env("SONAE_ROAD_GEOJSON")).Urls, RoadDiscover.On(settings.Env("SONAE_ROAD_DISCOVER")));
            return Raw(http, JsonSerializer.Serialize(Roads.Response(db, urls), RoadsJson.Relaxed.RoadResponse), "private, max-age=300");
        });
        app.MapMethods("/api/volcano-ash", ["GET", "HEAD"], (HttpContext http, Store store) => PushRoutes.Handle(http, () =>
        {
            var id = Query(http, "id") ?? "";
            if (!AshId().IsMatch(id)) throw new HttpError(400, "id が正しくありません");
            return Raw(http, $"{{\"ash\":{(store.VolcanoAsh(id) is { } ash ? Json.Write(ash) : "null")}}}", "private, max-age=60");
        }));
        app.MapMethods("/api/typhoon-probability", ["GET", "HEAD"], (HttpContext http, Store store) => PushRoutes.Handle(http, () =>
        {
            var series = Series(http);
            return Raw(http, $"{{\"probability\":{(store.TyphoonProbability(series) is { } p ? Json.Write(p) : "null")}}}", "private, max-age=60");
        }));
        // 画面は報が替わったときだけ読み直すので、古い応答を使わない (新しい実況の点が抜けないように)
        app.MapMethods("/api/typhoon-track", ["GET", "HEAD"], (HttpContext http, Store store) => PushRoutes.Handle(http, () =>
            Raw(http, TrackJson(store.TyphoonTrack(Series(http))), "private, no-cache")));
        app.MapMethods("/api/tide", ["GET", "HEAD"], (HttpContext http, Tides tides) => Tide(http, tides));
        string[] all = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];
        foreach (var (path, methods) in Routes)
        {
            var others = all.Where(m => !methods.Contains(m)).ToArray();
            app.MapMethods(path, others, (HttpContext http) =>
                App.Text(http, 405, $"{http.Request.Method} method not allowed", ("allow", string.Join(", ", methods))));
        }
    }

    // --- 答えの形 ---

    /// <summary>JSON の文字をそのまま答えにする</summary>
    static Task Raw(HttpContext http, string json, string cacheControl, int status = 200) =>
        PushRoutes.Json(http, w => w.WriteRawValue(json, skipInputValidation: true), status, ("cache-control", cacheControl));

    /// <summary>文字の答え (型は text/plain;charset=utf-8)</summary>
    static Task TextReply(HttpContext http, int status, string text)
    {
        var res = http.Response;
        res.StatusCode = status;
        // HEAD では型も長さも付けない
        if (HttpMethods.IsHead(http.Request.Method)) return Task.CompletedTask;
        res.ContentType = "text/plain;charset=utf-8";
        var bytes = Encoding.UTF8.GetBytes(text);
        res.ContentLength = bytes.Length;
        return res.Body.WriteAsync(bytes).AsTask();
    }

    /// <summary>url.searchParams.get(name)</summary>
    static string? Query(HttpContext http, string name) =>
        WebUrl.ParseQuery(App.RawTarget(http).Query).Where(p => p.Key == name).Select(p => p.Value).FirstOrDefault();

    [GeneratedRegex(@"^VFVO5[345]-[^\t\n\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff/?#]+\z")]
    private static partial Regex AshId();

    [GeneratedRegex(@"^typhoon-TC[0-9]+\z")]
    private static partial Regex TyphoonSeries();

    /// <summary>?series=typhoon-TC2001 (台風解析・予報情報の series)。違えば 400</summary>
    static string Series(HttpContext http)
    {
        var series = Query(http, "series") ?? "";
        return TyphoonSeries().IsMatch(series) ? series : throw new HttpError(400, "series が正しくありません");
    }

    static string TrackJson(List<TrackPoint> points)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteStartArray("points");
            foreach (var p in points)
            {
                w.WriteStartObject();
                w.WriteString("time", p.Time);
                w.WritePropertyName("lat");
                Json.WriteNumber(w, p.Lat);
                w.WritePropertyName("lon");
                Json.WriteNumber(w, p.Lon);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    // --- /api/speech (読み上げの音。docs/design.md の 2.4。声はこの家で 1 つ) ---

    /// <summary>VOICEVOX が無いときの声の情報</summary>
    static readonly SpeechInfo Off = new(false, Voices.DefaultSpeaker, Voices.DefaultSpeaker, []);

    /// <summary>選べる声・読む声と、つながっているか</summary>
    static Task SpeechGet(HttpContext http, Speech s) => PushRoutes.Json(http, (s.Voice?.Info() ?? Off).Write);

    /// <summary>
    /// この家の声を替える (本文は { voice })。ログインした人なら誰でも。本文は JSON だけ受ける (415)。
    /// VOICEVOX を使っていなければ 404、選べない声は 400。替えたら声の情報を返す
    /// </summary>
    internal static async Task ChangeVoice(HttpContext http, Voicevox? v)
    {
        if (http.Items[typeof(User)] is not User user)
        {
            await App.Plain(http, 401, "login required");
            return;
        }
        if (!(App.HeaderOf(http.Request)("content-type") ?? "").StartsWith("application/json", StringComparison.Ordinal))
        {
            await App.Plain(http, 415, "JSON の本文が要ります");
            return;
        }
        if (v is null)
        {
            await App.Plain(http, 404, "VOICEVOX は使っていません");
            return;
        }
        JsonElement body;
        try
        {
            using var doc = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
            body = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            await App.Plain(http, 400, "JSON の本文が要ります");
            return;
        }
        if (PushRoutes.Prop(body, "voice") is not { ValueKind: JsonValueKind.Number } id || !double.IsInteger(id.GetDouble()))
        {
            await App.Plain(http, 400, "voice が要ります");
            return;
        }
        var d = id.GetDouble();
        if (d is < int.MinValue or > int.MaxValue || !v.SetVoice((int)d, user.Subject))
        {
            await App.Plain(http, 400, "選べない声です");
            return;
        }
        // 型に charset を付ける
        await PushRoutes.Json(http, v.Info().Write, 200, ("content-type", "application/json;charset=utf-8"));
    }

    /// <summary>1 つの文の音 (WAV)。本文は { text }。声はこの家で選んである声</summary>
    static async Task SpeechPost(HttpContext http, Speech s)
    {
        var v = s.Voice ?? throw new HttpError(503, "VOICEVOX は使っていません");
        var b = await PushRoutes.JsonBody(http);
        if (PushRoutes.Prop(b, "text") is not { ValueKind: JsonValueKind.String } t || t.GetString()!.Length > 500)
            throw new HttpError(400, "text (500 字まで) が要ります");
        await ServeSpeech(http, v, t.GetString()!);
    }

    /// <summary>
    /// 1 つの文の音を、選んである声で返す。合成してよい文 (決まった文と、受けた事象の原稿) でなければ 404。
    /// たいていは合成が済んでいる。まだなら待つ。どの声かは x-voice で返す。
    /// shared は公開モード: CDN とブラウザに覚えさせ、列が詰まっていたら 503 (画面は端末の読み上げで読む。合成は続ける)
    /// </summary>
    internal static async Task ServeSpeech(HttpContext http, Voicevox? v, string text, bool shared = false)
    {
        if (v is null || !v.IsAllowed(text))
        {
            await TextReply(http, 404, "この文は読み上げられません");
            return;
        }
        if (!v.Available)
        {
            await TextReply(http, 503, "VOICEVOX につながりません");
            return;
        }
        var speaker = v.Speaker;
        byte[] wav;
        try
        {
            var audio = v.Audio(speaker, text, true);
            wav = await (shared ? audio.WaitAsync(PublicMode.SpeechWait, http.RequestAborted) : audio);
        }
        catch (TimeoutException)
        {
            await TextReply(http, 503, "合成が混み合っています");
            return;
        }
        catch (Exception err)
        {
            await TextReply(http, 502, $"合成できませんでした: {Fetching.Describe(err)}");
            return;
        }
        var res = http.Response;
        res.ContentType = "audio/wav";
        res.Headers.CacheControl = shared ? "public, max-age=86400" : "private, no-store";
        res.Headers["x-voice"] = speaker.ToString(CultureInfo.InvariantCulture);
        res.ContentLength = wav.Length;
        await res.Body.WriteAsync(wav, http.RequestAborted);
    }

    // --- /api/tide (潮汐推算。docs/design.md の 2.11) ---

    /// <summary>潮汐推算の取り手。キーを替えたら作り直す</summary>
    public sealed class Tides(Database db, Settings settings)
    {
        readonly Lock gate = new();
        (string Key, TideFetcher F)? fetcher;

        public string? Key => Msil.Key(settings.Env);

        public TideFetcher For(string key)
        {
            lock (gate)
            {
                if (fetcher is not { } f || f.Key != key) fetcher = (key, new TideFetcher(db, key));
                return fetcher.Value.F;
            }
        }
    }

    static Task TideFail(HttpContext http, string error, int status) => PushRoutes.Json(http, w =>
    {
        w.WriteStartObject();
        w.WriteString("error", error);
        w.WriteEndObject();
    }, status, ("cache-control", "no-store"));

    /// <summary>
    /// 潮汐推算の地点の、今日 (日本時間) の推算の潮位。サーバーが海しるから取得し (キーはブラウザに渡さない)、地点と日ごとに持つ。
    /// キーが無ければ 404
    /// </summary>
    static async Task Tide(HttpContext http, Tides tides)
    {
        if (tides.Key is not { } key)
        {
            await TideFail(http, "海しるの API のキーがありません", 404);
            return;
        }
        var code = Query(http, "station") ?? "";
        TideDay day;
        try
        {
            day = await tides.For(key).Today(code);
        }
        catch (TideRefused err)
        {
            await TideFail(http, err.Message, err.Status);
            return;
        }
        catch (Exception err)
        {
            Console.WriteLine($"[msil] 潮汐推算を取れませんでした: {Fetching.Describe(err)}");
            await TideFail(http, "潮汐推算を読めませんでした。しばらくしてから開き直してください", 502);
            return;
        }
        await Raw(http, JsonSerializer.Serialize(day, MsilJson.Plain.TideDay), "private, max-age=600");
    }
}
