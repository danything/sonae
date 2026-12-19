using System.Net;
using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>気象庁のフィードを取るループ (tests/sources.test.ts・weather-notes.test.ts・outlook.test.ts の「フィード」の意図)</summary>
[TestClass]
public sealed partial class JmaSourceTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>中身の無い電文 (フィードに載っているほかの種別に返す)</summary>
    const string EmptyReport =
        "<Report><Control><Status>通常</Status></Control><Head><ReportDateTime>2008-06-14T08:00:00+09:00</ReportDateTime></Head></Report>";

    static readonly string MadeFeed = Golden.Fixture("jma/made-feed.xml");
    const string Fukushindo = "89_01_01_250630_VMCJ55.xml";

    sealed class Context : ISourceContext
    {
        public List<Incoming> Got { get; } = [];
        public List<string> States { get; } = [];
        readonly HashSet<string> keys = [];

        public void Emit(Incoming m)
        {
            Got.Add(m);
            keys.Add($"{m.Source}:{m.Key}");
        }

        public bool Seen(string source, string key) => keys.Contains($"{source}:{key}");
        public void OnStatus(SourceStatus s) => States.Add(s.State);
    }

    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Url, Dictionary<string, string> Headers)> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            lock (Calls) Calls.Add((url, request.Headers.NonValidated.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(", ", h.Value))));
            return Task.FromResult(respond(request));
        }
    }

    sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    static HttpResponseMessage Ok(string body, string? etag = null, string? modified = null)
    {
        var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        if (etag is not null) res.Headers.TryAddWithoutValidation("etag", etag);
        if (modified is not null) res.Content.Headers.TryAddWithoutValidation("last-modified", modified);
        return res;
    }

    static HttpResponseMessage Status(int code) => new((HttpStatusCode)code) { Content = new ByteArrayContent([]) };

    static string Url(HttpRequestMessage r) => r.RequestUri!.ToString();

    [GeneratedRegex("_(VXSE5[0-9])_")]
    private static partial Regex Vxse5x();

    static Func<double, CancellationToken, Task> StopAfter(CancellationTokenSource cts, int rounds, Action? each = null)
    {
        var n = 0;
        return (_, _) =>
        {
            each?.Invoke();
            if (++n >= rounds) cts.Cancel();
            return Task.CompletedTask;
        };
    }

    static JmaOptions Options(Handler h, Func<double, CancellationToken, Task> sleep, TimeProvider? time = null) => new()
    {
        FeedUrl = "https://example.invalid/eqvol.xml",
        LongFeedUrl = "https://example.invalid/eqvol_l.xml",
        Http = new HttpClient(h),
        Log = _ => { },
        Sleep = sleep,
        Time = time,
    };

    [TestMethod]
    public async Task 条件付きで取り304なら何もしない_取る種別だけを古い順に取る()
    {
        var ctx = new Context();
        var feedCalls = 0;
        var h = new Handler(r =>
        {
            var url = Url(r);
            if (url.EndsWith("eqvol.xml", StringComparison.Ordinal) || url.EndsWith("eqvol_l.xml", StringComparison.Ordinal))
            {
                feedCalls++;
                if (url.EndsWith("eqvol.xml", StringComparison.Ordinal) && feedCalls > 2) return Status(304);
                return Ok(MadeFeed, "\"abc\"", "Thu, 12 Nov 2026 23:01:14 GMT");
            }
            var name = Vxse5x().Match(url) is { Success: true } m ? m.Groups[1].Value : null;
            var file = name == "VXSE53" ? "32-35_06_04_240613_VXSE53.xml" : name == "VXSE52" ? "32-35_06_01_240613_VXSE52.xml" : null;
            return Ok(file is null ? EmptyReport : Golden.Fixture($"jma/{file}"));
        });
        using var cts = new CancellationTokenSource();
        var src = Sources.Jma.JmaSource(ctx, Options(h, StopAfter(cts, 2)));
        await src.RunAsync(cts.Token);

        // 長期フィード (起動時) → 高頻度 → 高頻度 (304)。電文は 1 回ずつ
        var feeds = h.Calls.FindAll(c => c.Url.Contains("eqvol", StringComparison.Ordinal));
        Assert.AreSequenceEqual(["eqvol_l.xml", "eqvol.xml", "eqvol.xml"], feeds.Select(c => c.Url.Split('/')[^1]).ToList());
        Assert.AreEqual("\"abc\"", feeds[2].Headers["if-none-match"]);
        Assert.IsTrue(feeds[2].Headers.ContainsKey("if-modified-since"));
        Assert.AreSequenceEqual(["VXSE56", "VXSE52", "VXSE53"], ctx.Got.Select(m => m.Code).ToList());
        Assert.IsFalse(h.Calls.Exists(c => c.Url.Contains("VFSV50", StringComparison.Ordinal)));
        Assert.AreEqual("stopped", src.Status().State);
    }

    /// <summary>VXSE53 が 1 回目だけ status を返すとき、3 回まわして、フィードへの問い合わせの条件と受けた数を見る</summary>
    static async Task<(List<string?> Feeds, int Vxse53)> FailOnce(int status)
    {
        var ctx = new Context();
        var feeds = new List<string?>();
        var failed = false;
        var h = new Handler(r =>
        {
            var url = Url(r);
            if (url.EndsWith("eqvol_l.xml", StringComparison.Ordinal)) return Status(304);
            if (url.EndsWith("eqvol.xml", StringComparison.Ordinal))
            {
                var etag = r.Headers.NonValidated.TryGetValues("if-none-match", out var v) ? string.Join(", ", v) : null;
                feeds.Add(etag);
                // 控えた値で問い合わせたら 304 (変わっていない)
                return etag is not null ? Status(304) : Ok(MadeFeed, "\"abc\"");
            }
            if (url.Contains("_VXSE53_", StringComparison.Ordinal) && !failed)
            {
                failed = true;
                return Status(status);
            }
            return Ok(EmptyReport);
        });
        using var cts = new CancellationTokenSource();
        await Sources.Jma.JmaSource(ctx, Options(h, StopAfter(cts, 3))).RunAsync(cts.Token);
        return (feeds, ctx.Got.Count(m => m.Code == "VXSE53"));
    }

    [TestMethod]
    public async Task 取れなかった電文5xxがあれば控えず次の回もフィードを読み直して取得する()
    {
        var (feeds, n) = await FailOnce(503);
        Assert.AreSequenceEqual([null, null, "\"abc\""], feeds);
        Assert.AreEqual(1, n);
    }

    [TestMethod]
    public async Task 取り直しても取れない404は取り残しに数えず次の回から条件付きで問い合わせる()
    {
        var (feeds, n) = await FailOnce(404);
        Assert.AreSequenceEqual([null, "\"abc\"", "\"abc\""], feeds);
        Assert.AreEqual(0, n);
    }

    [GeneratedRegex(@"<entry>\s*<title>震源・震度に関する情報</title>[\s\S]*?</entry>")]
    private static partial Regex Vxse53Entry();

    /// <summary>フィードが毎回変わり、3 回目だけ VXSE53 が載っていないとき、VXSE53 がいつも失敗するなら、4 回まわして何回取得するか</summary>
    static async Task<int> AlwaysFail(int? status)
    {
        var ctx = new Context();
        var without = Vxse53Entry().Replace(MadeFeed, "", 1);
        Assert.DoesNotContain("VXSE53", without);
        var round = 0;
        var vxse53 = 0;
        var h = new Handler(r =>
        {
            var url = Url(r);
            if (url.EndsWith("eqvol_l.xml", StringComparison.Ordinal)) return Status(304);
            if (url.EndsWith("eqvol.xml", StringComparison.Ordinal))
            {
                round++;
                return Ok(round == 3 ? without : MadeFeed, $"\"{round}\"");
            }
            if (url.Contains("_VXSE53_", StringComparison.Ordinal))
            {
                vxse53++;
                if (status is not { } s) throw new HttpRequestException("fetch failed");
                return Status(s);
            }
            return Ok(EmptyReport);
        });
        using var cts = new CancellationTokenSource();
        await Sources.Jma.JmaSource(ctx, Options(h, StopAfter(cts, 4))).RunAsync(cts.Token);
        return vxse53;
    }

    [TestMethod]
    public async Task 返った404と410は載っている間は取り直さず消えて載り直したら取る()
    {
        Assert.AreEqual(2, await AlwaysFail(404));
        Assert.AreEqual(2, await AlwaysFail(410));
    }

    [TestMethod]
    public async Task 一時的な失敗の電文は載っている間は毎回取り直す()
    {
        Assert.AreEqual(3, await AlwaysFail(503));
        Assert.AreEqual(3, await AlwaysFail(null));
    }

    [TestMethod]
    public async Task 電文の本体が続けて5xxなら3回目から再接続中にし最後に受けた時刻を進めない()
    {
        var ctx = new Context();
        var round = 0;
        const int okFrom = 5;
        var h = new Handler(r =>
        {
            var url = Url(r);
            if (url.EndsWith("eqvol_l.xml", StringComparison.Ordinal)) return Status(304);
            if (url.EndsWith("eqvol.xml", StringComparison.Ordinal))
            {
                round++;
                return Ok(MadeFeed, $"\"{round}\"");
            }
            return round < okFrom ? Status(503) : Ok(EmptyReport);
        });
        using var cts = new CancellationTokenSource();
        var seen = new List<(string State, string? LastSeenAt)>();
        ISource? src = null;
        src = Sources.Jma.JmaSource(ctx, Options(h, StopAfter(cts, okFrom, () => seen.Add((src!.Status().State, src.Status().LastSeenAt)))));
        await src.RunAsync(cts.Token);
        Assert.AreEqual(3, Sources.Jma.TelegramMissLimit);
        Assert.AreSequenceEqual(["connecting", "connecting", "retrying", "retrying", "connected"], seen.Select(s => s.State).ToList());
        Assert.IsTrue(seen.Take(4).All(s => s.LastSeenAt is null));
        Assert.IsNotNull(seen[4].LastSeenAt);
        Assert.Contains("電文を", src.Status().LastError ?? "");
    }

    [TestMethod]
    public async Task 取れなければretryingにして訳を状態に出す()
    {
        var ctx = new Context();
        using var cts = new CancellationTokenSource();
        var src = Sources.Jma.JmaSource(ctx, new JmaOptions { Http = new HttpClient(new Handler(_ => Status(503))), Log = _ => { }, Sleep = StopAfter(cts, 1) });
        await src.RunAsync(cts.Token);
        Assert.Contains("retrying", ctx.States);
        Assert.Contains("503", src.Status().LastError ?? "");
    }

    [TestMethod]
    public void 気象庁のフィードは60秒より短くしない()
    {
        var src = Sources.Jma.JmaSource(new Context(), new JmaOptions { Http = new HttpClient(new Handler(_ => Status(503))), IntervalMs = 1_000 });
        Assert.AreEqual(new SourceTransport { Kind = "poll", EveryMs = 60_000 }, src.Status().Transport);
    }

    [GeneratedRegex(@"<entry>[\s\S]*?</entry>")]
    private static partial Regex AnyEntry();

    [TestMethod]
    public async Task 長期フィードの回で電文を取り残したら10分後に長期フィードを読み直して取る()
    {
        var ctx = new Context();
        // 高頻度フィードには電文が無い (長期フィードにしか載っていない)
        var shortFeed = AnyEntry().Replace(MadeFeed, "");
        var clock = new Clock(DateTimeOffset.Parse("2026-11-28T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var longReads = 0;
        var vxse53 = 0;
        var h = new Handler(r =>
        {
            var url = Url(r);
            if (url.EndsWith("eqvol_l.xml", StringComparison.Ordinal))
            {
                longReads++;
                return Ok(MadeFeed);
            }
            if (url.EndsWith("eqvol.xml", StringComparison.Ordinal)) return Ok(shortFeed);
            if (url.Contains("_VXSE53_", StringComparison.Ordinal) && ++vxse53 == 1) return Status(503);
            return Ok(EmptyReport);
        });
        using var cts = new CancellationTokenSource();
        await Sources.Jma.JmaSource(ctx, Options(h, StopAfter(cts, 15, () => clock.Now += TimeSpan.FromMinutes(1)), clock)).RunAsync(cts.Token);
        // 0 分に読んで取り残し、10 分を過ぎた回に読み直して取る。取れた後は読まない
        Assert.AreEqual(2, vxse53);
        Assert.AreEqual(2, longReads);
    }

    static string Feed(params string[] urls) =>
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?><feed xmlns=\"http://www.w3.org/2005/Atom\">{string.Concat(urls.Select(u =>
            $"<entry><title>t</title><id>{u}</id><updated>2026-11-21T00:00:00Z</updated><link type=\"application/xml\" href=\"{u}\"/></entry>"))}</feed>";

    static JmaOptions WeatherOptions(Handler h, Func<double, CancellationToken, Task> sleep, TimeProvider? time = null) =>
        new() { Http = new HttpClient(h), Log = _ => { }, Sleep = sleep, Time = time };

    [TestMethod]
    public async Task 随時のフィードに加えてその他のフィードから潮位の解説情報を取る()
    {
        var ctx = new Context();
        const string tide = "https://example.invalid/data/20230919042300_0_VMCJ55_015000.xml";
        const string umi = "https://example.invalid/data/20230919042300_0_VPCU51_015000.xml";
        var h = new Handler(r =>
        {
            var url = Url(r);
            if (url.EndsWith("other.xml", StringComparison.Ordinal) || url.EndsWith("other_l.xml", StringComparison.Ordinal)) return Ok(Feed(tide, umi));
            if (url.EndsWith(".xml", StringComparison.Ordinal) && url.Contains("/feed/", StringComparison.Ordinal)) return Ok(Feed());
            if (url == tide) return Ok(Golden.Fixture($"jma/{Fukushindo}"));
            return Status(404);
        });
        using var cts = new CancellationTokenSource();
        await Sources.Jma.JmaWeatherSource(ctx, WeatherOptions(h, StopAfter(cts, 1))).RunAsync(cts.Token);
        var urls = h.Calls.Select(c => c.Url).ToList();
        Assert.AreSequenceEqual(
            ["extra_l.xml", "extra.xml", "other_l.xml", "other.xml", "regular_l.xml", "regular.xml"],
            urls.Where(u => u.Contains("/feed/", StringComparison.Ordinal)).Select(u => u.Split('/')[^1]).ToList());
        // 取る種別 (VMCJ55) だけを取り、海上警報 (VPCU51) は取らない
        Assert.Contains(tide, urls);
        Assert.DoesNotContain(umi, urls);
        Assert.AreSequenceEqual(["VMCJ55"], ctx.Got.Select(m => m.Code).ToList());
    }

    [TestMethod]
    public async Task その他のフィードが取れなくても情報源はつながったままで次の間隔まで取り直さない()
    {
        var ctx = new Context();
        ISource? src = null;
        var states = new List<string>();
        var h = new Handler(r => Url(r).Contains("/other", StringComparison.Ordinal) ? Status(503) : Ok(Feed()));
        using var cts = new CancellationTokenSource();
        src = Sources.Jma.JmaWeatherSource(ctx, WeatherOptions(h, StopAfter(cts, 2, () => states.Add(src!.Status().State))));
        await src.RunAsync(cts.Token);
        Assert.AreSequenceEqual(["connected", "connected"], states);
        // 1 回目に失敗した other_l.xml は、2 回目 (60 秒後) には取得しない (5 分ごと)
        Assert.HasCount(1, h.Calls.FindAll(c => c.Url.Contains("/other", StringComparison.Ordinal)));
        Assert.HasCount(2, h.Calls.FindAll(c => c.Url.EndsWith("extra.xml", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task その他のフィードで電文を取り残したら後で長期フィードを読み直して取る()
    {
        var ctx = new Context();
        const string tide = "https://example.invalid/data/20230919042300_0_VMCJ55_015000.xml";
        var clock = new Clock(DateTimeOffset.Parse("2026-11-28T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var tideAsked = 0;
        var h = new Handler(r =>
        {
            var url = Url(r);
            // 長期フィードにだけ載っている
            if (url.EndsWith("other_l.xml", StringComparison.Ordinal)) return Ok(Feed(tide));
            if (url.Contains("/feed/", StringComparison.Ordinal)) return Ok(Feed());
            if (url == tide && ++tideAsked == 1) return Status(503);
            if (url == tide) return Ok(Golden.Fixture($"jma/{Fukushindo}"));
            return Status(404);
        });
        using var cts = new CancellationTokenSource();
        await Sources.Jma.JmaWeatherSource(ctx, WeatherOptions(h, StopAfter(cts, 20, () => clock.Now += TimeSpan.FromMinutes(1)), clock)).RunAsync(cts.Token);
        Assert.AreEqual(2, tideAsked);
    }

    [TestMethod]
    public async Task 定時のフィードから府県予報区ごとに新しい1通だけを取る()
    {
        var ctx = new Context();
        const string newer = "https://example.invalid/data/20241014020000_0_VPFW60_370000.xml";
        const string older = "https://example.invalid/data/20241013080000_0_VPFW60_370000.xml";
        var h = new Handler(r =>
        {
            var url = Url(r);
            if (url.EndsWith("regular.xml", StringComparison.Ordinal) || url.EndsWith("regular_l.xml", StringComparison.Ordinal)) return Ok(Feed(newer, older));
            if (url.Contains("/feed/", StringComparison.Ordinal)) return Ok(Feed());
            if (url == newer) return Ok(Golden.Fixture("jma/69_01_01_241031_VPFW60.xml"));
            return Status(404);
        });
        using var cts = new CancellationTokenSource();
        await Sources.Jma.JmaWeatherSource(ctx, WeatherOptions(h, StopAfter(cts, 1))).RunAsync(cts.Token);
        Assert.DoesNotContain(older, h.Calls.Select(c => c.Url).ToList());
        var item = Assert.IsInstanceOfType<OutlookItem>(ctx.Got[0].Items[0]);
        Assert.AreEqual("VPFW60-370000", item.Outlook.Id);
    }

    [TestMethod]
    public async Task 読めない電文も原文を残して理由を付ける()
    {
        var ctx = new Context();
        var h = new Handler(r =>
        {
            var url = Url(r);
            if (url.EndsWith("eqvol_l.xml", StringComparison.Ordinal)) return Status(304);
            if (url.EndsWith("eqvol.xml", StringComparison.Ordinal)) return Ok(MadeFeed);
            return Ok("<Report><Head/></Report>");
        });
        using var cts = new CancellationTokenSource();
        await Sources.Jma.JmaSource(ctx, Options(h, StopAfter(cts, 1))).RunAsync(cts.Token);
        Assert.HasCount(3, ctx.Got);
        Assert.IsTrue(ctx.Got.TrueForAll(m => m.Items.Count == 0 && m.Error == "Error: ReportDateTime がありません" && m.Body is not null));
    }
}
