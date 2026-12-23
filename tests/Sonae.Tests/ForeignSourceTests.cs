using Sonae.Model;
using Sonae.Sources;
using static Sonae.Tests.ForeignKit;

namespace Sonae.Tests;

/// <summary>海外の地震と国際津波の情報源 (読み手と取り方)</summary>
[TestClass]
public sealed class ForeignSourceTests
{
    public TestContext TestContext { get; set; } = null!;

    static readonly string UsgsDay = Golden.Fixture("usgs/4.5_day.geojson");
    static readonly string[] EmscLines = Golden.Fixture("emsc/made-messages.jsonl").Trim().Split('\n');

    static ForeignReport Report(Incoming? m) =>
        m?.Items.FirstOrDefault() is ForeignItem f ? f.Report : throw new AssertFailedException("海外の地震ではない");

    static Advisory AdvisoryOf(Incoming? m) =>
        m?.Items.FirstOrDefault() is AdvisoryItem a ? a.Advisory : throw new AssertFailedException("お知らせではない");

    [TestMethod]
    public void USGSは地震ごとにidと更新の時刻を鍵にして読む()
    {
        var items = Usgs.Parse(UsgsDay);
        Assert.HasCount(3, items);
        Assert.AreEqual("us7000ty43@2026-11-13T20:33:12.040Z", items[0].Key);
        var r = Report(items[0]);
        Assert.AreEqual("2026-11-13T19:49:21.768Z", r.OriginTime);
        Assert.IsFalse(r.Tsunami ?? true);
    }

    [TestMethod]
    public void USGSは形式が違えば例外()
    {
        Assert.ThrowsExactly<FormatException>(() => Usgs.Parse("{}"));
        var e = Assert.ThrowsExactly<FormatException>(() => Usgs.Parse("<html>"));
        Assert.Contains("JSON", e.Message);
    }

    [TestMethod]
    public async Task USGSは最初に1日分それから1時間分を取り304は何もせず間隔は60秒より短くしない()
    {
        var ctx = new Context();
        var handler = new Handler((_, n) => n == 3 ? Status(304) : Ok(UsgsDay, ("last-modified", "Fri, 13 Nov 2026 21:46:30 GMT")));
        var waits = new List<double>();
        using var stop = new CancellationTokenSource();
        var source = Usgs.Source(ctx, new HttpClient(handler), o => o with { IntervalMs = 1000, Sleep = SleepThenStop(waits, stop, 2) });
        await source.RunAsync(stop.Token);
        Assert.AreSequenceEqual(new[] { Usgs.DayFeed, Usgs.Feed, Usgs.Feed }, handler.Calls.Select(c => c.Url).ToArray());
        // 2 回目からは If-Modified-Since を付ける
        Assert.AreEqual("Fri, 13 Nov 2026 21:46:30 GMT", handler.Calls[2].Headers.GetValueOrDefault("if-modified-since"));
        // 1 日分と 1 時間分で同じ地震は 1 回だけ渡す
        Assert.HasCount(3, ctx.Got);
        Assert.AreSequenceEqual(new double[] { 60_000, 60_000 }, waits.ToArray());
        Assert.AreEqual("stopped", source.Status().State);
    }

    [TestMethod]
    public async Task 失敗したら間隔を倍々に空け読めない形式でも止まらない()
    {
        var ctx = new Context();
        var handler = new Handler((_, n) => n == 1 ? Status(503) : Ok("<html>形が変わった</html>"));
        var waits = new List<double>();
        using var stop = new CancellationTokenSource();
        var source = Usgs.Source(ctx, new HttpClient(handler), o => o with
        {
            Url = "https://example.invalid/feed",
            BackfillUrl = null,
            MaxBackoffMs = 200_000,
            Log = _ => { },
            Sleep = SleepThenStop(waits, stop, 4),
        });
        await source.RunAsync(stop.Token);
        Assert.AreSequenceEqual(new double[] { 60_000, 120_000, 200_000, 200_000 }, waits.ToArray());
        Assert.Contains("JSON", source.Status().LastError ?? "");
    }

    [TestMethod]
    [DataRow("usgs", new double[] { 60_000, 120_000, 120_000, 120_000, 120_000, 900_000 })]
    [DataRow("cwa", new double[] { 120_000, 240_000, 480_000, 900_000, 900_000, 900_000 })]
    public async Task 答えが返らない失敗は2分まで429と中央氣象署は15分まで空ける(string id, double[] expected)
    {
        var handler = new Handler((_, n) => n switch
        {
            6 => Status(429),
            _ when n % 2 == 0 => throw new TaskCanceledException("時間切れ"),
            _ => throw new HttpRequestException("つながらない"),
        });
        var waits = new List<double>();
        using var stop = new CancellationTokenSource();
        PollOptions With(PollOptions o) => o with { BackfillUrl = null, Log = _ => { }, Sleep = SleepThenStop(waits, stop, 6) };
        var http = new HttpClient(handler);
        var source = id == "cwa" ? Cwa.Source(new Context(), http, "k", With)! : Usgs.Source(new Context(), http, With);
        await source.RunAsync(stop.Token);
        Assert.AreSequenceEqual(expected, waits.ToArray());
    }

    [TestMethod]
    public void EMSCはM4_5以上の地震だけを読む()
    {
        var m = EmscSource.Parse(EmscLines[0]);
        Assert.IsNotNull(m);
        Assert.AreEqual("20261113_0000198@2026-11-13T19:53:40.000Z", m.Key);
        var r = Report(m);
        Assert.AreEqual("2026-11-13T19:49:22.400Z", r.OriginTime);
        Assert.AreEqual(12, r.DepthKm);
        Assert.IsNull(EmscSource.Parse(EmscLines[1]));
        Assert.IsNull(EmscSource.Parse(EmscLines[2]));
        Assert.IsNull(EmscSource.Parse("""{"action":"delete"}"""));
        Assert.ThrowsExactly<FormatException>(() => EmscSource.Parse("not json"));
    }

    [TestMethod]
    public async Task EMSCはつないで受け読めない1通は捨て切れたら間を置いて張り直す()
    {
        var ctx = new Context();
        var urls = new List<string>();
        var waits = new List<double>();
        using var stop = new CancellationTokenSource();
        var source = new EmscSource(ctx, new EmscOptions
        {
            Connect = url =>
            {
                urls.Add(url);
                return new Socket([EmscLines[0], "壊れた", EmscLines[1], EmscLines[0]]);
            },
            Backoff = new Backoff(5_000, 120_000, () => 1),
            Log = _ => { },
            Sleep = SleepThenStop(waits, stop, 2),
        });
        await source.RunAsync(stop.Token);
        Assert.AreSequenceEqual(new[] { EmscSource.Ws, EmscSource.Ws }, urls.ToArray());
        // 同じ地震の同じ更新は 1 回だけ。小さい地震と壊れた 1 通は渡さない
        Assert.HasCount(1, ctx.Got);
        Assert.AreSequenceEqual(new double[] { 5_000, 10_000 }, waits.ToArray());
    }

    [TestMethod]
    public void GeoNetは取り消された地震を除いて読む()
    {
        var items = Geonet.Parse(Golden.Fixture("geonet/quake-mmi4.json"));
        Assert.HasCount(2, items);
        var r = Report(items[0]);
        Assert.AreEqual("2026p829637", r.SourceId);
        Assert.AreEqual(4.1, r.Magnitude);
        Assert.ThrowsExactly<FormatException>(() => Geonet.Parse("[]"));
    }

    [TestMethod]
    public async Task GeoNetはAcceptを付け2分ごとに取る()
    {
        var ctx = new Context();
        var handler = new Handler((_, _) => Ok(Golden.Fixture("geonet/quake-mmi4.json")));
        var waits = new List<double>();
        using var stop = new CancellationTokenSource();
        var source = Geonet.Source(ctx, new HttpClient(handler), o => o with { Sleep = SleepThenStop(waits, stop, 1) });
        await source.RunAsync(stop.Token);
        Assert.AreEqual(Geonet.Url, handler.Calls[0].Url);
        Assert.AreEqual("application/vnd.geo+json;version=2", handler.Calls[0].Headers.GetValueOrDefault("accept"));
        Assert.HasCount(2, ctx.Got);
        Assert.AreSequenceEqual(new double[] { 120_000 }, waits.ToArray());
    }

    [TestMethod]
    public void CWAは台湾の時刻で読み読めない項目は飛ばす()
    {
        Assert.AreEqual("2026-11-13T02:20:30.000Z", Cwa.ToIso("2026-11-13 10:20:30"));
        Assert.IsNull(Cwa.ToIso("不明"));
        var items = Cwa.Parse(Golden.Fixture("cwa/made-E-A0015-001.json"));
        Assert.HasCount(1, items);
        Assert.AreEqual("115123", Report(items[0]).SourceId);
        Assert.ThrowsExactly<FormatException>(() => Cwa.Parse("""{"success":"false"}"""));
    }

    sealed class LeakingHandler : HttpMessageHandler
    {
        // HTTP の例外の文に URL が入る場合
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException($"Unable to connect: {request.RequestUri}");
    }

    [TestMethod]
    public async Task CWAは取れなかったとき授権碼をログにも状態の欄にも出さない()
    {
        var logs = new List<string>();
        using var stop = new CancellationTokenSource();
        var source = Cwa.Source(new Context(), new HttpClient(new LeakingHandler()), "CWA-SECRET-123", o => o with
        {
            Log = logs.Add,
            Sleep = (_, _) =>
            {
                stop.Cancel();
                return Task.CompletedTask;
            },
        });
        Assert.IsNotNull(source);
        await source.RunAsync(stop.Token);
        var all = string.Join("\n", logs);
        Assert.DoesNotContain("CWA-SECRET-123", all);
        Assert.Contains("Authorization=***", all);
        Assert.DoesNotContain("CWA-SECRET-123", source.Status().LastError ?? "");
    }

    [TestMethod]
    public async Task CWAは授権碼が無ければ作らずあればqueryで渡す()
    {
        using var http = new HttpClient(new LeakingHandler());
        Assert.IsNull(Cwa.Source(new Context(), http, null));
        Assert.IsNull(Cwa.Source(new Context(), http, "  "));
        var handler = new Handler((_, _) => Ok(Golden.Fixture("cwa/made-E-A0015-001.json")));
        using var stop = new CancellationTokenSource();
        var source = Cwa.Source(new Context(), new HttpClient(handler), " CWA TEST&", o => o with
        {
            Sleep = (_, _) =>
            {
                stop.Cancel();
                return Task.CompletedTask;
            },
        });
        Assert.IsNotNull(source);
        await source.RunAsync(stop.Token);
        Assert.AreEqual($"{Cwa.Url}?Authorization=CWA+TEST%26&format=JSON&limit=10", handler.Calls[0].Url);
        Assert.AreEqual("application/json", handler.Calls[0].Headers.GetValueOrDefault("accept"));
    }

    [TestMethod]
    public void PTWCは電報1つをお知らせにする()
    {
        var items = Ptwc.Parse(Golden.Fixture("ptwc/PHEBAtom.xml"));
        Assert.HasCount(1, items);
        Assert.AreEqual("urn:uuid:4e58fbfd-f504-4705-9b75-a82babbdde3c", items[0].Key);
        var a = AdvisoryOf(items[0]);
        Assert.AreEqual("PTWC-4e58fbfd-f504-4705-9b75-a82babbdde3c", a.Id);
        Assert.AreEqual("Information", a.SerialName);
        Assert.AreEqual("TSUNAMI INFORMATION STATEMENT NUMBER 1", a.Headline);
        Assert.AreEqual("地域: ABOUT 84 MILES NORTHWEST OF ISLA MONA\n規模 (速報): 4.9(Mwp)\n震央: 緯度 18.6・経度 -69.1", a.Text);
        // 原文は受けた電報の字のまま
        Assert.StartsWith("<entry>", items[0].Body ?? "");
    }

    [TestMethod]
    public void PTWCはAtomでなければ例外で入れ子のタグも残さない()
    {
        Assert.ThrowsExactly<FormatException>(() => Ptwc.Parse("<html></html>"));
        Assert.IsEmpty(Ptwc.Parse("<feed><title>x</title></feed>"));
        // XML として読めないものは、その回を捨てる (タグは残さない)
        Assert.ThrowsExactly<System.Xml.XmlException>(() => Ptwc.Parse(
            "<feed><title>T</title><entry><id>urn:uuid:x</id><updated>2026-11-13T16:43:19Z</updated><title><scr<b>ipt>x</title></entry></feed>"));
        // 文字として入った山括弧 (&lt;) は字に戻す (画面には字として出す)
        var a = AdvisoryOf(Ptwc.Parse(
            "<feed><title>T</title><entry><id>urn:uuid:x</id><updated>2026-11-13T16:43:19Z</updated><title>&lt;scr&lt;b&gt;ipt&gt;x</title></entry></feed>")[0]);
        Assert.AreEqual("地域: <scr<b>ipt>x", a.Text);
    }

    [TestMethod]
    public async Task PTWCは60秒ごとに取り同じ電報は1回だけ渡す()
    {
        var ctx = new Context();
        var handler = new Handler((_, _) => Ok(Golden.Fixture("ptwc/PHEBAtom.xml")));
        var waits = new List<double>();
        using var stop = new CancellationTokenSource();
        var source = Ptwc.Source(ctx, new HttpClient(handler), o => o with { IntervalMs = 5_000, Sleep = SleepThenStop(waits, stop, 2) });
        await source.RunAsync(stop.Token);
        Assert.AreSequenceEqual(new[] { Ptwc.Feed, Ptwc.Feed }, handler.Calls.Select(c => c.Url).ToArray());
        Assert.HasCount(1, ctx.Got);
        Assert.AreSequenceEqual(new double[] { 60_000, 60_000 }, waits.ToArray());
    }

    [TestMethod]
    public void 国際津波の一覧は新しい順で形の違う項目は飛ばし配列でなければ例外()
    {
        var list = BosaiTsunami.ParseList(Golden.Fixture("jma-bosai/list.json"));
        Assert.IsGreaterThanOrEqualTo(4, list.Count);
        Assert.AreEqual(new BosaiTsunami.ListItem("2026-10-25T02:20:00Z", "20261025022014_0_WEPA40_RJTD.txt", "+28.0", "+139.9", 473, 7), list[0]);
        Assert.IsEmpty(BosaiTsunami.ParseList("""[{"fname":"../../etc/passwd","time":"x"}]"""));
        Assert.ThrowsExactly<FormatException>(() => BosaiTsunami.ParseList("""{"list":[]}"""));
        Assert.ThrowsExactly<FormatException>(() => BosaiTsunami.ParseList("<html>"));
    }

    [TestMethod]
    public async Task 国際津波は新しい電報の本文を1回だけ取りお知らせにする()
    {
        const string fname = "20261025022014_0_WEPA40_RJTD.txt";
        var ctx = new Context();
        var handler = new Handler((url, _) =>
            url == BosaiTsunami.List ? Ok(Golden.Fixture("jma-bosai/list.json"), ("etag", "\"e1\""))
            : url == BosaiTsunami.TextUrl(fname) ? Ok(Golden.Fixture($"jma-bosai/{fname}"))
            : Status(404));
        var waits = new List<double>();
        using var stop = new CancellationTokenSource();
        var source = BosaiTsunami.Source(ctx, new HttpClient(handler), o => o with { Sleep = SleepThenStop(waits, stop, 2), Log = _ => { } });
        await source.RunAsync(stop.Token);
        // 1 回目: 一覧と本文 (取れたのは fixture の 1 つだけ)。2 回目: 一覧だけ (取れなかった本文は 30 分取り直さない)
        var lists = handler.Calls.Where(c => c.Url == BosaiTsunami.List).ToList();
        var texts = handler.Calls.Select(c => c.Url).Where(u => u != BosaiTsunami.List).ToList();
        Assert.HasCount(2, lists);
        Assert.HasCount(texts.Count, texts.Distinct());
        Assert.HasCount(1, ctx.Got);
        var a = AdvisoryOf(ctx.Got[0]);
        Assert.AreEqual("WEPA40-20261025022014_0_WEPA40_RJTD", a.Id);
        Assert.AreEqual("TSUNAMI BULLETIN NUMBER 001", a.SerialName);
        Assert.AreEqual("2026-10-25T02:20:14.000Z", a.ReportedAt);
        Assert.AreEqual("M7.0・深さ 473 km・北緯 28.0 東経 139.9。THERE IS NO POSSIBILITY OF A TSUNAMI", a.Headline);
        Assert.Contains("ISSUED BY NWPTAC(JMA)", a.Text);
        Assert.AreSequenceEqual(new double[] { 60_000, 60_000 }, waits.ToArray());
        // 取り残しがあるので、2 回目も一覧に ETag を付けない (304 にせず読み直す)
        Assert.IsFalse(lists[1].Headers.ContainsKey("if-none-match"));
        Assert.AreEqual("stopped", source.Status().State);
    }

    [TestMethod]
    public async Task 国際津波の一覧の形式が変わったらその回を捨てて状態にエラーを出す()
    {
        var ctx = new Context();
        var handler = new Handler((_, _) => Ok("""{"new":"shape"}"""));
        var waits = new List<double>();
        using var stop = new CancellationTokenSource();
        var source = BosaiTsunami.Source(ctx, new HttpClient(handler), o => o with { Sleep = SleepThenStop(waits, stop, 2), Log = _ => { } });
        await source.RunAsync(stop.Token);
        Assert.IsEmpty(ctx.Got);
        Assert.Contains("配列", source.Status().LastError ?? "");
        Assert.AreSequenceEqual(new double[] { 60_000, 120_000 }, waits.ToArray());
    }

    [TestMethod]
    public void JSの数の書き方と読み方()
    {
        Assert.AreEqual("1e+21", JsNumber.Text(1e21));
        Assert.AreEqual("100000000000000000000", JsNumber.Text(1e20));
        Assert.AreEqual("1e-7", JsNumber.Text(1e-7));
        Assert.AreEqual("0.000001", JsNumber.Text(1e-6));
        Assert.AreEqual("-1.5", JsNumber.Text(-1.5));
        Assert.AreEqual("1.5e+29", JsNumber.Text(1.5e29));
        Assert.AreEqual("0.0", ForeignJs.ToFixed(-0.0, 1));
        Assert.AreEqual("1.00", ForeignJs.ToFixed(1.005, 2));
        Assert.AreEqual("4.3", ForeignJs.ToFixed(4.25, 1));
        Assert.AreEqual("-0.00", ForeignJs.ToFixed(-0.001, 2));
        Assert.AreEqual("10", ForeignJs.ToFixed(9.5, 0));
        Assert.AreEqual(-2, ForeignJs.Round(-2.5));
        Assert.AreEqual(3, ForeignJs.Round(2.5));
        Assert.AreEqual(16, ForeignJs.ToNumber(" 0x10 "));
        Assert.IsTrue(double.IsNaN(ForeignJs.ToNumber("1_000")));
        Assert.AreEqual("""{"1":2,"b":"\u0001あ","a":[1.5,null]}""", ForeignJs.Stringify(ForeignJs.ParseJson("""{"b":"\u0001あ","1":1,"a":[1.50,null],"1":2}""")));
    }
}
