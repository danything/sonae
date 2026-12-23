using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Sonae.Model;

namespace Sonae.Tests;

/// <summary>合成の子プロセスの代わり。合成した文を控え、音の中身が文の UTF-8 の WAV を返す</summary>
sealed class FakeEngine : ISpeechEngine
{
    readonly List<string> made = [];
    public readonly List<(double, double)> Edges = [];
    public string Version { get; init; } = "1";
    /// <summary>起こせない</summary>
    public bool Down;
    /// <summary>この文の合成はエラーにする</summary>
    public string? ErrorAt;
    /// <summary>この文の合成を始めたら知らせ、放すまで待つ</summary>
    public string? HoldAt;
    public readonly TaskCompletionSource Reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Heavy { get; set; }
    public int Restarts;

    public string[] Made
    {
        get
        {
            lock (made) return [.. made];
        }
    }

    public Task Start() => Down ? Task.FromException(new IOException("起きません")) : Task.CompletedTask;

    public async Task<byte[]> Synthesize(string text, double before, double after)
    {
        lock (made)
        {
            made.Add(text);
            Edges.Add((before, after));
        }
        if (text == ErrorAt) throw new InvalidOperationException("合成できません");
        if (text == HoldAt)
        {
            Reached.TrySetResult();
            await Release.Task;
        }
        return Wav(text);
    }

    public Task Restart()
    {
        Restarts++;
        Heavy = false;
        return Task.CompletedTask;
    }

    public void Stop() { }

    public static byte[] Wav(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(36 + data.Length);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(24000);
        w.Write(48000);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(data.Length);
        w.Write(data);
        return ms.ToArray();
    }
}

/// <summary>読み上げの合成の順と持ち方</summary>
[TestClass]
public sealed class VoicevoxTests
{
    public TestContext TestContext { get; set; } = null!;

    static Voicevox Make(FakeEngine e, long maxBytes = 64L * 1024 * 1024) => new(e, () => PushKit.Now, maxBytes);

    /// <summary>列が空になるまで待つ (合成は順に 1 つずつ)</summary>
    async Task Settle(Voicevox v)
    {
        for (var i = 0; i < 500 && v.Busy; i++) await Task.Delay(5, TestContext.CancellationToken);
        Assert.IsFalse(v.Busy, "合成の列が空きません");
    }

    static SonaeEvent Warning(string place, string[] areas, string id = "20261114090800") =>
        PushKit.Eew(e => e with { EventId = id, Kind = "warning", Hypocenter = new Hypocenter { Name = place }, WarnAreas = [.. areas] });

    [TestMethod]
    public void 辞書に同じ語が二つ無い()
    {
        var twice = Readings.All.GroupBy(r => r.Surface).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        Assert.IsEmpty(twice, string.Join("、", twice));
    }

    [TestMethod]
    public async Task 使えるようになったら決まった文を合成しておく_動いている間はやり直さない()
    {
        var e = new FakeEngine();
        var v = Make(e);
        Assert.IsTrue(await v.Check());
        await Settle(v);
        Assert.AreSequenceEqual(Readout.FixedTexts.Distinct().ToArray(), e.Made);
        Assert.IsTrue(await v.Check());
        await Settle(v);
        Assert.HasCount(Readout.FixedTexts.Count, e.Made);
    }

    [TestMethod]
    public void 長い文は句点か読点で区切り_つなぐと元の文になる()
    {
        Assert.AreSequenceEqual(new[] { "震源は日向灘です。" }, Voicevox.Pieces("震源は日向灘です。"));
        var areas = $"大津波警報が出ている地域は、{string.Join("、", Enumerable.Repeat("北海道太平洋沿岸東部", 40))}です。";
        var pieces = Voicevox.Pieces(areas);
        Assert.AreEqual(areas, string.Concat(pieces));
        Assert.IsTrue(pieces.All(p => p.Length <= Voicevox.PieceMax));
        Assert.IsTrue(pieces[..^1].All(p => p.EndsWith('、')));
        // 読点より句点で切る
        var two = $"{new string('あ', 50)}。{new string('い', 20)}、{new string('う', 40)}。";
        Assert.AreSequenceEqual(new[] { new string('あ', 50) + "。", $"{new string('い', 20)}、{new string('う', 40)}。" }, Voicevox.Pieces(two));
        // 切る所が無ければそのまま
        var solid = new string('あ', 200) + "。";
        Assert.AreSequenceEqual(new[] { solid }, Voicevox.Pieces(solid));
        Assert.AreSequenceEqual(new[] { new string('あ', 200) + "、", "い。" }, Voicevox.Pieces(new string('あ', 200) + "、い。"));
    }

    [TestMethod]
    public async Task 区切った文はつないで1つの音にする()
    {
        var e = new FakeEngine();
        var v = Make(e);
        await v.Check();
        await Settle(v);
        var before = e.Made.Length;
        var text = $"{new string('あ', 60)}、{new string('い', 60)}、{new string('う', 60)}。";
        Assert.AreSequenceEqual(FakeEngine.Wav(text), await v.Audio(text));
        Assert.HasCount(before + 3, e.Made);
        Assert.AreSequenceEqual(new[] { (0.1, 0.31), (0.05, 0.31), (0.05, 0.1) }, e.Edges[before..].ToArray());
    }

    [TestMethod]
    public async Task メモリが増えたら_待っている文を合成し終えてから起こし直す()
    {
        var e = new FakeEngine { HoldAt = "一。" };
        var v = Make(e);
        await v.Check();
        await Settle(v);
        _ = v.Audio("一。");
        await e.Reached.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.CancellationToken);
        e.Heavy = true;
        var next = v.Audio("二。");
        // 管理画面の「音声の合成待ち」。合成している文は数えない
        Assert.AreEqual(1, v.Waiting);
        Assert.AreEqual(0, e.Restarts);
        e.Release.SetResult();
        await next;
        await Settle(v);
        Assert.AreEqual(1, e.Restarts);
        Assert.AreEqual("二。", e.Made[^1]);
    }

    [TestMethod]
    public async Task 事象を受けたら変わる文を合成する_受けていない文は読ませない()
    {
        var e = new FakeEngine();
        var v = Make(e);
        await v.Check();
        await Settle(v);
        var before = e.Made.Length;
        v.Handle(Warning("日向灘", ["宮崎県南部平野部"]));
        await Settle(v);
        Assert.AreSequenceEqual(new[] { "強い揺れに警戒が必要な地域は、宮崎県南部平野部です。", "震源は日向灘です。" }, e.Made[before..]);
        Assert.IsTrue(v.IsAllowed("震源は日向灘です。"));
        Assert.AreSequenceEqual(FakeEngine.Wav("震源は日向灘です。"), await v.Audio("震源は日向灘です。"));
        // 同じ文は合成し直さない (持っている音を返す)
        Assert.HasCount(before + 2, e.Made);
        Assert.IsFalse(v.IsAllowed("勝手な文です。"));
    }

    [TestMethod]
    public void 古い事象を次々に開かれても受けた事象の文は残り開いた文は古いものから捨てる()
    {
        var v = Make(new FakeEngine());
        v.Handle(Warning("日向灘", []));
        v.Open(Enumerable.Range(0, Voicevox.OpenedMax + 1).Select(i => new NoticeEvent("eew", PushKit.BaseEew with { EventId = $"{i}", Kind = "warning", Hypocenter = new Hypocenter { Name = $"所{i}" } })));
        Assert.IsTrue(v.IsAllowed("震源は日向灘です。"));
        Assert.IsTrue(v.IsAllowed($"震源は所{Voicevox.OpenedMax}です。"));
        Assert.IsFalse(v.IsAllowed("震源は所0です。"));
    }

    [TestMethod]
    public async Task 起こせない間は使えないと返し_起きたら使える()
    {
        var e = new FakeEngine { Down = true };
        var v = Make(e);
        Assert.IsFalse(await v.Check());
        Assert.IsFalse(v.Info().Available);
        e.Down = false;
        Assert.IsTrue(await v.Check());
        Assert.IsTrue(v.Info().Available);
        await Settle(v);
    }

    [TestMethod]
    public async Task 音は上限を超えたら古いものから捨てる_決まった文は捨てない()
    {
        var e = new FakeEngine();
        var v = Make(e, maxBytes: 3000);
        await v.Check();
        await Settle(v);
        for (var i = 0; i < 20; i++) v.Handle(Warning($"震源{i}", [], $"e{i}"));
        await Settle(v);
        Assert.IsFalse(v.IsCached("震源は震源0です。"));
        Assert.IsTrue(v.IsCached("震源は震源19です。"));
        Assert.IsTrue(v.IsCached(Readout.Openings.EewWarning));
    }

    /// <summary>24000 Hz・16 bit・モノラル (VOICEVOX の既定) の WAV。音は samples 個</summary>
    static byte[] Wav(int samples, byte[]? extra = null)
    {
        extra ??= [];
        var data = samples * 2;
        var b = new byte[44 + extra.Length + data];
        void Put(int at, string s) => Encoding.ASCII.GetBytes(s).CopyTo(b, at);
        Put(0, "RIFF");
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)(b.Length - 8));
        Put(8, "WAVE");
        Put(12, "fmt ");
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(24), 24000);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(28), 48000);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(34), 16);
        extra.CopyTo(b, 36);
        Put(36 + extra.Length, "data");
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(40 + extra.Length), (uint)data);
        return b;
    }

    [TestMethod]
    public void WAVの秒数をdataの大きさと1秒あたりのバイト数から出す()
    {
        Assert.AreEqual(1, Voicevox.WavSeconds(Wav(24000)));
        Assert.AreEqual(1.5, Voicevox.WavSeconds(Wav(36000)));
        // fmt と data の間にほかのチャンクがあっても読む
        var list = new byte[12];
        Encoding.ASCII.GetBytes("LIST").CopyTo(list, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(4), 4);
        Assert.AreEqual(0.5, Voicevox.WavSeconds(Wav(12000, list)));
        // WAV でなければ null
        Assert.IsNull(Voicevox.WavSeconds(Encoding.UTF8.GetBytes("こんにちは、こんにちは")));
        Assert.IsNull(Voicevox.WavSeconds([]));
    }

    [TestMethod]
    public void 声を選べたころの画面が読む項目も書く()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Json.Options.Encoder }))
            new SpeechInfo(true, "a1").Write(w);
        Assert.AreEqual("""{"available":true,"voice":21,"voices":[{"id":21,"name":"剣崎雌雄","style":"ノーマル"}],"rev":"a1"}""", Encoding.UTF8.GetString(ms.ToArray()));
    }
}
