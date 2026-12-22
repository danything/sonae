using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Sonae.Model;

namespace Sonae.Tests;

/// <summary>登録した地域が 2 つ以上のときの通知 (Golden/places.json は画面の試験 tests/my-places.test.ts と同じ表) と、購読ごとのお出かけ先</summary>
[TestClass]
public sealed class PlacesTests
{
    const string Group = "places";
    const string A = "https://fcm.googleapis.com/fcm/send/a";
    const string B = "https://fcm.googleapis.com/fcm/send/b";

    public static IEnumerable<object[]> Cases => Golden.Names(Group);

    static Home Place(JsonNode n) => PushPrefsJson.ReadPlace(System.Text.Json.JsonDocument.Parse(n.ToJsonString()).RootElement)!;

    static List<string> Tags(NotifyKit.TempDb kit) => kit.Db.Use(c => Sql.Texts(c, "SELECT tag FROM push_log ORDER BY tag"));

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void 幾つかの地域の知らせはgoldenと同じ(string name)
    {
        var c = Golden.Expected(Group, name)!.AsObject();
        var prefs = PushPrefsJson.Normalize(c["prefs"]!.ToJsonString()).WithAway(c["away"] is { } away ? Place(away) : null);
        using var kit = new NotifyKit.TempDb();
        kit.Db.Use(d => Sql.Run(d, "INSERT INTO push_subscriptions (endpoint, subject, p256dh, auth, prefs, label, created_at, updated_at) VALUES ('e', 's', '', '', '{}', '', 0, 0)"));
        var log = new SentLog("push_log");
        foreach (var s in c["steps"]!.AsArray())
        {
            var now = (double)s!["now"]!;
            var n = Notify.NoticeOf(NotifyKit.Event(s["event"]!.AsObject()), now)!;
            var before = Tags(kit);
            var jobs = log.PlanSends(kit.Db, n, ["e"], _ => prefs, k => k, (long)now);
            var actual = new JsonArray([.. jobs.Select(j => new JsonObject
            {
                ["tag"] = j.Notice.Tag,
                ["title"] = j.Notice.Title,
                ["body"] = j.Notice.Body,
                ["renotify"] = j.Renotify,
            })]);
            Assert.IsTrue(JsonNode.DeepEquals(s["out"], actual), $"{name}\n{s["out"]!.ToJsonString(Json.Options)}\n{actual.ToJsonString(Json.Options)}");
            // 送れなかったら、まとめた地域の控えが全部、送る前に戻る
            foreach (var j in jobs) log.UndoJob(kit.Db, "e", j);
            Assert.AreSequenceEqual(before.ToArray(), Tags(kit).ToArray());
            foreach (var again in log.PlanSends(kit.Db, n, ["e"], _ => prefs, k => k, (long)now))
                Assert.IsNotEmpty(again.Members);
        }
        Assert.AreSequenceEqual(c["tags"]!.AsArray().Select(t => (string)t!).ToArray(), Tags(kit).Order(StringComparer.Ordinal).ToArray());
    }

    [TestMethod]
    public void お出かけ先は付けた購読だけに効き期限が来たら控えごと消える()
    {
        using var kit = new NotifyKit.TempDb();
        var now = DateTimeOffset.Parse("2026-12-22T09:00+09:00", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        var pusher = new Pusher(kit.Db, PushKit.Vapid(), new HttpClient(new PushKit.FakeHttp(_ => HttpStatusCode.Created)), () => now);
        pusher.Save("u", PushKit.Subscription(A), PushPrefs.Default, "");
        pusher.Save("u", PushKit.Subscription(B), PushPrefs.Default, "");
        Assert.IsFalse(pusher.SetAway("v", A, PushKit.Tokyo));
        Assert.IsTrue(pusher.SetAway("u", A, PushKit.Tokyo));
        int Count(string ep) => pusher.List("u").Single(s => s.Endpoint == ep).At(now).Places.Count;
        Assert.AreEqual(1, Count(A));
        Assert.AreEqual(0, Count(B));

        void Sent() => kit.Db.Use(c => Sql.Run(c, "INSERT OR REPLACE INTO push_log (endpoint, tag, level, digest, sent_at) VALUES (?, 'warning:away:VPWW55', 3, 'x', 0), (?, 'quota:advisory:away', 0, 'x', 0), (?, 'warning:1020100:VPWW55', 3, 'x', 0)", A, A, A));
        Sent();
        // 登録し直して同じ所を送っても、控えも期限もそのまま。条件を替えても残る
        Assert.IsTrue(pusher.SetAway("u", A, PushKit.Tokyo));
        pusher.Save("u", PushKit.Subscription(A), PushPrefs.Default with { Eew = "off" }, "");
        Assert.AreEqual(1, Count(A));
        Assert.HasCount(3, Tags(kit));
        // 夜中に同じ所を足し直したら、期限だけが画面と同じに延びる
        var evening = now;
        now = DateTimeOffset.Parse("2026-12-23T03:00+09:00", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        Assert.IsTrue(pusher.SetAway("u", A, PushKit.Tokyo, Pusher.AwayUntil(now)));
        Assert.AreEqual(Pusher.AwayUntil(now), pusher.List("u").Single(s => s.Endpoint == A).Away!.Value.Until);
        Assert.HasCount(3, Tags(kit));
        now = evening;
        Assert.IsTrue(pusher.SetAway("u", A, PushKit.Tokyo));
        // 期限の前は消さない。過ぎたら、消す前でも使わない
        Assert.AreEqual(0, pusher.PruneAway());
        now = DateTimeOffset.Parse("2026-12-23T05:00+09:00", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        Assert.AreEqual(0, Count(A));
        Assert.AreEqual(1, pusher.PruneAway());
        Assert.AreSequenceEqual(new[] { "warning:1020100:VPWW55" }, Tags(kit).ToArray());
        Assert.IsNull(kit.Db.Use(c => Sql.Text(c, "SELECT away FROM push_subscriptions WHERE endpoint = ?", A)));

        // 自分で消す
        pusher.SetAway("u", A, PushKit.Tokyo);
        Sent();
        Assert.IsTrue(pusher.SetAway("u", A, null));
        Assert.AreEqual(0, Count(A));
        Assert.HasCount(1, Tags(kit));

        // 同じブラウザで別の人がログインしたら、前の人のお出かけ先は残さない
        pusher.SetAway("u", A, PushKit.Tokyo);
        var mine = pusher.List("u").Single(s => s.Endpoint == A);
        // endpoint だけを知っている人には渡さない
        Assert.AreEqual("other", pusher.Save("v", PushKit.Subscription(A), PushPrefs.Default, ""));
        Assert.IsNotNull(pusher.List("u").Single(s => s.Endpoint == A).Away);
        Assert.AreEqual("ok", pusher.Save("v", mine, PushPrefs.Default, ""));
        Assert.IsNull(pusher.List("v").Single().Away);
    }

    [TestMethod]
    public void 期限は次の朝5時で3時間も無ければその次の朝()
    {
        static long At(string s) => DateTimeOffset.Parse(s + "+09:00", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        Assert.AreEqual(At("2026-12-23T05:00"), Pusher.AwayUntil(At("2026-12-22T09:00")));
        Assert.AreEqual(At("2026-12-23T05:00"), Pusher.AwayUntil(At("2026-12-23T02:00")));
        Assert.AreEqual(At("2026-12-24T05:00"), Pusher.AwayUntil(At("2026-12-23T02:01")));
    }

    [TestMethod]
    public void ほかの地域は4つまでで名前は12字まで()
    {
        static JsonObject P(string code, string? label = null) => new() { ["code"] = code, ["name"] = "町" + code, ["label"] = label };
        var p = PushPrefsJson.Normalize(new JsonObject
        {
            ["home"] = P("1310100"),
            ["places"] = new JsonArray(P("1310100"), P("1320101", " あいうえおかきくけこさしすせそ "), P("1320101"), null, P("1320102"), P("1320103"), P("1320104"), P("1320105")),
        }.ToJsonString());
        Assert.AreSequenceEqual(new[] { "1320101", "1320102", "1320103", "1320104" }, p.Places.Select(x => x.Code).ToArray());
        Assert.AreEqual("あいうえおかきくけこさし", p.Places[0].Label);
        Assert.AreEqual(PushPrefsJson.ToJson(p), PushPrefsJson.ToJson(PushPrefsJson.Normalize(PushPrefsJson.ToJson(p))));
        Assert.DoesNotContain("places", PushPrefsJson.ToJson(PushPrefs.Default));
    }
}
