using Sonae.Model;

namespace Sonae.Tests;

/// <summary>部品をつないだ読み上げ (SpeechParts)</summary>
[TestClass]
public sealed class SpeechPartsTests
{
    public TestContext TestContext { get; set; } = null!;

    string root = "";

    [TestInitialize]
    public void Setup() => root = Directory.CreateTempSubdirectory("sonae-parts").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, true);

    const string Sentence = "厚木市には、レベル3大雨警報、雷注意報が出ています。";

    SpeechParts Parts(Func<long>? free = null, string version = "1") => new(root, version, () => ["厚木市", "群馬県南牧村"], free ?? (() => long.MaxValue));

    static Voicevox Make(FakeEngine e, SpeechParts parts, bool shared = false) => new(e, () => PushKit.Now, parts: parts, shared: shared) { PartRest = _ => TimeSpan.Zero };

    async Task Settle(Voicevox v)
    {
        for (var i = 0; i < 2000 && v.Busy; i++) await Task.Delay(5, TestContext.CancellationToken);
        Assert.IsFalse(v.Busy, "合成の列が空きません");
    }

    string[] Files() => Directory.GetFiles(root, "*.wav", SearchOption.AllDirectories);

    [TestMethod]
    public void 気象の文を部品に分ける_ほかの形は分けない()
    {
        Assert.AreSequenceEqual(new[] { "厚木市には、", "レベル3大雨警報、", "雷注意報が出ています。" }, SpeechParts.Split(Sentence)!);
        // 括弧を読点にした名前 (「佐世保市（宇久地域を除く。）」など)
        Assert.AreSequenceEqual(new[] { "佐世保市、宇久地域には、", "雷注意報が出ています。" }, SpeechParts.Split("佐世保市、宇久地域には、雷注意報が出ています。")!);
        foreach (var t in new[] { "には、雷注意報が出ています。", "厚木市には、が出ています。", "厚木市には、知らない警報が出ています。", "宮崎県に、レベル5大雨特別警報が出ています。", "震源は日向灘です。" })
            Assert.IsNull(SpeechParts.Split(t), t);
    }

    [TestMethod]
    public void 同じ字の町村は府県予報区の名前の付いた形で作る()
    {
        var path = Path.Combine(root, "cities.json");
        File.WriteAllText(path, """{"1":["厚木市","神奈川県厚木市"],"2":["南牧村","群馬県南牧村"]}""");
        var names = SpeechParts.CityNames(path).ToList();
        Assert.Contains("厚木市", names);
        Assert.DoesNotContain("南牧村", names);
        Assert.Contains("群馬県南牧村", names);
        Assert.Contains("長野県南牧村", names);
    }

    [TestMethod]
    public async Task 部品を作り_起動し直しても使い_つないだ音を合成せずに返す()
    {
        var e = new FakeEngine();
        var v = Make(e, Parts());
        await v.Check();
        await Settle(v);
        // 決まった文が先
        var made = e.Made;
        Assert.IsTrue(made[..Readout.FixedTexts.Count].All(Readout.IsFixed));
        Assert.HasCount(Readout.FixedTexts.Count + 68, made);
        Assert.HasCount(68, Files());
        Assert.Contains((0.05, 0.31), e.Edges);
        Assert.Contains((0.05, 0.1), e.Edges);

        // 起動し直し
        var e2 = new FakeEngine();
        var v2 = Make(e2, Parts());
        await v2.Check();
        await Settle(v2);
        Assert.HasCount(Readout.FixedTexts.Count, e2.Made);
        Assert.AreSequenceEqual(FakeEngine.Wav(Sentence), await v2.Audio(Sentence));
        Assert.HasCount(Readout.FixedTexts.Count, e2.Made);
        // 部品の無い市町村は、その場で合成する
        var other = Sentence.Replace("厚木市", "海老名市", StringComparison.Ordinal);
        Assert.AreSequenceEqual(FakeEngine.Wav(other), await v2.Audio(other));
        Assert.AreEqual(other, e2.Made[^1]);
    }

    [TestMethod]
    public async Task 公開モードでも部品を作ってつなぐ()
    {
        var e = new FakeEngine();
        var v = Make(e, Parts(), shared: true);
        await v.Check();
        await Settle(v);
        var made = e.Made.Length;
        Assert.AreSequenceEqual(FakeEngine.Wav(Sentence), await v.Audio(Sentence));
        Assert.HasCount(made, e.Made);
        Assert.AreEqual(SpeechParts.KeyOf("1"), v.Info().Rev);
        Assert.AreNotEqual(SpeechParts.KeyOf("2"), v.Info().Rev);
    }

    [TestMethod]
    public async Task エンジンのバージョンが変わったら作り直し_そろってから前のものを消す()
    {
        var v = Make(new FakeEngine(), Parts());
        await v.Check();
        await Settle(v);
        var old = Directory.GetDirectories(root).Single();
        var e = new FakeEngine { Version = "2", HoldAt = "厚木市には、" };
        v = Make(e, Parts(version: "2"));
        await v.Check();
        await e.Reached.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken);
        Assert.IsTrue(Directory.Exists(old));
        e.Release.SetResult();
        await Settle(v);
        Assert.IsFalse(Directory.Exists(old));
        Assert.HasCount(68, Files());
    }

    [TestMethod]
    public async Task 緊急の文は_作りかけの部品1つだけを待ち_残りの部品と気象の文より先に合成する()
    {
        var e = new FakeEngine { HoldAt = "厚木市には、" };
        var v = Make(e, Parts());
        _ = v.Check();
        await e.Reached.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken);
        var before = e.Made.Length;
        _ = v.Audio("気象の長い文です。");
        v.Handle(PushKit.Eew(x => x with { Kind = "warning", Hypocenter = new Hypocenter { Name = "日向灘" }, WarnAreas = ["宮崎県南部平野部"] }));
        e.Release.SetResult();
        await Settle(v);
        Assert.AreSequenceEqual(
            new[] { "強い揺れに警戒が必要な地域は、宮崎県南部平野部です。", "震源は日向灘です。", "気象の長い文です。", "群馬県南牧村には、" },
            e.Made[before..]);
    }

    [TestMethod]
    public void 休む時間は合成の3倍で短くても1秒()
    {
        var v = new Voicevox(new FakeEngine());
        Assert.AreEqual(TimeSpan.FromSeconds(1), v.PartRest(TimeSpan.FromSeconds(0.1)));
        Assert.AreEqual(TimeSpan.FromSeconds(6), v.PartRest(TimeSpan.FromSeconds(2)));
    }

    [TestMethod]
    public async Task 空きが足りなければ書かずに止め_文はその場で合成する()
    {
        var e = new FakeEngine();
        var space = SpeechParts.Reserve;
        var parts = Parts(() => space);
        var v = Make(e, parts);
        await v.Check();
        await Settle(v);
        await v.Check();
        await Settle(v);
        Assert.IsEmpty(Files());
        Assert.AreSequenceEqual(FakeEngine.Wav(Sentence), await v.Audio(Sentence));
        // 空いたら続きを作る
        space = long.MaxValue;
        await v.Check();
        await Settle(v);
        await v.Check();
        Assert.HasCount(68, Files());
    }

    [TestMethod]
    public async Task 置き場に書けなくても_文はその場で合成する()
    {
        var file = Path.Combine(root, "file");
        File.WriteAllText(file, "");
        var e = new FakeEngine();
        var v = Make(e, new SpeechParts(Path.Combine(file, "speech"), "1", () => ["厚木市"]));
        Assert.IsTrue(await v.Check());
        await Settle(v);
        Assert.HasCount(Readout.FixedTexts.Count, e.Made);
        Assert.AreSequenceEqual(FakeEngine.Wav(Sentence), await v.Audio(Sentence));
    }

    [TestMethod]
    public async Task 合成できない部品が1つあっても_3回で飛ばして残りを作る()
    {
        var e = new FakeEngine { ErrorAt = "厚木市には、" };
        var v = Make(e, Parts());
        for (var i = 0; i < 5; i++)
        {
            await v.Check();
            await Settle(v);
        }
        Assert.AreEqual(3, e.Made.Count(t => t == "厚木市には、"));
        Assert.HasCount(67, Files());
        Assert.AreSequenceEqual(FakeEngine.Wav(Sentence), await v.Audio(Sentence));
    }

    [TestMethod]
    public async Task 壊れた部品は使わず作り直す()
    {
        var e = new FakeEngine();
        var v = Make(e, Parts());
        await v.Check();
        await Settle(v);
        await v.Check();
        foreach (var f in Files()) File.WriteAllBytes(f, [1, 2, 3]);
        Assert.AreSequenceEqual(FakeEngine.Wav(Sentence), await v.Audio(Sentence));
        Assert.AreEqual(Sentence, e.Made[^1]);
        await v.Check();
        await Settle(v);
        Assert.AreEqual(2, e.Made.Count(t => t == "厚木市には、"));
    }
}
