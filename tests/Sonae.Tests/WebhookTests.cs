using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;
using static Sonae.Tests.PushKit;

namespace Sonae.Tests;

/// <summary>Webhook の本文と送り手 (URL の読み方は PushGoldenTests が golden と比べる)</summary>
[TestClass]
public sealed class WebhookTests
{
    public TestContext TestContext { get; set; } = null!;

    const string Discord = "https://discord.com/api/webhooks/123/secret-token";
    const string Slack = "https://hooks.slack.com/services/T000/B000/secret";
    const string Other = "http://homeassistant.local:8123/api/webhook/secret-id";
    const string Origin = "https://s.example";

    static PushPayload Payload() => Notify.PayloadOf(Notify.NoticeOf(Quake(), Now)!, true);

    static JsonObject Body(string url, PushPayload p, string? origin = Origin) => JsonNode.Parse(Webhooks.BodyOf(url, p, origin, Now))!.AsObject();

    static (NotifyKit.TempDb Kit, Webhooks Hooks, FakeHttp Http) Setup(Func<HttpRequestMessage, Task<HttpResponseMessage>>? respond = null, long? now = null)
    {
        var kit = new NotifyKit.TempDb();
        var fake = new FakeHttp(respond ?? (_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent))));
        var at = now ?? Now;
        return (kit, new Webhooks(kit.Db, new HttpClient(fake), Origin, () => at), fake);
    }

    static Func<HttpRequestMessage, Task<HttpResponseMessage>> Status(HttpStatusCode s) => _ => Task.FromResult(new HttpResponseMessage(s));

    static JsonObject Sent(FakeHttp http, int i) => JsonNode.Parse(http.Calls[i].Body)!.AsObject();

    [TestMethod]
    public void 見出しと本文に押すと開く画面のURLを添える()
    {
        var p = Payload();
        Assert.AreEqual($"{p.Title}\n{p.Body}\n{Origin}{p.Url}", Webhooks.TextOf(p, Other, Origin));
        // PUBLIC_URL が無ければ URL を付けない
        Assert.AreEqual($"{p.Title}\n{p.Body}", Webhooks.TextOf(p, Other, null));
    }

    [TestMethod]
    public void Discordはcontentだけでメンションを切りリンクの見本を出さない()
    {
        var p = Payload();
        var expected = new JsonObject
        {
            ["content"] = $"{p.Title}\n{p.Body}\n<{Origin}{p.Url}>",
            ["allowed_mentions"] = new JsonObject { ["parse"] = new JsonArray() },
        };
        Assert.IsNull(Golden.Diff(expected, Body(Discord, p), "$"));
        var content = (string)Body(Discord, p with { Body = new string('あ', 3000) }, null)["content"]!;
        Assert.HasCount(Webhooks.DiscordContentLimit, content);
        Assert.EndsWith("…", content);
        // サロゲートペアの字 (𩸽) を途中で切らない
        var astral = (string)Body(Discord, p with { Title = "", Body = string.Concat(Enumerable.Repeat("𩸽", 3000)) }, null)["content"]!;
        var runes = astral.EnumerateRunes().Select(r => r.ToString()).ToList();
        Assert.HasCount(Webhooks.DiscordContentLimit, runes);
        Assert.IsTrue(runes.SkipLast(1).All(c => c is "𩸽" or "\n"));
    }

    [TestMethod]
    public void Slackはtextのアンパサンドと山括弧を逃がしURLをリンクの形にする()
    {
        var p = Payload();
        Assert.AreEqual($"A &amp; &lt;B&gt;\nc\n<{Origin}{p.Url}>", (string)Body(Slack, p with { Title = "A & <B>", Body = "c" })["text"]!);
    }

    [TestMethod]
    public void ほかの送り先にはtextと機械が読む項目を送る()
    {
        var p = Payload();
        var expected = new JsonObject
        {
            ["text"] = $"{p.Title}\n{p.Body}\n{Origin}{p.Url}",
            ["title"] = p.Title,
            ["body"] = p.Body,
            ["tag"] = p.Tag,
            ["url"] = $"{Origin}{p.Url}",
            ["timestamp"] = Time.Iso((long)p.Timestamp),
            ["sentAt"] = Time.Iso(Now),
        };
        Assert.IsNull(Golden.Diff(expected, Body(Other, p), "$"));
    }

    [TestMethod]
    public void 送れなかった理由に例外の文を出さない()
    {
        Assert.AreEqual("つながりませんでした", WebPush.Failure(new HttpRequestException($"fetch failed: {Discord}")));
        Assert.AreEqual("つながりませんでした (ConnectionRefused)", WebPush.Failure(new HttpRequestException(Discord, new SocketException((int)SocketError.ConnectionRefused))));
        Assert.AreEqual("時間切れです", WebPush.Failure(new TaskCanceledException(Discord)));
    }

    [TestMethod]
    public async Task 条件に合うWebhookにだけ送り続報は同じ中身なら送らない()
    {
        var (kit, hooks, http) = Setup();
        using var _ = kit;
        hooks.Add("me", Discord, PushPrefs.Default);
        // 住んでいる地域 (東京都２３区) で震度 3 以上のときだけ
        hooks.Add("me", Other, PushPrefs.Default with { Quake = "nearby", Home = Tokyo });
        var first = Quake(q => q with { Areas = [new AreaIntensity { Code = "341", Name = "千葉県北西部", Int = "4" }] });
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(first));
        Assert.AreSequenceEqual(new[] { Discord }, http.Calls.Select(c => c.Url).ToArray());
        Assert.AreEqual("application/json", http.Calls[0].Headers["content-type"]);
        Assert.IsEmpty(await hooks.HandleAsync(first));
        Assert.AreSequenceEqual(new[] { "ok", "ok" }, await hooks.HandleAsync(Quake(q => q with { MaxInt = "5+" })));
        Assert.AreSequenceEqual(new[] { "ok", "ok" }, hooks.List("me").Select(w => w.LastStatus).ToArray());
    }

    [TestMethod]
    public async Task 鳴らさずに置き換える続報も新しい投稿として送る()
    {
        var (kit, hooks, http) = Setup();
        using var _ = kit;
        hooks.Add("me", Other, PushPrefs.Default);
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Quake()));
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Quake(q => q with { Magnitude = 5.3 })));
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Quake(q => q with { Cancelled = true })));
        Assert.AreSequenceEqual(new[] { "最大震度4 千葉県北西部", "最大震度4 千葉県北西部", "地震情報 (取消)" },
            Enumerable.Range(0, 3).Select(i => (string)Sent(http, i)["title"]!).ToArray());
        Assert.Contains("M5.3", (string)Sent(http, 1)["body"]!);
    }

    [TestMethod]
    public async Task 解除は前に送ったWebhookにだけ送る()
    {
        var (kit, hooks, http) = Setup();
        using var _ = kit;
        hooks.Add("me", Discord, PushPrefs.Default);
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Tsunami()));
        hooks.Add("me", Other, PushPrefs.Default);
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Tsunami(t => t with { Ended = true })));
        Assert.AreSequenceEqual(new[] { Discord, Discord }, http.Calls.Select(c => c.Url).ToArray());
    }

    [TestMethod]
    public async Task 返事が404と410でもWebhookを消さず直近の結果に残す()
    {
        foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.Gone })
        {
            var (kit, hooks, _) = Setup(Status(status));
            using var _k = kit;
            hooks.Add("me", Other, PushPrefs.Default);
            var code = ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.AreSequenceEqual(new[] { code }, await hooks.HandleAsync(Quake()));
            Assert.AreSequenceEqual(new[] { code }, hooks.List("me").Select(w => w.LastStatus).ToArray());
        }
    }

    [TestMethod]
    public async Task 送れなかったら理由を残し控えを消して次の続報で送り直す()
    {
        Func<Task<HttpResponseMessage>> next = () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var (kit, hooks, _) = Setup(_ => next());
        using var _k = kit;
        hooks.Add("me", Other, PushPrefs.Default);
        Assert.AreSequenceEqual(new[] { "500" }, await hooks.HandleAsync(Quake()));
        Assert.AreEqual("500", hooks.List("me")[0].LastStatus);
        Assert.AreEqual(0L, kit.Db.Use(c => (long)Sql.Scalar(c, "SELECT COUNT(*) FROM webhook_log")!));
        next = () => throw new HttpRequestException("x", new SocketException((int)SocketError.ConnectionRefused));
        Assert.AreSequenceEqual(new[] { "つながりませんでした (ConnectionRefused)" }, await hooks.HandleAsync(Quake()));
        next = () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Quake()));
    }

    [TestMethod]
    public async Task リダイレクトは追わない()
    {
        var (kit, hooks, _) = Setup(Status(HttpStatusCode.Found));
        using var _k = kit;
        hooks.Add("me", Other, PushPrefs.Default);
        Assert.AreSequenceEqual(new[] { "302 (リダイレクトは追いません)" }, await hooks.HandleAsync(Quake()));
    }

    [TestMethod]
    public void 登録は1人10まで条件の変更と解除は自分のものだけ()
    {
        var (kit, hooks, _) = Setup();
        using var _k = kit;
        for (var i = 0; i < Webhooks.Max; i++) Assert.IsNotNull(hooks.Add("me", $"{Other}/{i}", PushPrefs.Default));
        Assert.IsNull(hooks.Add("me", Other, PushPrefs.Default));
        Assert.IsNotNull(hooks.Add("you", Other, PushPrefs.Default));
        Assert.AreEqual(Webhooks.Max, hooks.SetPrefs("me", PushPrefs.Default with { Eew = "off" }));
        Assert.IsTrue(hooks.List("me").All(w => w.Prefs.Eew == "off"));
        Assert.AreEqual("everywhere", hooks.List("you")[0].Prefs.Eew);
        var first = hooks.List("me")[0].Id;
        Assert.IsFalse(hooks.Remove("you", first));
        Assert.IsTrue(hooks.Remove("me", first));
        Assert.HasCount(Webhooks.Max - 1, hooks.List("me"));
    }

    [TestMethod]
    public async Task 消したWebhookの控えも消える()
    {
        var (kit, hooks, _) = Setup();
        using var _k = kit;
        var id = hooks.Add("me", Other, PushPrefs.Default)!.Value;
        await hooks.HandleAsync(Quake());
        hooks.Remove("me", id);
        Assert.AreEqual(0L, kit.Db.Use(c => (long)Sql.Scalar(c, "SELECT COUNT(*) FROM webhook_log")!));
    }

    const string AxisAt = "2026-11-30T01:00:30.000Z";

    /// <summary>AXIS の作り物の電文を、受けたときと同じく Merge.Eew でまとめてイベントにする</summary>
    static List<SonaeEvent> AxisEvents()
    {
        Eew? e = null;
        return [.. new[] { "made-forecast.json", "made-warning.json", "made-cancel.json" }.Select((file, i) =>
        {
            var m = AxisJson.Parse(Golden.Fixture($"axis/{file}"));
            e = Merge.Eew(e, m.Report!, AxisAt) ?? e;
            return new SonaeEvent(i + 1, "eew", Json.Write(e!));
        })];
    }

    static string? Event(FakeHttp http, int i) => Sent(http, i)["event"]?.ToJsonString();

    [TestMethod]
    public async Task 緊急地震速報の予報警報取消に種類と警報か予報かと取消かを付ける()
    {
        var (kit, hooks, http) = Setup(now: (long)Time.Parse(AxisAt));
        using var _k = kit;
        hooks.Add("me", Other, PushPrefs.Default);
        foreach (var e in AxisEvents()) Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(e));
        Assert.AreSequenceEqual(new[]
        {
            """{"type":"eew","kind":"forecast","cancelled":false,"matched":true}""",
            """{"type":"eew","kind":"warning","cancelled":false,"matched":true}""",
            // 取消は matches がいつも false
            """{"type":"eew","kind":"warning","cancelled":true,"matched":false}""",
        }, Enumerable.Range(0, 3).Select(i => Event(http, i)).ToArray());
        Assert.AreEqual("緊急地震速報 (警報) 強い揺れに警戒", (string)Sent(http, 1)["title"]!);
    }

    [TestMethod]
    public async Task Slackにも付けDiscordには付けない()
    {
        var (kit, hooks, http) = Setup(now: (long)Time.Parse(AxisAt));
        using var _k = kit;
        hooks.Add("me", Discord, PushPrefs.Default);
        hooks.Add("me", Slack, PushPrefs.Default);
        Assert.AreSequenceEqual(new[] { "ok", "ok" }, await hooks.HandleAsync(AxisEvents()[0]));
        var discord = http.Calls.FindIndex(c => c.Url == Discord);
        var slack = http.Calls.FindIndex(c => c.Url == Slack);
        Assert.IsNull(Event(http, discord));
        Assert.AreEqual("""{"type":"eew","kind":"forecast","cancelled":false,"matched":true}""", Event(http, slack));
    }

    [TestMethod]
    public async Task 緊急地震速報のほかは種類と条件に合うかだけ()
    {
        var (kit, hooks, http) = Setup();
        using var _k = kit;
        hooks.Add("me", Other, PushPrefs.Default);
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Quake()));
        Assert.AreEqual("""{"type":"quake","matched":true}""", Event(http, 0));
    }

    [TestMethod]
    public async Task 地域の無い予報のあとに住んでいる地域の外の警報が来たら続報として送りmatchedをfalseにする()
    {
        var (kit, hooks, http) = Setup();
        using var _k = kit;
        hooks.Add("me", Other, PushPrefs.Default with { Eew = "nearby", Home = Tokyo });
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Eew()));
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Eew(e => e with { Kind = "warning", Serial = 2, WarnAreas = ["大阪府北部"] })));
        Assert.AreEqual("""{"type":"eew","kind":"warning","cancelled":false,"matched":false}""", Event(http, 1));
    }

    [TestMethod]
    public async Task 試しに送るにはeventを付けない()
    {
        var (kit, hooks, http) = Setup();
        using var _k = kit;
        hooks.Add("me", Other, PushPrefs.Default);
        Assert.AreEqual("ok", await hooks.SendAsync(hooks.List("me")[0], new PushPayload("t", "試し", "test", "/", true, false, Now)));
        Assert.IsNull(Event(http, 0));
    }

    [TestMethod]
    public async Task 警報の続報で予想の地域だけが増えたときは送らない()
    {
        var (kit, hooks, _) = Setup();
        using var _k = kit;
        hooks.Add("me", Other, PushPrefs.Default);
        Assert.AreSequenceEqual(new[] { "ok" }, await hooks.HandleAsync(Eew(e => e with { Kind = "warning", WarnAreas = ["茨城県南部"] })));
        Assert.IsEmpty(await hooks.HandleAsync(Eew(e => e with { Kind = "warning", WarnAreas = ["茨城県南部"], Serial = 2, Areas = ["茨城県南部", "東京都２３区"] })));
    }

    [TestMethod]
    public async Task 止める関数は送っている途中のWebhookが控えを書き終えるまで待つ()
    {
        var gate = new TaskCompletionSource();
        using var kit = new NotifyKit.TempDb();
        var fake = new FakeHttp(async _ =>
        {
            await gate.Task;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var notifiers = new Notifiers(kit.Db, new Settings(), new HttpClient(fake), () => Now);
        notifiers.Webhooks.Add("me", Discord, PushPrefs.Default);
        var broker = new Broker();
        var stop = notifiers.Start(broker);
        broker.Publish(Quake());
        var stopping = stop();
        Assert.IsFalse(stopping.IsCompleted);
        // 止めた後に受けたものは送らない
        broker.Publish(Quake(q => q with { MaxInt = "5+" }));
        gate.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
        Assert.HasCount(1, fake.Calls);
        Assert.AreEqual("ok", notifiers.Webhooks.List("me")[0].LastStatus);
    }

    [TestMethod]
    public void 閉じたDBは開き直さない()
    {
        using var kit = new NotifyKit.TempDb();
        kit.Db.Use(c => Sql.Run(c, "SELECT 1"));
        kit.Db.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => kit.Db.Use(c => Sql.Run(c, "SELECT 1")));
    }
}
