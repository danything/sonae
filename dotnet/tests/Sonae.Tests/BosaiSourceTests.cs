using System.Net;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>
/// 気象庁ホームページ (bosai) の予備を取るループ (tests/jma-bosai-eqvol.test.ts・jma-bosai-weather.test.ts の「主の源が取れない間だけ取る」・
/// 「読めない・取れないときは、黙って落とさず受信の状態に出す」・bosai-fetch.test.ts の意図)
/// </summary>
[TestClass]
public sealed class BosaiSourceTests
{
    public TestContext TestContext { get; set; } = null!;

    sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    sealed class Context : ISourceContext
    {
        readonly HashSet<string> keys = [];
        public List<Incoming> Got { get; } = [];

        public void Emit(Incoming m)
        {
            Got.Add(m);
            keys.Add($"{m.Source}\n{m.Key}");
        }

        public bool Seen(string source, string key) => keys.Contains($"{source}\n{key}");
    }

    sealed class Handler(Func<string, Dictionary<string, string>, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];
        public Dictionary<string, Dictionary<string, string>> Headers { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var h = request.Headers.NonValidated.ToDictionary(x => x.Key.ToLowerInvariant(), x => string.Join(", ", x.Value));
            Urls.Add(url);
            Headers[url] = h;
            return Task.FromResult(respond(url, h));
        }
    }

    static HttpResponseMessage Ok(string body, string? etag = null, string? modified = null)
    {
        var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        if (etag is not null) res.Headers.TryAddWithoutValidation("etag", etag);
        if (modified is not null) res.Content.Headers.TryAddWithoutValidation("last-modified", modified);
        return res;
    }

    static HttpResponseMessage Status(int code) => new((HttpStatusCode)code) { Content = new StringContent("no") };

    static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);

    static readonly SourceStatus Base = new() { Id = "jma", State = "connected", Since = "2026-11-28T09:00:00.000Z", LastSeenAt = "2026-11-28T09:19:00.000Z" };
    static readonly SourceStatus Down = Base with { State = "retrying", LastSeenAt = "2026-11-05T00:00:00.000Z" };
    static readonly SourceStatus Cold = Base with { State = "retrying", LastSeenAt = null };

    static string F(string path) => Golden.Fixture($"jma-bosai/{path}");
    const string TsunamiName = "20261106195344_20261106193937_VTSE41_0.json";
    static readonly string Volcano508 = F("volcano-warning-508.json");
    const string List508 = """[{"eventId":"508","reportDatetime":"2026-11-28T17:00:00+09:00"}]""";

    /// <summary>1 回まわすごとの状態と、止めるまでの回数</summary>
    sealed record Ran(Context Ctx, Handler Http, List<SourceStatus> States, ISource Source);

    /// <summary>予備を rounds 回まわす。each は回の終わりに呼ぶ (時計を進めるなど)</summary>
    static async Task<Ran> Run(
        Func<Context, BosaiOptions, ISource> make,
        Func<string, Dictionary<string, string>, int, HttpResponseMessage> reply,
        Func<SourceStatus> primary,
        int rounds = 1,
        Clock? clock = null,
        Action<int, double>? each = null)
    {
        var ctx = new Context();
        var states = new List<SourceStatus>();
        var n = 0;
        using var cts = new CancellationTokenSource();
        ISource? source = null;
        var h = new Handler((u, hd) => reply(u, hd, n));
        source = make(ctx, new BosaiOptions
        {
            Primary = primary,
            Http = new HttpClient(h),
            Time = clock ?? new Clock(At("2026-11-28T09:20:00Z")),
            Log = _ => { },
            Sleep = (ms, _) =>
            {
                // 1 回まわした後の状態を控えてから止める (止めると stopped になる)
                states.Add(source!.Status());
                each?.Invoke(n, ms);
                if (++n >= rounds) cts.Cancel();
                return Task.CompletedTask;
            },
        });
        await source.RunAsync(cts.Token);
        return new Ran(ctx, h, states, source);
    }

    static Task<Ran> Eqvol(Func<string, Dictionary<string, string>, int, HttpResponseMessage> reply, SourceStatus? primary = null, int rounds = 1, Clock? clock = null, Action<int, double>? each = null) =>
        Run(BosaiEqvol.Source, reply, () => primary ?? Down, rounds, clock, each);

    [TestMethod]
    public async Task 主が取れている間は何も取らず待機中()
    {
        var r = await Eqvol((_, _, _) => Ok("[]"), Base);
        Assert.IsEmpty(r.Http.Urls);
        Assert.AreEqual("standby", r.States[0].State);
        Assert.Contains("地震火山", r.States[0].Reason!);
    }

    [TestMethod]
    public async Task 主が取れない間は津波_噴火速報_噴火警報の一覧を取り_新しい報の本文を1回ずつ取る()
    {
        var r = await Eqvol((url, _, _) => url switch
        {
            BosaiEqvol.TsunamiList => Ok(F("tsunami-list.json")),
            BosaiEqvol.VolcanoEruption => Ok("[]"),
            BosaiEqvol.VolcanoWarning => Ok(F("volcano-warning.json")),
            _ when url == BosaiEqvol.TsunamiUrl(TsunamiName) => Ok(F(TsunamiName)),
            _ when url == BosaiEqvol.VolcanoWarningUrl("508") => Ok(Volcano508),
            _ => Status(404),
        });
        // 主が最後に取れた時刻 (11/5) の 10 分前より前の報 (2007 年・2021 年の噴火警報) は取らない
        Assert.AreSequenceEqual([BosaiEqvol.TsunamiList, BosaiEqvol.TsunamiUrl(TsunamiName), BosaiEqvol.VolcanoEruption, BosaiEqvol.VolcanoWarning], r.Http.Urls);
        Assert.AreSequenceEqual([("jma-bosai-eqvol", "VTSE41")], r.Ctx.Got.Select(m => (m.Source, m.Code)).ToList());
        Assert.AreEqual("connected", r.States[0].State);
        Assert.AreEqual("jma-bosai-eqvol", r.Ctx.Got[0].Items.OfType<TsunamiItem>().Single().Report.Source);
    }

    [TestMethod]
    public async Task 主が一度も取れていなければ1日前までの報を取る_本文が読めなければ訳を付けて原文を残す()
    {
        const string Body = """{"reportDatetime":"2026-11-28T17:00:00+09:00"}""";
        var r = await Eqvol((url, _, _) => url == BosaiEqvol.VolcanoWarning ? Ok(List508) : url == BosaiEqvol.VolcanoWarningUrl("508") ? Ok(Body) : Ok("[]"), Cold);
        Assert.HasCount(1, r.Ctx.Got);
        Assert.AreEqual("VFVO50", r.Ctx.Got[0].Code);
        Assert.AreEqual(Body, r.Ctx.Got[0].Body);
        Assert.Contains("対象の火山", r.Ctx.Got[0].Error!);
    }

    [TestMethod]
    public async Task 一覧が5xxや時間切れでもほかの一覧は取り_状態を再接続中にする()
    {
        var r = await Eqvol((url, _, _) => url switch
        {
            BosaiEqvol.TsunamiList => Status(503),
            BosaiEqvol.VolcanoEruption => throw new TaskCanceledException("timed out"),
            _ => Ok("[]"),
        });
        Assert.Contains(BosaiEqvol.VolcanoWarning, r.Http.Urls);
        Assert.AreEqual("retrying", r.States[0].State);
        Assert.Contains("503", r.States[0].LastError!);
    }

    [TestMethod]
    public async Task 一覧はETagとLastModifiedを付けて取り直す()
    {
        var seen = new List<Dictionary<string, string>>();
        await Eqvol((url, h, _) =>
        {
            if (url != BosaiEqvol.TsunamiList) return Ok("[]");
            seen.Add(h);
            return h.ContainsKey("if-none-match") ? Status(304) : Ok("[]", "\"t1\"", "Sun, 08 Nov 2026 21:03:37 GMT");
        }, rounds: 2);
        Assert.HasCount(2, seen);
        Assert.AreEqual("\"t1\"", seen[1]["if-none-match"]);
        Assert.AreEqual("Sun, 08 Nov 2026 21:03:37 GMT", seen[1]["if-modified-since"]);
        Assert.AreEqual(Fetching.UserAgent, seen[0]["user-agent"]);
    }

    [TestMethod]
    public async Task 本文を読めなければ原文を残し_一覧に載っている間は状態に訳を出す()
    {
        var r = await Eqvol((url, _, _) => url == BosaiEqvol.VolcanoWarning ? Ok(List508)
            : url == BosaiEqvol.VolcanoWarningUrl("508") ? Ok("""{"reportDatetime":"2026-11-28T17:00:00+09:00"}""") : Ok("[]"), Cold, 2);
        Assert.HasCount(1, r.Ctx.Got);
        foreach (var s in r.States)
        {
            Assert.AreEqual("retrying", s.State);
            Assert.Contains("読めませんでした", s.LastError!);
        }
    }

    [TestMethod]
    public async Task 火山の一覧で項目の形が違えば状態に出し_次の回が304でも消さない()
    {
        var r = await Eqvol((url, h, _) => url != BosaiEqvol.VolcanoEruption ? Ok("[]")
            : h.ContainsKey("if-none-match") ? Status(304) : Ok("""[{"id":"x"}]""", "\"e1\""), Cold, 3);
        foreach (var s in r.States)
        {
            Assert.AreEqual("retrying", s.State);
            Assert.Contains("1 項目を読めませんでした", s.LastError!);
        }
    }

    [TestMethod]
    public async Task 本文が404でもすぐには諦めず5回目で諦めて状態に出す()
    {
        var r = await Eqvol((url, _, _) => url == BosaiEqvol.VolcanoWarning ? Ok(List508) : url == BosaiEqvol.VolcanoWarningUrl("508") ? Status(404) : Ok("[]"), Cold, 7);
        Assert.HasCount(5, r.Http.Urls.Where(u => u == BosaiEqvol.VolcanoWarningUrl("508")));
        Assert.AreEqual("connected", r.States[3].State);
        Assert.AreEqual("retrying", r.States[4].State);
        Assert.Contains("本文を取れません", r.States[6].LastError!);
    }

    [TestMethod]
    public async Task 火山の本文が一覧より古ければ渡さずに次の回に取り直す()
    {
        var r = await Eqvol((url, _, n) => url == BosaiEqvol.VolcanoWarning ? Ok(List508)
            : url == BosaiEqvol.VolcanoWarningUrl("508") ? Ok(n == 0 ? Volcano508 : Volcano508.Replace("2021-03-08T14:00:00+09:00", "2026-11-28T17:00:00+09:00", StringComparison.Ordinal))
            : Ok("[]"), Cold, 2);
        Assert.HasCount(2, r.Http.Urls.Where(u => u == BosaiEqvol.VolcanoWarningUrl("508")));
        Assert.HasCount(1, r.Ctx.Got);
        Assert.IsNull(r.Ctx.Got[0].Error);
    }

    [TestMethod]
    public async Task 火山の本文が一覧より古いまま続けば取り直しながら状態に出す()
    {
        var r = await Eqvol((url, _, _) => url == BosaiEqvol.VolcanoWarning ? Ok(List508) : url == BosaiEqvol.VolcanoWarningUrl("508") ? Ok(Volcano508) : Ok("[]"), Cold, 6);
        Assert.IsEmpty(r.Ctx.Got);
        Assert.AreEqual("connected", r.States[3].State);
        Assert.AreEqual("retrying", r.States[4].State);
        Assert.Contains("古いままです", r.States[5].LastError!);
    }

    [TestMethod]
    public async Task 一つの一覧が続けて取れなくてもほかの一覧は1分ごとに取り_取れない一覧だけ間を空ける()
    {
        var clock = new Clock(At("2026-11-28T09:20:00Z"));
        var r = await Eqvol((url, _, _) => url == BosaiEqvol.VolcanoEruption ? Status(404) : Ok("[]"), Cold, 8, clock, (_, ms) =>
        {
            Assert.AreEqual(60_000d, ms);
            clock.Now = clock.Now.AddMilliseconds(ms);
        });
        Assert.HasCount(8, r.Http.Urls.Where(u => u == BosaiEqvol.TsunamiList));
        Assert.HasCount(8, r.Http.Urls.Where(u => u == BosaiEqvol.VolcanoWarning));
        // 0・1・3・7 分目 (間は 1・2・4 分)
        Assert.HasCount(4, r.Http.Urls.Where(u => u == BosaiEqvol.VolcanoEruption));
        Assert.AreEqual("retrying", r.States[^1].State);
    }

    // ---- 気象 ----

    static readonly string Area = F("area.json");
    static readonly string Map = F("warning-map.json");
    static readonly string Information = F("information.json");
    const string DenbunName = "20261126190843_0_VPBS50_471000";
    static readonly string Denbun = F($"{DenbunName}.json");
    static readonly SourceStatus WBase = Base with { Id = "jma-weather", LastSeenAt = "2026-11-28T09:00:00.000Z" };
    static readonly SourceStatus WDown = WBase with { State = "retrying", LastSeenAt = "2026-11-26T19:00:00.000Z" };

    [TestMethod]
    public void 主が取れている間と_取れなくなってすぐは待つ()
    {
        static double Ms(string iso) => At(iso).ToUnixTimeMilliseconds();
        Assert.IsFalse(Standby.PrimaryDown(WBase, Ms("2026-11-28T09:10:00Z")));
        var retrying = WBase with { State = "retrying" };
        Assert.IsFalse(Standby.PrimaryDown(retrying, Ms("2026-11-28T09:02:00Z")));
        Assert.IsTrue(Standby.PrimaryDown(retrying, Ms("2026-11-28T09:00:00Z") + Standby.GraceMs + 1));
        // 一度も取れていなければ、起動からの時間で決める
        var cold = WBase with { State = "connecting", LastSeenAt = null };
        Assert.IsFalse(Standby.PrimaryDown(cold, Ms("2026-11-28T09:01:00Z")));
        Assert.IsTrue(Standby.PrimaryDown(cold, Ms("2026-11-28T09:04:00Z")));
        Assert.IsFalse(Standby.PrimaryDown(WBase with { State = "off" }, Ms("2026-12-28T09:04:00Z")));
    }

    [TestMethod]
    public async Task 予備は主が取れない間だけ取得し_主が戻ったら取得しない()
    {
        var clock = new Clock(At("2026-11-28T09:20:00Z"));
        var primary = WBase;
        var urlsAt = new List<int>();
        Handler? http = null;
        var r = await Run(BosaiWeather.Source, (url, h, _) =>
        {
            if (url == BosaiWeather.Area) return Ok(Area);
            if (url == BosaiWeather.WarningMap) return h.ContainsKey("if-none-match") ? Status(304) : Ok(Map, "W/\"m1\"");
            if (url == BosaiWeather.Information) return Ok(Information, "W/\"i1\"");
            if (url == BosaiWeather.DenbunUrl(DenbunName)) return Ok(Denbun);
            return Status(404);
        }, () => primary, 5, clock, (n, _) =>
        {
            // 1 回目は主が取れている。2・3 回目は取れない (最後に取れたのは 2 日前の夕方)。4 回目からは戻る
            primary = n switch { 0 or 1 => WDown, _ => WBase with { LastSeenAt = "2026-11-28T09:19:00.000Z" } };
            clock.Now = clock.Now.AddMilliseconds(BosaiWeather.MapMinIntervalMs);
        });
        http = r.Http;
        Assert.AreEqual("standby", r.States[0].State);
        Assert.AreEqual("気象庁 XML (気象) が取れない間だけ取ります", r.States[0].Reason);
        Assert.AreSequenceEqual(
            [BosaiWeather.Area, BosaiWeather.WarningMap, BosaiWeather.Information, BosaiWeather.DenbunUrl(DenbunName), BosaiWeather.WarningMap, BosaiWeather.Information],
            http.Urls);
        Assert.AreEqual(Fetching.UserAgent, http.Headers[BosaiWeather.WarningMap]["user-agent"]);
        Assert.AreEqual("W/\"m1\"", http.Headers[BosaiWeather.WarningMap]["if-none-match"]);
        // 主が最後に取れた時刻 (の 10 分前) より前の報は採らない
        Assert.AreSequenceEqual(
            ["VPWW58_140000_2026-11-27T19:47:28Z", "VPWW59_140000_2026-11-27T19:47:28Z", "VPWW61_140000_2026-11-28T07:04:35Z", DenbunName],
            r.Ctx.Got.Select(m => m.Key).ToList());
        Assert.IsTrue(r.Ctx.Got.TrueForAll(m => m.Source == "jma-bosai-weather"));
        Assert.AreEqual("connected", r.States[1].State);
        Assert.AreEqual("standby", r.States[3].State);
        Assert.AreEqual("standby", r.States[4].State);
    }

    static Task<Ran> Weather(Func<string, Dictionary<string, string>, int, HttpResponseMessage> reply, SourceStatus primary, int rounds = 1, Clock? clock = null, Action<int, double>? each = null) =>
        Run(BosaiWeather.Source, reply, () => primary, rounds, clock, each);

    [TestMethod]
    public async Task 予備の取得に失敗したら状態にエラーを出し_続けて取れない一覧の間を倍々に空ける()
    {
        var start = At("2026-11-28T09:20:00Z");
        var clock = new Clock(start);
        var asked = new List<double>();
        var r = await Weather((url, _, _) =>
        {
            if (url == BosaiWeather.Area) asked.Add((clock.Now - start).TotalMinutes);
            return Status(503);
        }, WBase with { State = "retrying", LastSeenAt = "2026-11-28T08:00:00.000Z" }, 8, clock, (_, ms) =>
        {
            Assert.AreEqual(60_000d, ms);
            clock.Now = clock.Now.AddMilliseconds(ms);
        });
        // 0・1・3・7 分目 (間は 1・2・4 分)
        Assert.AreSequenceEqual([0d, 1d, 3d, 7d], asked);
        Assert.Contains("503", r.Source.Status().LastError!);
    }

    [TestMethod]
    public async Task 待ちを延ばしている間に主が戻れば待機に戻る()
    {
        var ok = false;
        var r = await Run(BosaiWeather.Source, (_, _, _) => Status(503),
            () => ok ? WBase : WBase with { State = "retrying", LastSeenAt = "2026-11-28T08:00:00.000Z" }, 11, null, (n, _) =>
            {
                // 4 回失敗して 8 分待ちに入った後の、1 分目に主が戻る
                if (n + 1 == 1 + 1 + 2 + 4 + 1) ok = true;
            });
        Assert.AreEqual("standby", r.States[^1].State);
    }

    [TestMethod]
    public async Task 警報_注意報の一覧が取れなくても気象防災速報は取る()
    {
        var r = await Weather((url, _, _) =>
            url == BosaiWeather.Area ? Ok(Area) : url == BosaiWeather.Information ? Ok(Information) : url == BosaiWeather.DenbunUrl(DenbunName) ? Ok(Denbun) : Status(503), WDown);
        Assert.AreSequenceEqual([DenbunName], r.Ctx.Got.Select(m => m.Key).ToList());
        Assert.Contains("map.json", r.Source.Status().LastError!);
        Assert.IsInstanceOfType<WeatherItem>(r.Ctx.Got[0].Items[0]);
    }

    [TestMethod]
    public async Task 採れなかった報があっても控えは覚え_変わっていない一覧は手元の本文で読み直す()
    {
        var entries = System.Text.Json.Nodes.JsonNode.Parse(Map)!.AsArray();
        entries[2]!["warning"]!["class20Items"]![0]!["kinds"] = System.Text.Json.Nodes.JsonNode.Parse("""[{"code":"99","status":"発表"}]""");
        var text = entries.ToJsonString();
        var clock = new Clock(At("2026-11-28T09:20:00Z"));
        var conditional = new List<bool>();
        var again = 0;
        await Weather((url, h, _) =>
        {
            if (url == BosaiWeather.Area) return Ok(Area);
            if (url != BosaiWeather.WarningMap) return Ok("[]");
            conditional.Add(h.ContainsKey("if-none-match"));
            if (h.GetValueOrDefault("if-none-match") == "W/\"m1\"")
            {
                again++;
                return Status(304);
            }
            return Ok(text, "W/\"m1\"", "Sat, 28 Nov 2026 09:19:00 GMT");
        }, WDown, 2, clock, (_, _) => clock.Now = clock.Now.AddMilliseconds(BosaiWeather.MapMinIntervalMs));
        // 2 回目も条件を付け、304 なら手元の本文を読み直す (本体は運ばない)
        Assert.AreSequenceEqual([false, true], conditional);
        Assert.AreEqual(1, again);
    }

    [TestMethod]
    public async Task 全国の一覧は1分より短い間隔では取得せず_ETagとLastModifiedの両方を付ける()
    {
        var clock = new Clock(At("2026-11-28T09:20:00Z"));
        var maps = new List<Dictionary<string, string>>();
        await Weather((url, h, _) =>
        {
            if (url == BosaiWeather.Area) return Ok(Area);
            if (url != BosaiWeather.WarningMap) return Ok("[]");
            maps.Add(h);
            return maps.Count > 1 ? Status(304) : Ok(Map, "W/\"m1\"", "Sat, 28 Nov 2026 09:19:00 GMT");
        }, WDown, 3, clock, (n, _) => clock.Now = clock.Now.AddMilliseconds(n == 0 ? 30_000 : BosaiWeather.MapMinIntervalMs));
        // 3 回のうち、全国の一覧を取得したのは 1 回目と 3 回目だけ
        Assert.HasCount(2, maps);
        Assert.AreEqual("W/\"m1\"", maps[1]["if-none-match"]);
        Assert.AreEqual("Sat, 28 Nov 2026 09:19:00 GMT", maps[1]["if-modified-since"]);
    }

    [TestMethod]
    [DataRow(404, 1)]
    [DataRow(410, 1)]
    [DataRow(413, 1)]
    [DataRow(403, 3)]
    public async Task 気象防災速報の本文が無ければ一覧に載っている間は取り直さず_403などは次の回に取り直す(int status, int times)
    {
        var denbun = 0;
        await Weather((url, _, _) =>
        {
            if (url == BosaiWeather.Area) return Ok(Area);
            if (url == BosaiWeather.Information) return Ok(Information);
            if (url == BosaiWeather.DenbunUrl(DenbunName))
            {
                denbun++;
                return Status(status);
            }
            return Ok("[]");
        }, WDown, 3);
        Assert.AreEqual(times, denbun);
    }

    [TestMethod]
    public async Task 警報の一覧が続けて取れなくても気象防災速報の一覧は1分ごとに取る()
    {
        var clock = new Clock(At("2026-11-28T09:20:00Z"));
        var r = await Weather((url, _, _) => url == BosaiWeather.Area ? Ok(Area) : url == BosaiWeather.WarningMap ? Status(503) : Ok("[]"),
            WBase with { State = "retrying", LastSeenAt = "2026-11-28T08:00:00.000Z" }, 8, clock, (_, ms) => clock.Now = clock.Now.AddMilliseconds(ms));
        Assert.HasCount(8, r.Http.Urls.Where(u => u == BosaiWeather.Information));
        Assert.HasCount(4, r.Http.Urls.Where(u => u == BosaiWeather.WarningMap));
    }

    [TestMethod]
    public async Task 控えの無い応答を覚えると前の控えを捨てる_本体は8MBまで()
    {
        var calls = new List<Dictionary<string, string>>();
        var n = 0;
        var h = new Handler((_, hd) =>
        {
            calls.Add(hd);
            return n++ == 0 ? Ok("a", "\"x\"") : Ok("b");
        });
        var f = new BosaiFetcher(new HttpClient(h));
        var ct = TestContext.CancellationToken;
        var a = await f.Get("https://example.invalid/a", ct, true);
        f.Remember("https://example.invalid/a", a!.Validators);
        var b = await f.Get("https://example.invalid/a", ct, true);
        Assert.AreEqual("\"x\"", calls[1]["if-none-match"]);
        f.Remember("https://example.invalid/a", b!.Validators);
        await f.Get("https://example.invalid/a", ct, true);
        Assert.IsFalse(calls[2].ContainsKey("if-none-match"));

        Assert.IsTrue(BosaiFetcher.Retryable(new BosaiHttpException("u", 503)));
        Assert.IsTrue(BosaiFetcher.Retryable(new BosaiHttpException("u", 429)));
        Assert.IsTrue(BosaiFetcher.Retryable(new HttpRequestException("つながらない")));
        Assert.IsFalse(BosaiFetcher.Retryable(new BosaiHttpException("u", 404)));

        var big = new BosaiFetcher(new HttpClient(new Handler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[Fetching.MaxBodyBytes + 1]) })));
        var e = await Assert.ThrowsExactlyAsync<BosaiHttpException>(() => big.Get("https://example.invalid/big", ct, false));
        Assert.AreEqual(413, e.Status);
        Assert.IsFalse(BosaiFetcher.Retryable(e));
    }
}
