using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Model;

namespace Sonae.Tests;

/// <summary>
/// 通知の判定 (Notify・SentLog・Webhooks の本文) を golden (Golden/notify.json) と比べる。golden は
/// Store の golden のイベントと tests/events.ts の作り物を、条件の違う送り先ごとに通した出力
/// </summary>
[TestClass]
public sealed class NotifyGoldenTests
{
    const string Group = "notify";

    public static IEnumerable<object[]> Events => Golden.Names(Group).Where(n => ((string)n[0]).Contains(':', StringComparison.Ordinal));

    static readonly Dictionary<string, string> Urls = new()
    {
        ["discord"] = "https://discord.com/api/webhooks/1/abc",
        ["slack"] = "https://hooks.slack.com/services/T/B/x",
        ["other"] = "http://homeassistant.local:8123/api/webhook/x",
    };

    [TestMethod]
    [DynamicData(nameof(Events))]
    public void goldenと同じ通知と判定と本文を作る(string name)
    {
        var c = Golden.Expected(Group, name)!.AsObject();
        JsonObject e;
        if (c["ref"] is JsonObject r)
            e = Golden.Expected("store", (string)r["name"]!)!["events"]![(int)r["step"]!]![(int)r["i"]!]!.AsObject();
        else e = c["event"]!.AsObject();
        var ev = NotifyKit.Event(e);
        var now = (double)c["now"]!;
        var n = Notify.NoticeOf(ev, now);
        var per = new JsonObject();
        if (n is not null)
            foreach (var (pname, pnode) in c["prefs"]!.AsObject())
            {
                var p = NotifyKit.Prefs(pnode!);
                var list = new JsonArray();
                foreach (var m in Notify.NoticesFor(n, p))
                {
                    var digest = SentLog.DigestOf(m);
                    var bodies = new JsonObject();
                    foreach (var (k, url) in Urls)
                        bodies[k] = JsonNode.Parse(Webhooks.BodyOf(url, Notify.PayloadOf(m, false), "https://sonae.example", (long)now, Webhooks.EventOf(m, p)));
                    list.Add(new JsonObject
                    {
                        ["notice"] = NotifyKit.Node(m),
                        ["matches"] = Notify.Matches(m, p),
                        ["digest"] = digest,
                        ["topic"] = SentLog.TopicOf(m.Tag),
                        ["first"] = NotifyKit.Node(Notify.Decide(m, p, null, digest)),
                        ["lower"] = NotifyKit.Node(Notify.Decide(m, p, new Sent(m.Level - 1, "x"), digest)),
                        ["same"] = NotifyKit.Node(Notify.Decide(m, p, new Sent(m.Level, digest), digest)),
                        ["payload"] = JsonNode.Parse(WebPush.PayloadJson(Notify.PayloadOf(m, true))),
                        ["event"] = NotifyKit.Node(Webhooks.EventOf(m, p)),
                        ["bodies"] = bodies,
                    });
                }
                per[pname] = list;
            }
        var actual = new JsonObject
        {
            ["now"] = now,
            ["prefs"] = c["prefs"]!.DeepClone(),
            ["notice"] = n is null ? null : NotifyKit.Node(n),
            ["stale"] = Notify.NoticeOf(ev, now + 24 * 60 * 60_000) is not null,
            ["per"] = per,
        };
        if (c["ref"] is { } rr) actual["ref"] = rr.DeepClone();
        if (c["event"] is { } ee) actual["event"] = ee.DeepClone();
        Golden.AssertSame(Group, name, actual.ToJsonString());
    }

    [TestMethod]
    public void 外から来た条件をgoldenと同じに読み直す()
    {
        var expected = Golden.Expected(Group, "normalize")!.AsArray();
        var actual = new JsonArray();
        foreach (var x in expected)
        {
            var input = x!["input"];
            JsonElement? el = input is JsonValue v && v.TryGetValue<string>(out var s) && s == "undefined"
                ? null
                : JsonDocument.Parse(input?.ToJsonString() ?? "null").RootElement.Clone();
            actual.Add(new JsonObject { ["input"] = input?.DeepClone(), ["output"] = JsonNode.Parse(PushPrefsJson.ToJson(PushPrefsJson.Normalize(el))) });
        }
        Golden.AssertSame(Group, "normalize", actual.ToJsonString());
    }

    [TestMethod]
    public void 続けて来た報をgoldenと同じに送り先ごとに決めて控える()
    {
        var seq = Golden.Expected(Group, "sequence")!.AsObject();
        var targets = seq["targets"]!.AsArray().Select(t => (Key: (string)t!["key"]!, Prefs: NotifyKit.Prefs(t["prefs"]!))).ToList();
        JsonObject Run(IEnumerable<JsonObject> events)
        {
            using var kit = new NotifyKit.TempDb();
            foreach (var (key, i) in targets.Select((t, i) => (t.Key, i)))
            {
                kit.Db.Use(c => Sql.Run(c, "INSERT INTO push_subscriptions (endpoint, subject, p256dh, auth, prefs, label, created_at, updated_at) VALUES (?, 's', '', '', '{}', '', 0, 0)", key));
                kit.Db.Use(c => Sql.Run(c, "INSERT INTO webhooks (subject, url, prefs, created_at, updated_at) VALUES ('s', ?, '{}', 0, 0)", key));
            }
            var push = new SentLog("push_log");
            var hook = new SentLog("webhook_log");
            var ids = targets.Select((t, i) => (t.Key, Id: (long)(i + 1))).ToDictionary(x => x.Key, x => x.Id);
            static JsonNode Job<T>(object key, Job<T> j) => new JsonObject
            {
                ["key"] = key is string s ? s : (long)key,
                ["tag"] = j.Notice.Tag,
                ["renotify"] = j.Renotify,
                ["prev"] = NotifyKit.Node(j.Members.Single().Prev),
                ["quota"] = j.Members.Single().Quota is { } q ? new JsonObject { ["tag"] = q.Tag, ["prev"] = NotifyKit.Node(q.Prev), ["day"] = q.Day } : null,
            };
            var steps = new JsonArray();
            foreach (var e in events)
            {
                var ev = NotifyKit.Event(e);
                var n0 = Notify.NoticeOf(ev, 0);
                var now = (n0 is not null && double.IsFinite(n0.At) ? n0.At : 0) + 60_000;
                var n = Notify.NoticeOf(ev, now);
                if (n is null)
                {
                    steps.Add(new JsonObject { ["now"] = now, ["push"] = new JsonArray(), ["hook"] = new JsonArray() });
                    continue;
                }
                var p = push.PlanSends(kit.Db, n, targets, t => t.Prefs, t => t.Key, (long)now);
                var h = hook.PlanSends(kit.Db, n, targets, t => t.Prefs, t => ids[t.Key], (long)now, replaceable: false);
                steps.Add(new JsonObject
                {
                    ["now"] = now,
                    ["push"] = new JsonArray([.. p.Select(j => Job(j.Target.Key, j))]),
                    ["hook"] = new JsonArray([.. h.Select(j => Job(ids[j.Target.Key], j))]),
                });
            }
            JsonArray Log(string sql) => new([.. kit.Db.Use(c => Sql.Rows(c, sql, r => (JsonNode)new JsonObject
            {
                [r.GetName(0)] = r.GetFieldType(0) == typeof(string) ? r.GetString(0) : r.GetInt64(0),
                ["tag"] = r.GetString(1),
                ["level"] = r.GetInt64(2),
                ["digest"] = r.GetString(3),
                ["sent_at"] = r.GetInt64(4),
            }))]);
            return new JsonObject
            {
                ["steps"] = steps,
                ["pushLog"] = Log("SELECT endpoint, tag, level, digest, sent_at FROM push_log ORDER BY endpoint, tag"),
                ["hookLog"] = Log("SELECT webhook_id, tag, level, digest, sent_at FROM webhook_log ORDER BY webhook_id, tag"),
            };
        }
        var runs = new JsonObject();
        foreach (var (name, _) in seq["runs"]!.AsObject())
            runs[name] = Run(Golden.Expected("store", name)!["events"]!.AsArray().SelectMany(l => l!.AsArray()).Select(x => x!.AsObject()));
        var made = Golden.Names(Group).Select(x => (string)x[0]).Where(x => x.StartsWith("made:", StringComparison.Ordinal))
            .Select(x => Golden.Expected(Group, x)!["event"]!.AsObject());
        var actual = new JsonObject
        {
            ["homes"] = seq["homes"]!.DeepClone(),
            ["targets"] = seq["targets"]!.DeepClone(),
            ["runs"] = runs,
            ["made"] = Run(made),
        };
        Golden.AssertSame(Group, "sequence", actual.ToJsonString());
    }
}

/// <summary>通知の試験の道具 (golden の JSON とモデルの行き来・一時の DB)</summary>
static class NotifyKit
{
    public static SonaeEvent Event(JsonObject e) => new((long?)e["seq"] ?? 0, (string)e["type"]!, e["data"]!.ToJsonString());

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static CodeName? Cn(JsonNode? n) => n is JsonObject o ? new CodeName { Code = Str(o["code"])!, Name = Str(o["name"])! } : null;

    /// <summary>golden の条件をそのまま読む (normalize を通さない。作り物の住んでいる地域はコードの桁が違うことがある)</summary>
    public static PushPrefs Prefs(JsonNode p)
    {
        Home? home = p["home"] is JsonObject h
            ? new Home(Str(h["code"])!, Str(h["name"])!, Cn(h["quake"]), Str(h["office"]), Str(h["ichiji"]),
                h["tsunami"] is JsonArray ts ? [.. ts.Select(t => Cn(t)!)] : null)
            : null;
        return new PushPrefs(home, Str(p["eew"])!, Str(p["quake"])!, Str(p["quakeMin"]), Str(p["tsunami"])!, Str(p["volcano"])!, Str(p["weather"])!);
    }

    public static JsonNode Node(Notice n)
    {
        var o = new JsonObject
        {
            ["tag"] = n.Tag,
            ["level"] = n.Level,
            ["title"] = n.Title,
            ["body"] = n.Body,
            ["url"] = n.Url,
            ["urgency"] = n.Urgency,
            ["ttl"] = n.Ttl,
            ["sticky"] = n.Sticky,
            ["closing"] = n.Closing,
            ["at"] = n.At,
        };
        if (n.ChangeKey is not null) o["changeKey"] = n.ChangeKey;
        if (n.Special is { } s) o["special"] = s;
        if (n.Area is not null) o["area"] = JsonNode.Parse(Json.Write(n.Area));
        if (n.Here is { } h) o["here"] = h;
        return o;
    }

    public static JsonNode Node(Plan p) => p.Send ? new JsonObject { ["send"] = true, ["renotify"] = p.Renotify } : new JsonObject { ["send"] = false };

    public static JsonNode? Node(Sent? s) => s is null ? null : new JsonObject { ["level"] = s.Level, ["digest"] = s.Digest };

    public static JsonNode Node(WebhookEvent e)
    {
        var o = new JsonObject { ["type"] = e.Type };
        if (e.Kind is not null) o["kind"] = e.Kind;
        if (e.Cancelled is { } c) o["cancelled"] = c;
        o["matched"] = e.Matched;
        return o;
    }

    /// <summary>一時の置き場の DB (捨てるときに消す)</summary>
    public sealed class TempDb : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), $"sonae-notify-{Guid.NewGuid():N}");
        public Database Db { get; }

        public TempDb() => Db = new Database(new Settings { DataDir = dir });

        public void Dispose()
        {
            Db.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
