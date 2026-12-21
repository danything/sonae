using System.Globalization;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>潮位観測情報の遅れを測る (tests/tide-probe.test.ts の意図)</summary>
[TestClass]
public sealed class TideProbeTests
{
    public TestContext TestContext { get; set; } = null!;

    static long Ms(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    static readonly long Now = Ms("2026-11-16T10:30:00Z");

    internal static Tsunami TsunamiOf(string grade, string status = "normal", bool ended = false, bool cancelled = false) => new()
    {
        Id = "t1",
        EventIds = ["20261116190000"],
        Status = status,
        IssuedAt = "2026-11-16T10:00:00Z",
        Areas = [new TsunamiArea { Name = "岩手県", Grade = grade, KindName = "" }],
        Observations = [],
        Cancelled = cancelled,
        Ended = ended,
        Provisional = false,
        Sources = ["jma"],
        UpdatedAt = "2026-11-16T10:00:00Z",
    };

    internal static Quake QuakeOf(string? maxInt, string? origin = "2026-11-16T10:00:00Z", string status = "normal", bool cancelled = false,
        List<string>? comments = null, string updatedAt = "2026-11-16T10:00:00Z") => new()
        {
            Id = "q1",
            Status = status,
            OriginTime = origin,
            MaxInt = maxInt,
            Areas = [],
            Stations = [],
            Comments = comments ?? [],
            Foreign = false,
            Cancelled = cancelled,
            Provisional = false,
            Sources = ["jma"],
            Reports = [],
            UpdatedAt = updatedAt,
        };

    internal static WeatherWarning WarningOf(string code, int level, string status = "normal", bool noAreas = false) => new()
    {
        Id = $"{code}-020000",
        Code = code,
        Office = new CodeName { Code = "020000", Name = "岩手県" },
        Status = status,
        InfoType = "発表",
        ReportedAt = "2026-11-16T10:00:00Z",
        Title = "",
        Headline = "",
        Areas = noAreas ? [] : [new WarningArea { Code = "0320200", Name = "宮古市", Kinds = [new WarningKind { Code = "07", Name = "波浪警報", Level = level, Status = "発表" }] }],
        Released = [],
        UpdatedAt = "2026-11-16T10:00:00Z",
    };

    static ProbeState State(Tsunami[]? t = null, Quake[]? q = null, WeatherWarning[]? w = null) => new(t ?? [], q ?? [], w ?? []);

    [TestMethod]
    public void 津波は警報と注意報で動き予報だけや終わったものでは動かない()
    {
        foreach (var g in new[] { "major", "warning", "watch" })
            Assert.AreSequenceEqual(new[] { "tsunami" }, TideProbe.Triggers(State([TsunamiOf(g)]), Now).ToArray());
        foreach (var t in new[] { TsunamiOf("forecast"), TsunamiOf("warning", ended: true), TsunamiOf("warning", cancelled: true), TsunamiOf("warning", "training") })
            Assert.IsEmpty(TideProbe.Triggers(State([t]), Now));
    }

    [TestMethod]
    public void 地震は震度5弱以上か津波に触れたコメントで発生から2時間だけ動く()
    {
        static bool On(Quake q, long? now = null) => TideProbe.Triggers(State(q: [q]), now ?? Now).Contains("quake");
        Assert.IsTrue(On(QuakeOf("5-")));
        Assert.IsTrue(On(QuakeOf("7")));
        Assert.IsTrue(On(QuakeOf("5-?")));
        Assert.IsFalse(On(QuakeOf("4")));
        Assert.IsTrue(On(QuakeOf("3", comments: ["津波注意報を発表しています。"])));
        Assert.IsFalse(On(QuakeOf("3", comments: ["この地震による津波の心配はありません。"])));
        var origin = Ms("2026-11-16T10:00:00Z");
        Assert.IsTrue(On(QuakeOf("6-"), origin + (long)TideProbe.QuakeWindowMs - 1));
        Assert.IsFalse(On(QuakeOf("6-"), origin + (long)TideProbe.QuakeWindowMs));
        // 発生の時刻が無い (震度速報だけ) なら更新の時刻から数える
        Assert.IsTrue(On(QuakeOf("5+", origin: null, updatedAt: "2026-11-16T09:00:00Z")));
        Assert.IsFalse(On(QuakeOf("6+", cancelled: true)));
        Assert.IsFalse(On(QuakeOf("6+", status: "test")));
    }

    [TestMethod]
    public void 津波に触れたコメントは心配と影響が無いものを外し海面変動は入れる()
    {
        Assert.IsFalse(TideProbe.TsunamiComment("この地震による津波の心配はありません。"));
        Assert.IsFalse(TideProbe.TsunamiComment("この地震による日本への津波の影響はありません。"));
        Assert.IsTrue(TideProbe.TsunamiComment("若干の海面変動が予想されますが、被害の心配はありません。"));
        Assert.IsTrue(TideProbe.TsunamiComment("津波の有無を調査中です。"));
        Assert.IsTrue(TideProbe.TsunamiComment("震源の近傍で津波発生の可能性があります。"));
        Assert.IsFalse(TideProbe.TsunamiComment("今後の情報に注意してください。"));
    }

    [TestMethod]
    public void 波浪は波浪警報で動き注意報やほかの現象では動かない()
    {
        static bool On(WeatherWarning w) => TideProbe.Triggers(State(w: [w]), Now).Contains("wave");
        Assert.IsTrue(On(WarningOf("VPWW59", 3)));
        Assert.IsTrue(On(WarningOf("VPWW59", 5)));
        Assert.IsFalse(On(WarningOf("VPWW59", 2)));
        Assert.IsFalse(On(WarningOf("VPWW58", 3)));
        Assert.IsFalse(On(WarningOf("VPWW59", 3, "training")));
        Assert.IsFalse(On(WarningOf("VPWW59", 3, noAreas: true)));
    }

    [TestMethod]
    public void 理由は重なれば全部並べる()
    {
        Assert.AreSequenceEqual(new[] { "tsunami", "quake", "wave" },
            TideProbe.Triggers(State([TsunamiOf("watch")], [QuakeOf("5-")], [WarningOf("VPWW59", 3)]), Now).ToArray());
    }

    [TestMethod]
    public void tide_time_jsonは時差の付いたtimeを読みほかは例外()
    {
        Assert.AreEqual(Ms("2026-11-16T10:14:45Z"), TideProbe.ParseTime("""{"time":"2026-11-16T19:14:45+09:00"}"""));
        foreach (var bad in new[] { "<html>", "{}", """{"time":123}""", """{"time":"2026-11-16T19:14:45"}""", """{"time":"x"}""", "null" })
            Assert.ThrowsExactly<FormatException>(() => TideProbe.ParseTime(bad));
    }

    /// <summary>応答を順に返す HTTP</summary>
    static ForeignKit.Handler Fake(params Func<HttpResponseMessage>[] responses)
    {
        var queue = new Queue<Func<HttpResponseMessage>>(responses);
        return new ForeignKit.Handler((_, _) => queue.Count > 0 ? queue.Dequeue()() : throw new InvalidOperationException("応答がありません"));
    }

    static Func<HttpResponseMessage> Tide(string time, string modified, string etag = "\"a\"") =>
        () => ForeignKit.Ok($$"""{"time":"{{time}}"}""", ("last-modified", modified), ("etag", etag));

    [TestMethod]
    public async Task 動かす理由が無ければ取らずあればtide_time_jsonだけを取り更新ごとに1行を足す()
    {
        using var t = new TempDb();
        var now = Ms("2026-11-16T10:28:00Z");
        var s = State();
        var logs = new List<string>();
        var handler = Fake(
            Tide("2026-11-16T19:14:45+09:00", "Mon, 16 Nov 2026 10:27:20 GMT"),
            () => ForeignKit.Status(304),
            Tide("2026-11-16T19:14:45+09:00", "Mon, 16 Nov 2026 10:27:20 GMT", "\"b\""),
            Tide("2026-11-16T19:24:45+09:00", "Mon, 16 Nov 2026 10:37:20 GMT", "\"c\""));
        using var http = new HttpClient(handler);
        var probe = new TideProbe(t.Db, new TideProbeOptions { State = () => s, Http = http, Log = logs.Add, Now = () => now });
        var stop = TestContext.CancellationToken;

        Assert.IsNull(await probe.Step(stop));
        Assert.IsEmpty(handler.Calls);

        s = State([TsunamiOf("warning")]);
        var first = await probe.Step(stop);
        Assert.AreEqual(TideProbe.TimeUrl, handler.Calls[0].Url);
        Assert.Contains("sonae", handler.Calls[0].Headers["user-agent"]);
        Assert.IsNotNull(first);
        Assert.AreEqual(new TideRow("2026-11-16T10:28:00.000Z", "2026-11-16T10:14:45.000Z", "2026-11-16T10:27:20.000Z", 795, 755, first.Triggers, true), first);
        Assert.AreSequenceEqual(new[] { "tsunami" }, first.Triggers.ToArray());

        // 304 と、中の時刻が同じ 200 は足さない。次の回は控えたヘッダーを付ける
        now += 60_000;
        Assert.IsNull(await probe.Step(stop));
        Assert.AreEqual("\"a\"", handler.Calls[1].Headers["if-none-match"]);
        Assert.AreEqual("Mon, 16 Nov 2026 10:27:20 GMT", handler.Calls[1].Headers["if-modified-since"]);
        now += 60_000;
        Assert.IsNull(await probe.Step(stop));

        now = Ms("2026-11-16T10:38:00Z");
        s = State([TsunamiOf("warning")], w: [WarningOf("VPWW59", 3)]);
        var second = await probe.Step(stop);
        Assert.IsNotNull(second);
        Assert.AreEqual(795, second.FetchDelaySec);
        Assert.IsTrue(second.AfterGap);
        Assert.AreSequenceEqual(new[] { "tsunami", "wave" }, second.Triggers.ToArray());

        var rows = t.Db.Use(c => Sql.Rows(c, "SELECT data_time, triggers FROM tide_latency ORDER BY id", r => $"{r.GetString(0)} {r.GetString(1)}"));
        Assert.AreSequenceEqual(new[] { "2026-11-16T10:14:45.000Z tsunami", "2026-11-16T10:24:45.000Z tsunami,wave" }, rows.ToArray());
        Assert.AreSequenceEqual(new[]
        {
            "tide-latency data=2026-11-16T10:14:45.000Z fetched=2026-11-16T10:28:00.000Z lastModified=2026-11-16T10:27:20.000Z fetchDelay=795s modifiedDelay=755s triggers=tsunami afterGap=1",
            "tide-latency data=2026-11-16T10:24:45.000Z fetched=2026-11-16T10:38:00.000Z lastModified=2026-11-16T10:37:20.000Z fetchDelay=795s modifiedDelay=755s triggers=tsunami,wave afterGap=1",
        }, logs.Where(l => l.StartsWith("tide-latency ", StringComparison.Ordinal)).ToArray());

        // 再起動の後は、DB の最後の行と同じ更新を足さない
        using var http2 = new HttpClient(Fake(Tide("2026-11-16T19:24:45+09:00", "Mon, 16 Nov 2026 10:37:20 GMT")));
        var again = new TideProbe(t.Db, new TideProbeOptions { State = () => s, Http = http2, Log = _ => { }, Now = () => now });
        Assert.IsNull(await again.Step(stop));
    }

    [TestMethod]
    public async Task 一分ごとに続けて取れた回はafterGapにならない()
    {
        using var t = new TempDb();
        var now = Ms("2026-11-16T10:36:20Z");
        using var http = new HttpClient(Fake(
            Tide("2026-11-16T19:14:45+09:00", "Mon, 16 Nov 2026 10:27:20 GMT"),
            Tide("2026-11-16T19:24:45+09:00", "Mon, 16 Nov 2026 10:37:20 GMT")));
        var probe = new TideProbe(t.Db, new TideProbeOptions { State = () => State([TsunamiOf("watch")]), Http = http, Log = _ => { }, Now = () => now });
        var first = await probe.Step(TestContext.CancellationToken);
        Assert.IsNotNull(first);
        Assert.IsTrue(first.AfterGap);
        now += 60_000;
        var r = await probe.Step(TestContext.CancellationToken);
        Assert.IsNotNull(r);
        Assert.IsFalse(r.AfterGap);
        Assert.AreEqual(755, r.FetchDelaySec);
    }

    [TestMethod]
    public async Task 失敗しても取得は止まらずログに出力して間隔を空ける()
    {
        using var t = new TempDb();
        using var cts = new CancellationTokenSource();
        var waits = new List<double>();
        var logs = new List<string>();
        using var http = new HttpClient(Fake(
            () => ForeignKit.Status(500),
            () => ForeignKit.Ok("<html>"),
            Tide("2026-11-16T19:14:45+09:00", "Mon, 16 Nov 2026 10:27:20 GMT")));
        var probe = new TideProbe(t.Db, new TideProbeOptions
        {
            State = () => State([TsunamiOf("major")]),
            Http = http,
            Log = logs.Add,
            Now = () => Now,
            Sleep = (ms, _) =>
            {
                waits.Add(ms);
                if (waits.Count == 3) cts.Cancel();
                return Task.CompletedTask;
            },
        });
        await probe.RunAsync(cts.Token);
        Assert.AreSequenceEqual(new double[] { 60_000, 120_000, 60_000 }, waits.ToArray());
        Assert.HasCount(2, logs.Where(l => l.StartsWith("[tide-probe] 測れませんでした", StringComparison.Ordinal)));
        Assert.Contains(l => l.StartsWith("tide-latency ", StringComparison.Ordinal), logs);
    }

    [TestMethod]
    public async Task 残すのは上限の行数と90日まで()
    {
        using var t = new TempDb();
        void Insert(string at) => t.Db.Use(c => Sql.Run(c, """
            INSERT INTO tide_latency (fetched_at, data_time, last_modified, fetch_delay_s,
              modified_delay_s, triggers, after_gap) VALUES (?, 'x', NULL, 0, NULL, 'wave', 1)
            """, at));
        async Task Step()
        {
            using var http = new HttpClient(Fake(Tide("2026-11-16T19:14:45+09:00", "Mon, 16 Nov 2026 10:27:20 GMT")));
            await new TideProbe(t.Db, new TideProbeOptions { State = () => State(w: [WarningOf("VPWW59", 3)]), Http = http, Log = _ => { }, Now = () => Now })
                .Step(TestContext.CancellationToken);
        }
        (long N, long Old) Count() => t.Db.Use(c => Sql.Rows(c, "SELECT COUNT(*), COALESCE(SUM(fetched_at < '2026-08-18'), 0) FROM tide_latency", r => (r.GetInt64(0), r.GetInt64(1)))[0]);
        // 行数の上限に届かなくても、90 日より古い行は消す
        Insert("2026-08-01T00:00:00.000Z");
        Insert("2026-11-16T00:00:00.000Z");
        await Step();
        Assert.AreEqual((2L, 0L), Count());
        // 90 日の中でも、上限を超えた分は古いほうから消す
        t.Db.Use(c =>
        {
            using var tx = c.BeginTransaction();
            for (var i = 0; i < TideProbe.KeepRows; i++)
                Sql.Run(c, "INSERT INTO tide_latency (fetched_at, data_time, last_modified, fetch_delay_s, modified_delay_s, triggers, after_gap) VALUES (?, 'x', NULL, 0, NULL, 'wave', 1)", "2026-11-16T00:00:00.000Z");
            tx.Commit();
        });
        await Step();
        Assert.AreEqual(TideProbe.KeepRows, Count().N);
    }
}
