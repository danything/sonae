using System.Diagnostics;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;
using static Sonae.Tests.AxisSourceTests;

namespace Sonae.Tests;

/// <summary>AXIS と気象庁のフィードの同じ電文 (tests/axis-jmx.test.ts の意図)。本物の Store につなぐ</summary>
[TestClass]
public sealed class AxisJmxStoreTests
{
    public TestContext TestContext { get; set; } = null!;

    const string Data = "https://www.data.jma.go.jp/developer/xml/data/";
    const string Key = Data + "20080613234615_0_VXSE52_010000.xml";
    const string Vxse52 = "jma/32-35_06_01_240613_VXSE52.xml";
    static readonly string Message = Golden.Fixture("axis/made-jmx-VXSE52.json");

    sealed class Db : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), $"sonae-axisjmx-{Guid.NewGuid():N}");
        public readonly Database Database;
        public readonly Store Store;
        public readonly Context Ctx;

        public Db()
        {
            Database = new Database(new Settings { DataDir = dir });
            Store = new Store(Database, () => "2026-12-20T00:00:00.000Z");
            Ctx = new Context(Store);
        }

        public void Dispose()
        {
            Database.Dispose();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    async Task Until(Func<bool> ok, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!ok())
        {
            if (sw.ElapsedMilliseconds > 5_000) Assert.Fail($"待ちきれませんでした: {what}");
            await Task.Delay(5, TestContext.CancellationToken);
        }
    }

    static string Token()
    {
        static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{B64("""{"alg":"HS256"}""")}.{B64($$"""{"exp":{{DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 * 86_400}}}""")}.c2ln";
    }

    /// <summary>AXIS の源を起こし、hello の後にメッセージを渡す。渡したものを受け終わるまで待つ</summary>
    async Task<List<string>> AxisDeliver(Context ctx, params string[] messages)
    {
        var logs = new List<string>();
        FakeSocket? socket = null;
        using var cts = new CancellationTokenSource();
        var src = Axis.Source(ctx, Token(), null, new AxisOptions
        {
            Http = new HttpClient(new Handler(r => r.RequestUri!.ToString() == Axis.ServerList
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"servers":["wss://ws.example.jp"]}""") }
                : new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError))),
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
            Sleep = (_, stop) => Fetching.Sleep(1e9, stop),
            Connect = (_, _) => socket = new FakeSocket(),
        });
        Assert.IsNotNull(src);
        var run = src.RunAsync(cts.Token);
        await Until(() => socket is not null, "つなぐ");
        socket!.Fire("hello");
        foreach (var m in messages) socket.Fire(m);
        // 1 通ずつ順に扱うので、最後に読まないチャンネルを 2 通送り、最後のものが読まれたら前のものは扱い終わっている
        socket.Fire("""{"channel":"done","message":{}}""");
        socket.Fire("""{"channel":"done","message":{}}""");
        await Until(() => socket.Pending == 0, "受ける");
        await cts.CancelAsync();
        await run;
        lock (logs) return [.. logs];
    }

    /// <summary>気象庁の高頻度フィードを 1 回読む。電文を取得した数を返す</summary>
    async Task<int> JmaOnce(Context ctx)
    {
        var feed = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom"><entry><title>震源に関する情報</title>
            <id>{Key}</id><updated>2008-06-13T23:46:15Z</updated>
            <link type="application/xml" href="{Key}"/></entry></feed>
            """;
        var telegrams = 0;
        using var cts = new CancellationTokenSource();
        var h = new Handler(r =>
        {
            var url = r.RequestUri!.ToString();
            if (url.EndsWith("eqvol.xml", StringComparison.Ordinal) || url.EndsWith("eqvol_l.xml", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(feed) };
            Interlocked.Increment(ref telegrams);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(Golden.Fixture(Vxse52)) };
        });
        await Jma.JmaSource(ctx, new JmaOptions
        {
            FeedUrl = "https://example.invalid/eqvol.xml",
            LongFeedUrl = "https://example.invalid/eqvol_l.xml",
            Http = new HttpClient(h),
            Log = _ => { },
            Sleep = (_, _) =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            },
        }).RunAsync(cts.Token);
        return telegrams;
    }

    [TestMethod]
    public async Task AXISが先なら気象庁の源と同じ鍵で入り_気象庁のフィードは同じ電文を取得しない()
    {
        using var db = new Db();
        await AxisDeliver(db.Ctx, Message);
        var got = db.Ctx.Got;
        // AXIS の源には同じ鍵で受けた時刻だけ (原文なし)、気象庁の源に電文
        Assert.AreSequenceEqual([("axis", Key, 0, true), ("jma", Key, 1, false)], got.Select(m => (m.Source, m.Key, m.Items.Count, m.Body is null)).ToList());
        Assert.AreEqual("VXSE52", got[1].Code);
        // 原文は AXIS の JSON のまま
        Assert.Contains("\"jmx-seismology\"", got[1].Body!);
        Assert.AreSequenceEqual(["quake"], db.Ctx.Events.Select(e => e.Type).ToList());
        Assert.IsTrue(db.Store.Seen("jma", Key));
        Assert.AreEqual(0, await JmaOnce(db.Ctx));
        Assert.HasCount(1, db.Ctx.Events);
    }

    [TestMethod]
    public async Task 気象庁のフィードが先なら後から着いた同じ電文は入れず_AXISの源に受けた時刻だけを残す()
    {
        using var db = new Db();
        Assert.AreEqual(1, await JmaOnce(db.Ctx));
        await AxisDeliver(db.Ctx, Message);
        Assert.AreSequenceEqual([("jma", 1), ("axis", 0)], db.Ctx.Got.Select(m => (m.Source, m.Items.Count)).ToList());
        Assert.IsTrue(db.Store.Seen("axis", Key));
        Assert.HasCount(1, db.Ctx.Events);
    }

    [TestMethod]
    public async Task どちらから受けても入るものは同じ_2回来ても1回だけ入る()
    {
        using var a = new Db();
        await AxisDeliver(a.Ctx, Message, Message);
        using var b = new Db();
        await JmaOnce(b.Ctx);
        Assert.HasCount(1, a.Ctx.Events);
        Assert.AreSequenceEqual(b.Ctx.Events.Select(e => e.Data).ToList(), a.Ctx.Events.Select(e => e.Data).ToList());
    }

    [TestMethod]
    public async Task 読まない種別は捨ててログにも出さない_形の違うものはログに出す()
    {
        var ctx = new Context();
        var msg = JsonNode.Parse(Message)!["message"]!.AsObject();
        string As(string channel, string uuid)
        {
            var m = msg.DeepClone().AsObject();
            m["uuid_"] = uuid;
            return new JsonObject { ["channel"] = channel, ["message"] = m }.ToJsonString();
        }
        var logs = await AxisDeliver(ctx,
            As("jmx-seismology", "20080613234615_0_VXSE62_010000"),
            As("jmx-meteorology", "20260101000000_0_VPWW53_250000"),
            As("jmx-volcanology", "20260101000000_0_VFVO56_010000"),
            As("jmx-meteorology", "61c1c5cf-f8e2-3bbd-8f30-b5bad6d5c8a6"));
        Assert.IsEmpty(ctx.Got);
        Assert.HasCount(1, logs.Where(l => l.Contains("uuid_", StringComparison.Ordinal)));
        Assert.IsFalse(logs.Exists(l => l.Contains("VPWW53", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task 戻したXMLが読めなければ気象庁の源には入れず_AXISの源に原文を残す()
    {
        using var db = new Db();
        var msg = JsonNode.Parse(Message)!.AsObject();
        msg["message"]!["Head"]!["ReportDateTime"] = "";
        await AxisDeliver(db.Ctx, msg.ToJsonString());
        var got = db.Ctx.Got;
        Assert.HasCount(1, got);
        Assert.AreEqual("axis", got[0].Source);
        Assert.AreEqual(Key, got[0].Key);
        Assert.Contains("\"jmx-seismology\"", got[0].Body!);
        Assert.Contains("ReportDateTime", got[0].Error!);
        Assert.IsFalse(db.Store.Seen("jma", Key));
        Assert.AreEqual(1, await JmaOnce(db.Ctx));
    }
}
