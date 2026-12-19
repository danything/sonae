using System.Net;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;
using static Sonae.Tests.RoadsKit;

namespace Sonae.Tests;

/// <summary>YouTube のライブカメラのいまの配信を確かめる (tests/livecams.test.ts の意図)</summary>
[TestClass]
public sealed class YoutubeTests
{
    public TestContext TestContext { get; set; } = null!;

    static readonly Livecam Cam = Livecams.All.Single(c => c.Id == "oshima-motomachi");
    static readonly double Start = Time.Parse("2026-11-28T03:00:00Z");

    static JsonObject Live(string id, string? title = null, string broadcast = "live") => new()
    {
        ["id"] = id,
        ["snippet"] = new JsonObject { ["channelId"] = Cam.Channel, ["title"] = title ?? "元町港（大島）", ["liveBroadcastContent"] = broadcast },
        ["status"] = new JsonObject { ["privacyStatus"] = "public", ["embeddable"] = true, ["madeForKids"] = false },
    };

    /// <summary>YouTube Data API の代わり。呼ばれたパスと query を残す</summary>
    sealed class FakeApi(Dictionary<string, JsonObject> videos, string[]? search = null, Func<string, HttpResponseMessage?>? over = null) : HttpMessageHandler
    {
        public readonly List<(string Path, Dictionary<string, string> Q)> Calls = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var u = request.RequestUri!;
            var path = u.AbsolutePath.Split('/')[^1];
            var q = u.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
                .ToDictionary(p => WebUtility.UrlDecode(p[0]), p => WebUtility.UrlDecode(p[1]));
            lock (Calls) Calls.Add((path, q));
            if (over?.Invoke(path) is { } r) return Task.FromResult(r);
            JsonArray items = path switch
            {
                "videos" => [.. q["id"].Split(',').Where(videos.ContainsKey).Select(i => (JsonNode)videos[i].DeepClone())],
                "search" => [.. (search ?? []).Select(v => (JsonNode)new JsonObject { ["id"] = new JsonObject { ["videoId"] = v } })],
                _ => [],
            };
            return Task.FromResult(path is "videos" or "search"
                ? Json(new JsonObject { ["items"] = items }.ToJsonString())
                : ForeignKit.Status(404));
        }
    }

    [TestMethod]
    public void キーが無ければ情報源を作らない()
    {
        using var http = new HttpClient(new FakeApi([]));
        Assert.IsNull(YoutubeSource.Create(null, new YoutubeOptions { Http = http }));
        Assert.IsNull(YoutubeSource.Create("  ", new YoutubeOptions { Http = http }));
    }

    [TestMethod]
    public void 表は一意のidとチャンネルと目安のIDを持つ()
    {
        Assert.HasCount(Livecams.All.Count, Livecams.All.Select(c => c.Id).Distinct().ToList());
        foreach (var c in Livecams.All)
        {
            Assert.IsTrue(Livecams.IsVideoId(c.Seed), c.Id);
            Assert.MatchesRegex("^UC[A-Za-z0-9_-]{22}$", c.Channel);
        }
    }

    [TestMethod]
    public void 問い合わせはURLSearchParamsと同じに書く()
    {
        Assert.AreEqual("part=snippet%2Cstatus&fields=items%28id%29&k=a+b*-._%7E%E3%81%82",
            YoutubeSource.Form([("part", "snippet,status"), ("fields", "items(id)"), ("k", "a b*-._~あ")]));
    }

    [TestMethod]
    public async Task 保存したIDがライブのままなら探し直さない()
    {
        var api = new FakeApi(new() { ["wOvC84yodk4"] = Live("wOvC84yodk4") });
        using var http = new HttpClient(api);
        var time = new FakeTime(Start);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var src = YoutubeSource.Create("k", new YoutubeOptions { Http = http, Cams = [Cam], Time = time, Log = _ => { }, Sleep = ForeignKit.SleepThenStop([], stop, 1) });
        Assert.IsNotNull(src);
        await src.RunAsync(stop.Token);
        Assert.AreSequenceEqual(["videos"], api.Calls.Select(c => c.Path).ToList());
        Assert.AreEqual("k", api.Calls[0].Q["key"]);
        Assert.AreEqual("wOvC84yodk4", src.Response().Cams[Cam.Id].VideoId);
        // 確かめてから 20 分より古ければ、配信中とは言わない (終わった配信の録画を流さない)
        time.Ms += YoutubeSource.StaleMs + 1;
        Assert.IsNull(src.Response().Cams[Cam.Id].VideoId);
    }

    [TestMethod]
    public async Task ライブでなくなったらチャンネルを探し直してタイトルの合う配信に替える()
    {
        var api = new FakeApi(new()
        {
            ["wOvC84yodk4"] = Live("wOvC84yodk4", broadcast: "none"),
            ["NEWNEWNEW01"] = Live("NEWNEWNEW01", "三池港（三宅島）"),
            ["NEWNEWNEW02"] = Live("NEWNEWNEW02"),
        }, ["NEWNEWNEW01", "NEWNEWNEW02"]);
        using var http = new HttpClient(api);
        var time = new FakeTime(Start);
        var rounds = 0;
        var logs = new List<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var src = YoutubeSource.Create("k", new YoutubeOptions
        {
            Http = http,
            Cams = [Cam],
            Time = time,
            Log = logs.Add,
            Sleep = (_, _) =>
            {
                rounds++;
                time.Ms += 5 * 60_000;
                if (rounds >= 2) stop.Cancel();
                return Task.CompletedTask;
            },
        });
        Assert.IsNotNull(src);
        await src.RunAsync(stop.Token);
        // 1 回目: videos → search → videos。2 回目: 新しい ID がライブなので videos だけ
        Assert.AreSequenceEqual(["videos", "search", "videos", "videos"], api.Calls.Select(c => c.Path).ToList());
        Assert.AreEqual(Cam.Channel, api.Calls[1].Q["channelId"]);
        Assert.AreEqual("live", api.Calls[1].Q["eventType"]);
        Assert.AreEqual("NEWNEWNEW02", src.Response().Cams[Cam.Id].VideoId);
        Assert.Contains("配信が替わりました", string.Join("\n", logs));
        Assert.IsGreaterThanOrEqualTo(3 * 60 * 60_000.0, YoutubeSource.SearchMinMs);
    }

    [TestMethod]
    public async Task 見つからなければ三時間たつまで探し直さない()
    {
        var api = new FakeApi([], []);
        using var http = new HttpClient(api);
        var time = new FakeTime(Start);
        var rounds = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var src = YoutubeSource.Create("k", new YoutubeOptions
        {
            Http = http,
            Cams = [Cam],
            Time = time,
            Log = _ => { },
            Sleep = (_, _) =>
            {
                rounds++;
                time.Ms += 5 * 60_000;
                if (rounds >= 3) stop.Cancel();
                return Task.CompletedTask;
            },
        });
        Assert.IsNotNull(src);
        await src.RunAsync(stop.Token);
        Assert.HasCount(1, api.Calls.Where(c => c.Path == "search").ToList());
        Assert.IsNull(src.Response().Cams[Cam.Id].VideoId);
    }

    [TestMethod]
    public async Task 探し直しが失敗しても配信中のカメラは出し続け理由を状態に出す()
    {
        var other = Livecams.All.Single(c => c.Id == "kumagawa");
        // 球磨川の目安の ID は答えに無い (終わった) ので探し直すが、search.list は 403 (割り当て切れ)
        var api = new FakeApi(new() { ["wOvC84yodk4"] = Live("wOvC84yodk4") }, over: p => p == "search" ? ForeignKit.Status(403) : null);
        using var http = new HttpClient(api);
        var time = new FakeTime(Start);
        var rounds = 0;
        var logs = new List<string>();
        var errs = new List<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var src = YoutubeSource.Create("k", new YoutubeOptions
        {
            Http = http,
            Cams = [Cam, other],
            Time = time,
            Log = logs.Add,
            OnStatus = s => errs.Add(s.LastError ?? ""),
            Sleep = (_, _) =>
            {
                rounds++;
                time.Ms += 15 * 60_000;
                if (rounds >= 2) stop.Cancel();
                return Task.CompletedTask;
            },
        });
        Assert.IsNotNull(src);
        await src.RunAsync(stop.Token);
        // 2 回目は 15 分後。確かめた時刻が進んでいるので、20 分を過ぎても配信中のまま
        var r = src.Response();
        Assert.AreEqual("wOvC84yodk4", r.Cams[Cam.Id].VideoId);
        Assert.IsNull(r.Cams[other.Id].VideoId);
        Assert.AreEqual("2026-11-28T03:15:00.000Z", r.Cams[Cam.Id].CheckedAt);
        // 状態の欄に理由を出す (次の回は 3 時間の間を空けるので探し直さない)
        Assert.Contains("探し直せませんでした", string.Join("\n", errs));
        Assert.Contains("403", string.Join("\n", logs));
    }

    [TestMethod]
    public async Task 投げたエラーの文にURLがあってもログと状態の欄ではキーを伏せる()
    {
        var api = new FakeApi([], over: _ => null);
        using var http = new HttpClient(new ThrowingHandler());
        var logs = new List<string>();
        var errs = new List<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var src = YoutubeSource.Create("secret-key", new YoutubeOptions
        {
            Http = http,
            Cams = [Cam],
            Log = logs.Add,
            OnStatus = s => errs.Add(s.LastError ?? ""),
            Sleep = ForeignKit.SleepThenStop([], stop, 1),
        });
        Assert.IsNotNull(src);
        await src.RunAsync(stop.Token);
        var output = string.Join("\n", logs.Concat(errs));
        Assert.Contains("key=***", output);
        Assert.DoesNotContain("secret-key", output);
        Assert.AreEqual("stopped", src.Status().State);
        Assert.IsEmpty(api.Calls);
    }

    sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException($"fetch failed: {request.RequestUri}");
    }

    [TestMethod]
    public void キーの無いサーバーの答えは空()
    {
        var empty = new LivecamResponse(false, []);
        Assert.AreEqual("""{"enabled":false,"cams":{}}""", System.Text.Json.JsonSerializer.Serialize(empty, RoadsJson.Relaxed.LivecamResponse));
        Assert.AreEqual("""{"enabled":true,"cams":{"a":{"checkedAt":"2026-11-28T03:00:00.000Z"}}}""",
            System.Text.Json.JsonSerializer.Serialize(new LivecamResponse(true, new() { ["a"] = new LivecamState(null, "2026-11-28T03:00:00.000Z") }), RoadsJson.Relaxed.LivecamResponse));
    }
}
