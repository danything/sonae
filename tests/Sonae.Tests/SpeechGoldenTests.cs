using System.Text.Json.Nodes;

namespace Sonae.Tests;

/// <summary>
/// 読み上げの原稿 (Readout) を Bun 版と突き合わせる。golden (b79f8f1 の dotnet/compare/golden/speech.ts) は通知の golden のイベントと
/// 送り先の条件、tests/readout.test.ts の作り物を readoutOf・readoutCandidates に通した出力
/// </summary>
[TestClass]
public sealed class SpeechGoldenTests
{
    const string Group = "speech";

    public static IEnumerable<object[]> Events => Golden.Names(Group).Where(n => ((string)n[0]).Contains(':', StringComparison.Ordinal));

    static JsonArray Arr(IEnumerable<string> xs) => [.. xs.Select(x => (JsonNode)x)];

    static JsonObject Scripts(Notice n)
    {
        var o = new JsonObject { ["readout"] = Arr(Readout.Of(n)), ["candidates"] = Arr(Readout.Candidates(n)) };
        if (n.Event.Type is "warning" or "weather") o["here"] = Arr(Readout.Of(n with { Here = true }));
        return o;
    }

    [TestMethod]
    [DynamicData(nameof(Events))]
    public void Bun版と同じ原稿を作る(string name)
    {
        JsonObject e;
        double now;
        JsonObject prefs;
        if (name.StartsWith("readout:", StringComparison.Ordinal))
        {
            var c = Golden.Expected(Group, name)!.AsObject();
            (e, now, prefs) = (c["event"]!.AsObject(), (double)c["now"]!, []);
        }
        else
        {
            var c = Golden.Expected("notify", name)!.AsObject();
            e = c["ref"] is JsonObject r
                ? Golden.Expected("store", (string)r["name"]!)!["events"]![(int)r["step"]!]![(int)r["i"]!]!.AsObject()
                : c["event"]!.AsObject();
            (now, prefs) = ((double)c["now"]!, c["prefs"]!.AsObject());
        }
        var n = Notify.NoticeOf(NotifyKit.Event(e), now);
        var per = new JsonObject();
        if (n is not null)
            foreach (var (pname, pnode) in prefs)
                per[pname] = new JsonArray([.. Notify.NoticesFor(n, NotifyKit.Prefs(pnode!)).Select(m => (JsonNode)Scripts(m))]);
        var actual = new JsonObject { ["notice"] = n is null ? null : Scripts(n), ["per"] = per };
        var expected = Golden.Expected(Group, name)!.AsObject();
        expected.Remove("event");
        expected.Remove("now");
        var diff = Golden.Diff(expected, actual, "$");
        if (diff is not null) Assert.Fail($"{Group}/{name}: {diff}");
    }

    [TestMethod]
    public void 字の整え方がBun版と同じ()
    {
        var t = Golden.Expected(Group, "text")!.AsObject();
        Assert.AreSequenceEqual(t["fixed"]!.AsArray().Select(x => (string)x!).ToArray(), Readout.FixedTexts.ToArray());
        foreach (var p in t["clean"]!.AsArray())
            Assert.AreEqual((string)p![1]!, Readout.Clean((string)p[0]!), (string)p[0]!);
        foreach (var p in t["sentences"]!.AsArray())
            Assert.AreSequenceEqual(p![1]!.AsArray().Select(x => (string)x!).ToArray(), Readout.Sentences((string)p[0]!).ToArray());
        var lists = t["listOf"]!.AsArray().Select(x => (string)x!).ToArray();
        Assert.AreEqual(lists[0], Readout.ListOf(["a", "b", "a"]));
        Assert.AreEqual(lists[1], Readout.ListOf(Enumerable.Range(0, 11).Select(i => $"x{i}")));
        Assert.AreEqual(lists[2], Readout.ListOf(Enumerable.Range(0, 12).Select(i => $"y{i}"), "市町村"));
    }

    [TestMethod]
    public void 決まった文は2文でも1つの区切りのまま読み句点で終わる()
    {
        Assert.HasCount(2, Readout.Sentences(Readout.Openings.EewWarning));
        foreach (var t in Readout.FixedTexts) Assert.EndsWith("。", t);
        Assert.IsFalse(Readout.IsFixed("震源は日向灘です。"));
    }
}
