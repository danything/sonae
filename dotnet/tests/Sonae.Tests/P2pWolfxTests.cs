using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>P2P地震情報と Wolfx の読み手 (tests/p2p-wolfx.test.ts の意図と、Bun 版の出力との突き合わせ)</summary>
[TestClass]
public sealed class P2pWolfxTests
{
    static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();
    static JsonElement Element(JsonNode? node) => Element(node?.ToJsonString() ?? "null");
    static JsonElement Fixture(string path) => Element(Golden.Fixture(path));

    static JsonObject Keyed(WolfxKeyed k) => new() { ["key"] = k.Key, ["item"] = NormalizedJson.Of(k.Item) };

    static JsonNode Message(WolfxMessage m)
    {
        var o = new JsonObject { ["type"] = m.Type };
        if (m.Report is not null) o["report"] = NormalizedJson.Of(new EewItem(m.Report))["report"]!.DeepClone();
        if (m.Key is not null) o["key"] = m.Key;
        return o;
    }

    /// <summary>golden の 1 件を C# の読み手に読ませた出力</summary>
    static JsonNode? Run(string name, JsonNode input, string? at)
    {
        var kind = name[..name.IndexOf('/')];
        var v = Element(input);
        return kind switch
        {
            "p2p" => JsonNode.Parse(NormalizedJson.Of(P2pJson.Parse(v))),
            "wolfx" => Message(WolfxJson.Parse(v)),
            "eqlist" => new JsonArray([.. WolfxJson.ParseEqlist(v, at!).Select(k => (JsonNode)Keyed(k))]),
            "special" => new JsonArray([.. WolfxJson.ParseSpecialEq(v).Select(k => (JsonNode)Keyed(k))]),
            "tsunami" => new JsonArray([.. WolfxJson.ParseTsunami(v).Select(k => (JsonNode)Keyed(k))]),
            _ => throw new InvalidOperationException(name),
        };
    }

    public static IEnumerable<object[]> Cases => Golden.Names("p2p").Where(n => ((string)n[0]).Contains('/', StringComparison.Ordinal));

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void Bun版と同じに読む(string name)
    {
        var c = Golden.Expected("p2p", name)!.AsObject();
        var actual = Run(name, c["input"]!, c["at"]?.GetValue<string>());
        if (Golden.Diff(c["output"], actual, "$") is { } d) Assert.Fail($"{name}: {d}\n実際: {actual?.ToJsonString()}");
    }

    [TestMethod]
    public void 震度の書き方の揺れをBun版と同じに読む()
    {
        foreach (var (input, expected) in Golden.Expected("p2p", "shindo")!.AsObject())
            Assert.AreEqual(expected is null ? null : (string?)expected, WolfxJson.WolfxShindo(input), input);
    }

    [TestMethod]
    public void 受けたJSONをJSON_stringifyと同じに書き直す()
    {
        var c = Golden.Expected("p2p", "body")!.AsObject();
        Assert.AreEqual(c["output"]!.GetValue<string>(), JsJson.Stringify(Element(c["input"]!.GetValue<string>())));
    }

    [TestMethod]
    public void JSの数の書き方()
    {
        foreach (var (v, s) in new (double, string)[] { (1, "1"), (-1.5, "-1.5"), (1e21, "1e+21"), (1e20, "100000000000000000000"), (1e-7, "1e-7"), (1e-6, "0.000001"), (123.456, "123.456"), (5e-324, "5e-324"), (0.1 + 0.2, "0.30000000000000004") })
            Assert.AreEqual(s, JsJson.NumberText(v));
    }

    [TestMethod]
    public void Bun_hashと同じ値()
    {
        // 長さの境目を通る文字 (golden は Bun の Bun.hash(s).toString(16))
        foreach (var (input, expected) in Golden.Expected("p2p", "hash")!.AsObject())
            Assert.AreEqual(expected!.GetValue<string>(), Wyhash.Hex(input), $"長さ {input.Length}");
    }

    [TestMethod]
    public void 緊急地震速報_P2Pの556は到達予測時刻を持たない()
    {
        var item = P2pJson.Parse(Fixture("p2p/spec-556.json"));
        Assert.HasCount(1, item);
        var text = NormalizedJson.Of(item);
        Assert.DoesNotContain("arrival", text);
    }

    [TestMethod]
    public void 緊急地震速報_Wolfxの原文と最大予測震度の生の値は持たない()
    {
        var m = WolfxJson.Parse(Fixture("wolfx/made-forecast.json"));
        Assert.AreEqual("eew", m.Type);
        Assert.AreEqual("20220811005302-1", m.Key);
        var text = Message(m).ToJsonString();
        Assert.DoesNotContain("OriginalText", text);
        Assert.DoesNotContain("MaxIntensity", text);
    }

    [TestMethod]
    public void 地震情報の一覧の鍵は中身が同じなら同じで続報で中身が変われば別()
    {
        var v = Fixture("wolfx/made-eqlist.json");
        var a = WolfxJson.ParseEqlist(v, "2008-06-14T08:55:00.000Z").Select(x => x.Key).ToList();
        var b = WolfxJson.ParseEqlist(v, "2008-06-14T09:00:00.000Z").Select(x => x.Key).ToList();
        Assert.AreSequenceEqual(a, b);
        var o = JsonNode.Parse(Golden.Fixture("wolfx/made-eqlist.json"))!.AsObject();
        o["No1"]!["magnitude"] = "7.2";
        var c = WolfxJson.ParseEqlist(Element(o), "2008-06-14T08:55:00.000Z").Select(x => x.Key).ToList();
        Assert.AreEqual(a[0], c[0]);
        Assert.AreNotEqual(a[1], c[1]);
        Assert.StartsWith("eqlist-20080614084350-", a[1]);
    }

    [TestMethod]
    public void 津波はWolfxの状態が変わっても報と予報区が同じなら同じ鍵()
    {
        var o = JsonNode.Parse(Golden.Fixture("wolfx/made-tsunami.json"))!.AsObject();
        var a = WolfxJson.ParseTsunami(Element(o));
        o["status"] = "unknown";
        o["trusted"] = false;
        o["validUntil"] = "2011-03-11T05:52:29.000Z";
        var b = WolfxJson.ParseTsunami(Element(o));
        Assert.HasCount(1, a);
        Assert.HasCount(1, b);
        Assert.AreEqual(a[0].Key, b[0].Key);
        var text = NormalizedJson.Of([a[0].Item]);
        foreach (var s in new[] { "trusted", "validUntil", "lastKnown", "読まない", "expired" }) Assert.DoesNotContain(s, text);
    }

    [TestMethod]
    public void 南海トラフ地震臨時情報などは参考解説を読まない()
    {
        var got = WolfxJson.ParseSpecialEq(Fixture("wolfx/made-special-eq.json"));
        Assert.AreSequenceEqual(new[] { "VYSE50-20200512162000", "VYSE52-20200511170000" }, got.Select(g => ((AdvisoryItem)g.Item).Advisory.Id).ToArray());
        Assert.DoesNotContain("（参考）", NormalizedJson.Of(got.Select(g => g.Item)));
    }
}
