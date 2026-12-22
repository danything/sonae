using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Model;

namespace Sonae.Tests;

/// <summary>VOICEVOX のエンジンの代わり。合成した (speaker, text) を控え、WAV の代わりに字を返す</summary>
sealed class FakeEngine(bool down = false) : HttpMessageHandler
{
    /// <summary>アクセントを直す文。これだけ accent_phrases を付けて答える</summary>
    public const string AccentText = "震源はアクセントです。";
    public bool MoraDataDown;
    public readonly List<string> Synth = [];
    /// <summary>最後に受けた /synthesis の本文と型</summary>
    public (string Body, string? Type) LastSynthesis;
    public readonly Dictionary<string, (string Surface, string Pronunciation, int Accent)> Dict = [];

    static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (down) throw new HttpRequestException("connection refused");
        var url = request.RequestUri!;
        var q = WebUrl.ParseQuery(url.Query).ToDictionary(p => p.Key, p => p.Value);
        string Q(string k) => q.GetValueOrDefault(k) ?? "";
        lock (this)
        {
            switch ($"{request.Method} {url.AbsolutePath}")
            {
                case "GET /version":
                    return Json("\"0.26.1\"");
                case "GET /speakers":
                    return Json("""
                        [
                          {"name":"剣崎雌雄","speaker_uuid":"1a17ca16-7ee5-4ea5-b191-2f02ace24d21","styles":[{"name":"ノーマル","id":21,"type":"talk"}]},
                          {"name":"雀松朱司","speaker_uuid":"0acebdee-a4a5-4e12-a695-e19609728e30","styles":[
                            {"name":"ノーマル","id":52,"type":"talk"},{"name":"試し1","id":901,"type":"talk"},
                            {"name":"試し2","id":902,"type":"talk"},{"name":"試し3","id":903,"type":"talk"}]},
                          {"name":"青山龍星","speaker_uuid":"4f51116a-d9ee-4516-925d-21f183e2afad","styles":[{"name":"ノーマル","id":13,"type":"talk"}]}
                        ]
                        """);
                case "GET /user_dict":
                    var o = new JsonObject();
                    foreach (var (id, w) in Dict)
                        o[id] = new JsonObject { ["surface"] = w.Surface, ["pronunciation"] = w.Pronunciation, ["accent_type"] = w.Accent };
                    return Json(o.ToJsonString());
                case "POST /import_user_dict":
                    foreach (var (id, w) in JsonNode.Parse(request.Content!.ReadAsStream(cancellationToken))!.AsObject())
                        Dict[id] = ((string)w!["surface"]!, (string)w["pronunciation"]!, (int)w["accent_type"]!);
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case "POST /audio_query":
                    // エンジンの答えは空白と 1.0 の入った JSON (TS は JSON.stringify で詰めて送り返す)
                    return Json($$"""{"text": {{JsonValue.Create(Q("text")).ToJsonString(Model.Json.Options)}}, "speaker": "{{Q("speaker")}}", "speedScale": 1.0{{(Q("text") == AccentText ? $", \"accent_phrases\": {AccentsTests.Phrases("デテ'/イマ'ス").ToJsonString()}" : "")}}}""");
                case "POST /mora_data" when MoraDataDown:
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                case "POST /mora_data":
                    var phrases = JsonNode.Parse(request.Content!.ReadAsStream(cancellationToken))!.AsArray();
                    foreach (var p in phrases) p!["computed"] = true;
                    return Json(phrases.ToJsonString());
            }
        }
        if (request.Method == HttpMethod.Post && url.AbsolutePath == "/synthesis")
        {
            var raw = await request.Content!.ReadAsStringAsync(cancellationToken);
            lock (this) LastSynthesis = (raw, request.Content.Headers.ContentType?.ToString());
            var body = JsonNode.Parse(raw)!;
            var s = $"{(string)body["speaker"]!}:{(string)body["text"]!}";
            lock (this) Synth.Add(s);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(s)) };
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("not found") };
    }

    public string[] Made
    {
        get
        {
            lock (this) return [.. Synth];
        }
    }
}

sealed class MemoryVoiceStore(int? load = null) : IVoiceStore
{
    public readonly List<(int, string)> Saved = [];
    public int? Load() => load;
    public void Save(int id, string by) => Saved.Add((id, by));
}

/// <summary>VOICEVOX と家の設定 (HomeSettings)</summary>
[TestClass]
public sealed class VoicevoxTests
{
    public TestContext TestContext { get; set; } = null!;

    static Voicevox Make(FakeEngine e, IVoiceStore? store = null, long maxBytes = 64L * 1024 * 1024) =>
        new("http://vv:50021/", new HttpClient(e), store, () => PushKit.Now, maxBytes);

    /// <summary>列が空になるまで待つ (合成は順に 1 つずつ)</summary>
    async Task Settle(Voicevox v)
    {
        for (var i = 0; i < 500 && v.Busy; i++) await Task.Delay(5, TestContext.CancellationToken);
        Assert.IsFalse(v.Busy, "合成の列が空きません");
    }

    static SonaeEvent Warning(string place, string[] areas, string id = "20261114090800") =>
        PushKit.Eew(e => e with { EventId = id, Kind = "warning", Hypocenter = new Hypocenter { Name = place }, WarnAreas = [.. areas] });

    [TestMethod]
    public async Task つながったら規約を確かめた声だけを選べるようにし辞書を足し既定の声の決まった文を合成しておく()
    {
        var e = new FakeEngine();
        var v = Make(e);
        Assert.IsTrue(await v.Check());
        Assert.AreSequenceEqual(new[] { 21, 52, 901, 902, 903 }, v.Info().Voices.Select(x => x.Id).ToArray());
        Assert.Contains("渡島", e.Dict.Values.Select(w => w.Surface).ToList());
        await Settle(v);
        Assert.IsTrue(v.IsCached(Voices.DefaultSpeaker, Readout.Openings.EewWarning));
        Assert.IsFalse(v.IsCached(52, Readout.Openings.EewWarning));
        Assert.AreEqual("http://vv:50021", v.Url);
    }

    [TestMethod]
    public async Task 辞書は足りない語だけを足し読みが違えば直す()
    {
        var e = new FakeEngine();
        var v = Make(e);
        Reading[] words = [new("日向灘", "ヒュウガナダ", 3)];
        Assert.AreEqual(1, await v.SyncDictionary(words));
        Assert.AreEqual(0, await v.SyncDictionary(words));
        Assert.AreEqual(1, await v.SyncDictionary([new("日向灘", "ヒュウガナダ", 0)]));
        Assert.HasCount(1, e.Dict);
    }

    [TestMethod]
    public void 辞書に同じ語が二つ無い()
    {
        // 二つあると、つながりを確かめるたびに読みを入れ替え続ける
        var twice = Readings.All.GroupBy(r => r.Surface).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        Assert.IsEmpty(twice, string.Join("、", twice));
    }

    [TestMethod]
    public async Task 前の確認が終わる前に次の確認が来ても重ねて走らせず辞書に同じ語を二重に足さない()
    {
        var e = new FakeEngine();
        var v = Make(e);
        var both = await Task.WhenAll(v.Check(), v.Check());
        Assert.AreSequenceEqual(new[] { true, true }, both);
        Assert.HasCount(Readings.All.Count, e.Dict);
        // 終わった後の確認はまた走る (足りない語は無い)
        Assert.IsTrue(await v.Check());
        Assert.HasCount(Readings.All.Count, e.Dict);
        await Settle(v);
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
        Assert.AreSequenceEqual(new[] { "21:強い揺れに警戒が必要な地域は、宮崎県南部平野部です。", "21:震源は日向灘です。" }, e.Made[before..]);
        Assert.IsTrue(v.IsAllowed("震源は日向灘です。"));
        Assert.AreEqual("21:震源は日向灘です。", Encoding.UTF8.GetString(await v.Audio(v.Speaker, "震源は日向灘です。")));
        // audio_query の答えは JSON.stringify と同じく詰めて送り返し、型に charset を付けない (TS と同じ)
        Assert.AreEqual("""{"text":"震源は日向灘です。","speaker":"21","speedScale":1}""", e.LastSynthesis.Body);
        Assert.AreEqual("application/json", e.LastSynthesis.Type);
        // 同じ文は合成し直さない (持っている音を返す)
        Assert.HasCount(before + 2, e.Made);
        Assert.IsFalse(v.IsAllowed("勝手な文です。"));
    }

    [TestMethod]
    public async Task アクセントを直した文は高さと長さを計算し直して合成する()
    {
        var e = new FakeEngine();
        var v = Make(e);
        await v.Check();
        await Settle(v);
        v.Handle(Warning("アクセント", []));
        await Settle(v);
        var phrases = JsonNode.Parse(e.LastSynthesis.Body)!["accent_phrases"]!.AsArray();
        Assert.HasCount(1, phrases);
        Assert.AreEqual(1, (int)phrases[0]!["accent"]!);
        Assert.HasCount(5, phrases[0]!["moras"]!.AsArray());
        Assert.IsTrue((bool)phrases[0]!["computed"]!);
    }

    [TestMethod]
    public async Task アクセントを直せなくても直す前のまま合成する()
    {
        var e = new FakeEngine { MoraDataDown = true };
        var v = Make(e);
        await v.Check();
        await Settle(v);
        v.Handle(Warning("アクセント", []));
        await Settle(v);
        Assert.IsTrue(v.IsCached(v.Speaker, FakeEngine.AccentText));
        Assert.HasCount(2, JsonNode.Parse(e.LastSynthesis.Body)!["accent_phrases"]!.AsArray());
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
    public async Task つながらないときは使えないと返す()
    {
        var v = Make(new FakeEngine(down: true));
        Assert.IsFalse(await v.Check());
        Assert.IsFalse(v.Info().Available);
        Assert.IsFalse(v.Available);
    }

    [TestMethod]
    public async Task 音は上限を超えたら古いものから捨てる_決まった文は捨てない()
    {
        var e = new FakeEngine();
        var v = Make(e, maxBytes: 400);
        await v.Check();
        await Settle(v);
        for (var i = 0; i < 20; i++) v.Handle(Warning($"震源{i}", [], $"e{i}"));
        await Settle(v);
        Assert.IsFalse(v.IsCached(21, "震源は震源0です。"));
        Assert.IsTrue(v.IsCached(21, "震源は震源19です。"));
        Assert.IsTrue(v.IsCached(21, Readout.Openings.EewWarning));
    }

    [TestMethod]
    public async Task 声を替えると保存し新しい声で決まった文をすぐ合成し直し知らせる_前の声の決まった文は捨てられる()
    {
        var e = new FakeEngine();
        var store = new MemoryVoiceStore();
        var v = Make(e, store, 400);
        var heard = new List<int>();
        v.OnVoice(heard.Add);
        await v.Check();
        await Settle(v);
        Assert.AreEqual(21, v.Info().Voice);
        Assert.IsTrue(v.SetVoice(52, "sub-1"));
        Assert.AreSequenceEqual(new[] { (52, "sub-1") }, store.Saved.ToArray());
        Assert.AreSequenceEqual(new[] { 52 }, heard.ToArray());
        Assert.AreEqual(52, v.Info().Voice);
        await Settle(v);
        Assert.IsTrue(v.IsCached(52, Readout.Openings.EewWarning));
        // 上限を超えたので、前の声 (21) の決まった文から捨てた
        Assert.IsFalse(v.IsCached(21, Readout.Openings.EewWarning));
        // 同じ声を選び直しても、合成も知らせもしない
        var before = e.Made.Length;
        Assert.IsTrue(v.SetVoice(52, "sub-2"));
        await Settle(v);
        Assert.HasCount(before, e.Made);
        Assert.AreSequenceEqual(new[] { 52 }, heard.ToArray());
        // 規約で外した声・エンジンに無い声は選べない
        Assert.IsFalse(v.SetVoice(13, "sub-1"));
        Assert.IsFalse(v.SetVoice(999, "sub-1"));
        Assert.AreEqual(52, v.Info().Voice);
    }

    [TestMethod]
    public async Task 事象の文は選んである声1つだけで合成する()
    {
        var e = new FakeEngine();
        var v = Make(e, new MemoryVoiceStore(52));
        await v.Check();
        await Settle(v);
        // 決まった文も、既定の声 (21) では合成しない
        Assert.IsTrue(e.Made.All(s => s.StartsWith("52:", StringComparison.Ordinal)));
        Assert.IsFalse(v.IsCached(21, Readout.Openings.EewWarning));
        var before = e.Made.Length;
        v.Handle(Warning("日向灘", ["宮崎県南部平野部"]));
        await Settle(v);
        Assert.AreSequenceEqual(new[] { "52:強い揺れに警戒が必要な地域は、宮崎県南部平野部です。", "52:震源は日向灘です。" }, e.Made[before..]);
        Assert.AreEqual(52, v.Speaker);
    }

    [TestMethod]
    public async Task 保存した声はつながって声の一覧を読むまで既定の声_読めたら知らせる_一覧から無くなったら既定の声()
    {
        var e = new FakeEngine();
        var heard = new List<int>();
        var v = Make(e, new MemoryVoiceStore(901));
        v.OnVoice(heard.Add);
        Assert.AreEqual(21, v.Speaker);
        await v.Check();
        Assert.AreEqual(901, v.Speaker);
        Assert.AreSequenceEqual(new[] { 901 }, heard.ToArray());
        await Settle(v);
        var gone = Make(e, new MemoryVoiceStore(13));
        await gone.Check();
        Assert.AreEqual(21, gone.Speaker);
        await Settle(gone);
    }

    [TestMethod]
    public void 声をDBに保存し読み直せる_読めない値は無いものとする()
    {
        var dir = Directory.CreateTempSubdirectory("sonae-").FullName;
        try
        {
            using var db = new Database(new Settings { DataDir = dir });
            var s = new DbVoiceStore(db);
            Assert.IsNull(s.Load());
            s.Save(52, "sub-1");
            Assert.AreEqual(52, s.Load());
            s.Save(3, "sub-2");
            Assert.AreEqual(3, s.Load());
            Assert.AreEqual(3, HomeSettings.Read(db, "voice")!.Value.GetInt32());
            Assert.AreEqual("sub-2", db.Use(c => Sql.Text(c, "SELECT updated_by FROM settings WHERE key = 'voice'")));
            HomeSettings.Write(db, "voice", "\"52\"", "sub-1");
            Assert.IsNull(s.Load());
            db.Use(c => Sql.Run(c, "UPDATE settings SET value = '{' WHERE key = 'voice'"));
            Assert.IsNull(s.Load());
            Assert.IsNull(HomeSettings.Read(db, "voice"));
            HomeSettings.Write(db, "voice", "-1", "sub-1");
            Assert.IsNull(s.Load());
            HomeSettings.Write(db, "voice", "1.5", "sub-1");
            Assert.IsNull(s.Load());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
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
        Assert.IsNull(Voicevox.WavSeconds(Encoding.UTF8.GetBytes("21:こんにちは")));
        Assert.IsNull(Voicevox.WavSeconds([]));
    }

    [TestMethod]
    public void 声の情報を画面が読む形で書く()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Json.Options.Encoder }))
            new SpeechInfo(true, 21, 52, [new Voice(52, "雀松朱司", "ノーマル")]).Write(w);
        Assert.AreEqual("""{"available":true,"defaultSpeaker":21,"voice":52,"voices":[{"id":52,"name":"雀松朱司","style":"ノーマル"}]}""", Encoding.UTF8.GetString(ms.ToArray()));
    }
}
