using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>選べる声 1 つ (キャラクターとスタイルの組。id は VOICEVOX のスタイルの id)</summary>
public sealed record Voice(int Id, string Name, string Style);

/// <summary>声の情報 (GET /api/speech)。Rev は公開モードだけで、エンジン・声・読み・アクセントのどれかが変わると変わる (覚えさせた音を取り直させる)</summary>
public sealed record SpeechInfo(bool Available, int DefaultSpeaker, int Voice, IReadOnlyList<Voice> Voices, string? Rev = null)
{
    public void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteBoolean("available", Available);
        w.WriteNumber("defaultSpeaker", DefaultSpeaker);
        w.WriteNumber("voice", Voice);
        w.WriteStartArray("voices");
        foreach (var v in Voices)
        {
            w.WriteStartObject();
            w.WriteNumber("id", v.Id);
            w.WriteString("name", v.Name);
            w.WriteString("style", v.Style);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (Rev is not null) w.WriteString("rev", Rev);
        w.WriteEndObject();
    }
}

/// <summary>
/// 読み上げの声 (VOICEVOX の話者) の決まり (docs/design.md の 2.4)。
/// 選べるのは、キャラクターの利用規約を読んで、クレジット (「VOICEVOX:&lt;名前&gt;」) を出すだけで
/// この使い方 (アプリ・会社が公開するソフトウェアの中での読み上げ) ができると確かめたものだけ
/// (2026-11-14 に、エンジン 0.26.1 の 44 人の規約を読んだ)。名前とスタイルはエンジンの <c>/speakers</c> から取り、
/// ここには話者の uuid だけを持つ。エンジンが新しく足したキャラクターは、規約を読んでここに足すまで出さない。
/// 外したもの (企業が関わる利用・商用利用に事前の確認や申請が要る、または法人の利用を許していない):
/// 青山龍星・もち子さん・後鬼・No.7・Voidoll・ぞん子・ユーレイちゃん・猫使アル・猫使ビィ・夜語トバリ・
/// 暁記ミタマ・里石ユカ。琴詠ニアは詳しい規約の本文が見つからず、確かめられないので外した。
/// </summary>
public static class Voices
{
    /// <summary>既定の声: 剣崎雌雄 (ノーマル)</summary>
    public const int DefaultSpeaker = 21;

    /// <summary>選べるキャラクター (話者の uuid)。利用規約を読んで、クレジットを出すだけでこの使い方ができると確かめたものだけ</summary>
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>
    {
        "7ffcb7ce-00ec-4bdc-82cd-45a8889e43ff", // 四国めたん
        "388f246b-8c41-4ac1-8e2d-5d79f3ff56d9", // ずんだもん
        "35b2c544-660e-401e-b503-0e14c635303a", // 春日部つむぎ
        "3474ee95-c274-47f9-aa1a-8322163d96f1", // 雨晴はう
        "b1a81618-b27b-40d2-b0ea-27a9ad408c4b", // 波音リツ
        "c30dc15a-0992-4f8d-8bb8-ad3b314e6a6f", // 玄野武宏
        "e5020595-5c5d-4e87-b849-270a518d0dcf", // 白上虎太郎
        "8eaad775-3119-417e-8cf4-2a10bfd592c8", // 冥鳴ひまり
        "481fb609-6446-4870-9f46-90c4dd623403", // 九州そら
        "1a17ca16-7ee5-4ea5-b191-2f02ace24d21", // 剣崎雌雄
        "67d5d8da-acd7-4207-bb10-b5542d3a663b", // WhiteCUL
        "468b8e94-9da4-4f7a-8715-a22a48844f9e", // ちび式じい
        "0693554c-338e-4790-8982-b9c6d476dc69", // 櫻歌ミコ
        "a8cc6d22-aad0-4ab8-bf1e-2f843924164a", // 小夜/SAYO
        "882a636f-3bac-431a-966d-c5e6bba9f949", // ナースロボ＿タイプＴ
        "471e39d2-fb11-4c8c-8d89-4b322d2498e0", // †聖騎士 紅桜†
        "0acebdee-a4a5-4e12-a695-e19609728e30", // 雀松朱司
        "7d1e7ba7-f957-40e5-a3fc-da49f769ab65", // 麒ヶ島宗麟
        "ba5d2428-f7e0-4c20-ac41-9dd56e9178b4", // 春歌ナナ
        "1f18ffc3-47ea-4ce0-9829-0576d03a7ec8", // 中国うさぎ
        "04dbd989-32d0-40b4-9e71-17c920f2a8a9", // 栗田まろん
        "dda44ade-5f9c-4a3a-9d2c-2a976c7476d9", // あいえるたん
        "287aa49f-e56b-4530-a469-855776c84a8d", // 満別花丸
        "4614a7de-9829-465d-9791-97eb8a5f9b86", // 中部つるぎ
        "3b91e034-e028-4acb-a08d-fbdcd207ea63", // 離途
        "0b466290-f9b6-4718-8d37-6c0c81e824ac", // 黒沢冴白
        "80802b2d-8c75-4429-978b-515105017010", // 東北ずん子
        "1bd6b32b-d650-4072-bbe5-1d0ef4aaa28b", // 東北きりたん
        "ab4c31a3-8769-422a-b412-708f5ae637e8", // 東北イタコ
        "3be49e15-34bb-48a0-9e2f-9b80c96e9905", // あんこもん
        "0d1745d9-ba28-4bf1-b792-3e670ee980ee", // ブイブイ・コバコ
    };
}

/// <summary>
/// VOICEVOX のエンジン (別のプロセス) で読み上げの音を作る (docs/design.md の 2.4)。
/// 声はこの家で 1 つ (DB)。事象を受けたら原稿の変わる文を選んである声で合成して持つ。決まった文は、つながったとき・声を替えたときに合成しておく。
/// 合成は 1 つずつ順に (事象の文を、声の下ごしらえより先に)。地名の読みはユーザー辞書で直す。
/// 合成できる文は、決まった文と、受けた事象の原稿の文だけ (勝手な文をエンジンに読ませない)
/// </summary>
public sealed class Voicevox
{
    /// <summary>合成を待つ上限。CPU の合成は長い文で数秒かかる</summary>
    const int SynthTimeoutMs = 30_000;
    /// <summary>つながりを確かめる間隔</summary>
    const int CheckMs = 60_000;
    /// <summary>合成してよい文 (受けた事象の原稿) を覚える数 (気象警報・注意報は 1 通で市町村等ごとの文を通すので多めに)</summary>
    const int AllowedTextsMax = 20_000;
    /// <summary>人が開いた事象の報を覚える数 (府県予報区は種別ごとに 1 つ)</summary>
    internal const int OpenedMax = 300;

    sealed record Job(string Key, Func<Task> Run);

    static string KeyOf(int speaker, string text) => $"{speaker.ToString(CultureInfo.InvariantCulture)}\n{text}";
    static int SpeakerOfKey(string key) => int.Parse(key.AsSpan(0, key.IndexOf('\n', StringComparison.Ordinal)), CultureInfo.InvariantCulture);
    static string TextOfKey(string key) => key[(key.IndexOf('\n', StringComparison.Ordinal) + 1)..];

    public string Url { get; }
    public int DefaultSpeaker => Voices.DefaultSpeaker;

    readonly HttpClient http;
    readonly Func<double> now;
    readonly long maxBytes;
    readonly IVoiceStore? voiceStore;
    readonly Lock gate = new();
    /// <summary>選んである声 (覚えた値のまま。選べるかは Speaker で見る)</summary>
    int? chosen;
    readonly List<Action<int>> voiceListeners = [];

    volatile bool available;
    IReadOnlyList<Voice> voices = [];

    readonly OrderedDictionary<string, byte[]> cache = [];
    /// <summary>辞書を直すたびに 1 つ進める。前の世代で合成を始めた音は持たない</summary>
    int generation;
    long bytes;
    readonly Dictionary<string, Task<byte[]>> pending = [];
    readonly List<Job> urgent = [];
    readonly List<Job> background = [];
    /// <summary>合成を待っている数</summary>
    public int Waiting { get { lock (gate) return urgent.Count + background.Count; } }
    /// <summary>部品作り。ほかに合成するものが無いときだけ、1 つずつ</summary>
    Job? part;
    readonly SpeechParts? parts;
    bool building;
    string version = "";
    string? rev;
    bool working;
    /// <summary>いま走っている確かめ (重ねて走らせない)</summary>
    Task<bool>? checking;
    /// <summary>値は、ほかの文より先に合成するか (緊急地震速報・津波・地震の文)</summary>
    readonly OrderedDictionary<string, bool> allowed = [];
    /// <summary>公開モード。声は既定の 1 つに決める</summary>
    readonly bool shared;
    /// <summary>人が開いた事象の文 (報ごと)。別に持ち、古い事象を次々に開かれても、受けた事象の文 (allowed) を押し出さない</summary>
    readonly OrderedDictionary<string, HashSet<string>> opened = [];

    public Voicevox(string url, HttpClient http, IVoiceStore? store = null, Func<double>? now = null, long maxBytes = 64L * 1024 * 1024, SpeechParts? parts = null, bool shared = false)
    {
        this.parts = parts;
        this.shared = shared;
        Url = url.TrimEnd('/');
        this.http = http;
        this.now = now ?? (() => Time.NowMs());
        this.maxBytes = maxBytes;
        voiceStore = store;
        foreach (var t in Readout.FixedTexts) allowed.TryAdd(t, true);
        try
        {
            chosen = store?.Load();
        }
        catch (Exception err)
        {
            Console.Error.WriteLine($"[voicevox] 選んである声を読めませんでした: {Fetching.Describe(err)}");
        }
    }

    public bool Available => available;

    public IReadOnlyList<Voice> VoiceList
    {
        get
        {
            lock (gate) return voices;
        }
    }

    /// <summary>いま読む声。選んである声がエンジンの選べる声に無ければ (つながる前・エンジンを替えて無くなった・規約で外した) 既定の声</summary>
    public int Speaker
    {
        get
        {
            lock (gate) return chosen is { } c && voices.Any(v => v.Id == c) ? c : DefaultSpeaker;
        }
    }

    /// <summary>画面に渡す情報</summary>
    public SpeechInfo Info() => new(available, DefaultSpeaker, Speaker, shared ? [.. VoiceList.Where(v => v.Id == DefaultSpeaker)] : VoiceList, rev);

    /// <summary>読む声が替わったら呼ぶ (開いている画面へ SSE で知らせる)。やめる関数を返す</summary>
    public Action OnVoice(Action<int> fn)
    {
        lock (gate) voiceListeners.Add(fn);
        return () =>
        {
            lock (gate) voiceListeners.Remove(fn);
        };
    }

    /// <summary>この家の声を替える。選べない声なら false。替えたら覚え、新しい声で決まった文をすぐ合成し直し、開いている画面に知らせる</summary>
    public bool SetVoice(int id, string by)
    {
        if (!IsVoice(id)) return false;
        var before = Speaker;
        voiceStore?.Save(id, by);
        lock (gate) chosen = id;
        if (Speaker != before) VoiceChanged();
        return true;
    }

    void VoiceChanged()
    {
        var s = Speaker;
        Console.WriteLine($"[voicevox] 読む声を {s} にしました");
        if (available)
        {
            Warm(s);
            BuildParts(s);
        }
        Action<int>[] listeners;
        lock (gate) listeners = [.. voiceListeners];
        foreach (var fn in listeners)
        {
            try
            {
                fn(s);
            }
            catch (Exception err)
            {
                Console.Error.WriteLine($"[voicevox] 読む声が替わったことを画面に配れませんでした: {Fetching.Describe(err)}");
            }
        }
    }

    /// <summary>選べる声か (つながる前は既定の声だけ)</summary>
    bool IsVoice(int id)
    {
        lock (gate) return id == DefaultSpeaker || voices.Any(v => v.Id == id);
    }

    public bool IsAllowed(string text)
    {
        lock (gate) return allowed.ContainsKey(text) || opened.Values.Any(t => t.Contains(text));
    }

    public bool IsCached(int speaker, string text)
    {
        lock (gate) return cache.ContainsKey(KeyOf(speaker, text));
    }

    /// <summary>合成を待っているか (試験が、列が空くまで待つ)</summary>
    internal bool Busy
    {
        get
        {
            lock (gate) return working || building || pending.Count > 0 || checking is not null;
        }
    }

    static void Forget(Task t) => t.ContinueWith(x => _ = x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    /// <summary>決まった文をこの声で合成しておく (後回しの列に入れる)</summary>
    void Warm(int speaker)
    {
        foreach (var t in Readout.FixedTexts) Forget(Audio(speaker, t, false));
    }

    /// <summary>受けた事象の原稿を、選んである声 1 つで合成しておく</summary>
    public void Handle(SonaeEvent e)
    {
        var n = Notify.NoticeOf(e, now());
        if (n is null) return;
        var texts = Readout.Of(n);
        // 気象警報・注意報は住んでいる地域で文が変わるので、市町村等ごとの文も通す (合成は画面がリクエストしたときだけ)
        var first = e.Type is "eew" or "tsunami" or "quake";
        foreach (var p in Readout.Candidates(n))
        {
            Allow(p, first);
            parts?.Want(p);
        }
        if (!available) return;
        var speaker = Speaker;
        foreach (var p in texts)
            if (!Readout.IsFixed(p)) Forget(Audio(speaker, p, true));
    }

    /// <summary>
    /// 人が開いた詳しい内容の原稿を、合成してよい文に足す (「読み上げを聞く」。起動し直した後と、古い事象でも読めるように)。
    /// 文は DB にある事象からサーバーが作り、画面からは受けない。合成は画面がリクエストしたときだけ
    /// </summary>
    public void Open(IEnumerable<NoticeEvent> events)
    {
        foreach (var e in events)
        {
            // 画面は開いている間、何度も読み直す。同じ報の原稿は作り直さない (市町村の多い府県予報区は重い)
            var key = e.Data switch
            {
                Eew x => $"{e.Type}\n{x.EventId}\n{x.UpdatedAt}",
                Quake x => $"{e.Type}\n{x.Id}\n{x.UpdatedAt}",
                Tsunami x => $"{e.Type}\n{x.Id}\n{x.UpdatedAt}",
                Advisory x => $"{e.Type}\n{x.Id}\n{x.UpdatedAt}",
                Volcano x => $"{e.Type}\n{x.Id}\n{x.UpdatedAt}",
                WeatherWarning x => $"{e.Type}\n{x.Id}\n{x.UpdatedAt}",
                WeatherInfo x => $"{e.Type}\n{x.Id}\n{x.UpdatedAt}",
                _ => null,
            };
            if (key is null) continue;
            HashSet<string>? texts;
            lock (gate) opened.TryGetValue(key, out texts);
            // 古さは見ない。読んでよいか (終わった緊急地震速報など) は画面が決める (src/lib/listen.ts)
            texts ??= Notify.NoticeOf(e, double.NegativeInfinity) is { } n ? [.. Readout.Candidates(n)] : [];
            if (texts.Count == 0) continue;
            lock (gate)
            {
                // 開いたばかりのものを後ろへ (古いものから捨てる)
                opened.Remove(key);
                opened.Add(key, texts);
                if (opened.Count > OpenedMax) opened.RemoveAt(0);
            }
        }
    }

    void Allow(string text, bool first)
    {
        lock (gate)
        {
            if (!allowed.TryAdd(text, first)) return;
            if (allowed.Count <= AllowedTextsMax + Readout.FixedTexts.Count) return;
            for (var i = 0; i < allowed.Count; i++)
            {
                if (Readout.IsFixed(allowed.GetAt(i).Key)) continue;
                allowed.RemoveAt(i);
                break;
            }
        }
    }

    /// <summary>
    /// 音 (WAV) を返す。持っていればすぐ、合成中ならそれを待ち、無ければ列に入れる。
    /// urgent は事象の文と、画面が待っている文。下ごしらえより先に合成する
    /// </summary>
    public Task<byte[]> Audio(int speaker, string text, bool urgent = true)
    {
        // 部品がそろっていれば、エンジンを待たずにつないで返す
        if (parts?.Join(speaker, text) is { } joined) return Task.FromResult(joined);
        var key = KeyOf(speaker, text);
        TaskCompletionSource<byte[]> done;
        lock (gate)
        {
            if (cache.Remove(key, out var hit))
            {
                // 新しく使ったものを後ろへ (古いものから捨てる)
                cache.Add(key, hit);
                return Task.FromResult(hit);
            }
            if (pending.TryGetValue(key, out var running))
            {
                if (urgent) Promote(key);
                return running;
            }
            done = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var job = new Job(key, async () =>
            {
                // 合成の途中で辞書が変わったら、その音は持たない (古い読みのことがある)
                int gen;
                lock (gate) gen = generation;
                try
                {
                    var wav = await Synthesize(speaker, text);
                    lock (gate)
                    {
                        if (gen == generation) Store(key, wav);
                        pending.Remove(key);
                    }
                    done.SetResult(wav);
                }
                catch (Exception err)
                {
                    lock (gate) pending.Remove(key);
                    done.SetException(err);
                }
            });
            if (urgent) Queue(job);
            else background.Add(job);
            pending[key] = done.Task;
        }
        Pump();
        return done.Task;
    }

    void Promote(string key)
    {
        var i = background.FindIndex(j => j.Key == key);
        if (i < 0) return;
        var job = background[i];
        background.RemoveAt(i);
        Queue(job);
    }

    /// <summary>急ぐ列に足す (gate の中で呼ぶ)。緊急地震速報・津波・地震の文は、ほかの文の前に入れる</summary>
    void Queue(Job job)
    {
        bool First(Job j) => allowed.GetValueOrDefault(TextOfKey(j.Key));
        var at = First(job) ? urgent.FindIndex(j => !First(j)) : -1;
        urgent.Insert(at < 0 ? urgent.Count : at, job);
    }

    /// <summary>部品を作った後に休む時間。合成にかかった時間の 3 倍 (エンジンを使うのは長くて 4 分の 1)</summary>
    internal Func<TimeSpan, TimeSpan> PartRest { get; init; } = took => took * 3 < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : took * 3;

    /// <summary>この声の部品で足りないものを、1 つずつ間を空けて作る。もう作っていれば何もしない</summary>
    void BuildParts(int speaker)
    {
        if (parts is null) return;
        parts.Use(version, speaker);
        lock (gate)
        {
            if (building) return;
            building = true;
        }
        _ = Task.Run(async () =>
        {
            string? text = null;
            try
            {
                while (available && (text = parts.Next()) is not null) await Task.Delay(PartRest(await MakePart(text)));
            }
            catch (Exception err)
            {
                if (text is not null) parts.Fail(text);
                // 次につながりを確かめたとき (1 分ごと) に続きから作る
                Console.Error.WriteLine($"[voicevox] 部品を作れませんでした: {Fetching.Describe(err)}");
            }
            lock (gate) building = false;
        });
    }

    /// <summary>部品を 1 つ作る。かかった時間を返す</summary>
    async Task<TimeSpan> MakePart(string text)
    {
        var done = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
            part = new Job("", async () =>
            {
                try
                {
                    var speaker = Speaker;
                    int gen;
                    lock (gate) gen = generation;
                    var started = Stopwatch.GetTimestamp();
                    var wav = await SynthesizeOnce(speaker, text, SpeechParts.Edge(text));
                    lock (gate)
                        if (gen == generation) parts!.Hold(speaker, text, wav);
                    done.SetResult(Stopwatch.GetElapsedTime(started));
                }
                catch (Exception err)
                {
                    done.SetException(err);
                }
            });
        Pump();
        return await done.Task;
    }

    void Pump()
    {
        lock (gate)
        {
            if (working) return;
            working = true;
        }
        _ = Task.Run(async () =>
        {
            for (; ; )
            {
                Job? job;
                lock (gate)
                {
                    var from = urgent.Count > 0 ? urgent : background;
                    if (from.Count > 0)
                    {
                        job = from[0];
                        from.RemoveAt(0);
                    }
                    else if (part is not null)
                    {
                        job = part;
                        part = null;
                    }
                    else
                    {
                        working = false;
                        return;
                    }
                }
                try
                {
                    await job.Run();
                }
                catch (Exception)
                {
                    // 待っている側に渡してある
                }
            }
        });
    }

    /// <summary>持つ (gate の中で呼ぶ)。選んである声の決まった文は捨てない。前の声の決まった文は、ほかと同じく古いものから捨てる</summary>
    void Store(string key, byte[] wav)
    {
        cache[key] = wav;
        bytes += wav.Length;
        var keep = chosen is { } c && voices.Any(v => v.Id == c) ? c : DefaultSpeaker;
        foreach (var k in cache.Keys.ToArray())
        {
            if (bytes <= maxBytes) break;
            if (k == key || (SpeakerOfKey(k) == keep && Readout.IsFixed(TextOfKey(k)))) continue;
            bytes -= cache[k].Length;
            cache.Remove(k);
        }
    }

    async Task<HttpResponseMessage> Call(string path, HttpMethod? method = null, HttpContent? content = null, int timeout = SynthTimeoutMs)
    {
        using var cts = new CancellationTokenSource(timeout);
        using var req = new HttpRequestMessage(method ?? HttpMethod.Get, $"{Url}{path}") { Content = content };
        var res = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token);
        if (!res.IsSuccessStatusCode)
        {
            res.Dispose();
            throw new HttpRequestException($"VOICEVOX {path.Split('?')[0]} {(int)res.StatusCode}");
        }
        return res;
    }

    static async Task<JsonElement> JsonOf(HttpResponseMessage res)
    {
        using (res)
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync());
            return doc.RootElement.Clone();
        }
    }

    /// <summary>
    /// audio_query で読みと抑揚を作り、synthesis で WAV にする。かかった秒数と音の秒数を 1 行で出す
    /// (話している間に次の文が間に合うかを見るため。文の中身は出さず、字数だけ)
    /// </summary>
    async Task<byte[]> Synthesize(int speaker, string text)
    {
        var started = Stopwatch.GetTimestamp();
        var wav = await SynthesizeOnce(speaker, text);
        var took = Stopwatch.GetElapsedTime(started).TotalSeconds;
        var sound = WavSeconds(wav);
        Console.WriteLine($"[voicevox] 合成 {(Readout.IsFixed(text) ? "決まった文" : "事象の文")} {text.Length} 字 声 {speaker}: " +
            $"{ForeignJs.ToFixed(took, 2)} 秒 / 音 {(sound is { } s ? ForeignJs.ToFixed(s, 2) : "?")} 秒");
        return wav;
    }

    /// <summary>型に charset は付けない</summary>
    static StringContent JsonContent(string json)
    {
        var content = new StringContent(json, Encoding.UTF8);
        content.Headers.ContentType = new("application/json");
        return content;
    }

    async Task<byte[]> SynthesizeOnce(int speaker, string text, (double Before, double After)? edge = null)
    {
        var sp = speaker.ToString(CultureInfo.InvariantCulture);
        var q = YoutubeSource.Form([("speaker", sp), ("text", text)]);
        string query;
        // 読んだ JSON は詰めて書き直して送る (数は JS の書き方)
        using (var res = await Call($"/audio_query?{q}", HttpMethod.Post))
        using (var doc = JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync()))
        {
            query = JsJson.Stringify(doc.RootElement);
            if (doc.RootElement.TryGetProperty("accent_phrases", out var given) && JsonArray.Create(given) is { } phrases && Accents.Apply(phrases))
            {
                // 直せなくても読み上げは止めない (直す前のまま合成する)
                try
                {
                    using var fix = JsonContent(phrases.ToJsonString(Json.NodeOptions));
                    var node = JsonObject.Create(doc.RootElement)!;
                    node["accent_phrases"] = JsonArray.Create(await JsonOf(await Call($"/mora_data?speaker={sp}", HttpMethod.Post, fix, 5_000)));
                    query = node.ToJsonString(Json.NodeOptions);
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"[voicevox] アクセントを直せませんでした: {Fetching.Describe(e)}");
                }
            }
        }
        if (edge is { } silence)
        {
            var node = JsonNode.Parse(query)!.AsObject();
            node["prePhonemeLength"] = silence.Before;
            node["postPhonemeLength"] = silence.After;
            query = node.ToJsonString(Json.NodeOptions);
        }
        using var content = JsonContent(query);
        using var synth = await Call($"/synthesis?speaker={sp}", HttpMethod.Post, content);
        return await synth.Content.ReadAsByteArrayAsync();
    }

    /// <summary>選べる声を /speakers から作る (規約を確かめたキャラクターだけ)</summary>
    async Task LoadVoices()
    {
        var list = await JsonOf(await Call("/speakers", timeout: 10_000));
        var found = new List<Voice>();
        foreach (var s in list.EnumerateArray())
        {
            var name = s.GetProperty("name").GetString() ?? "";
            var uuid = s.GetProperty("speaker_uuid").GetString() ?? "";
            foreach (var st in s.GetProperty("styles").EnumerateArray())
            {
                var type = st.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "talk";
                if (type.EndsWith("talk", StringComparison.Ordinal) && Voices.Allowed.Contains(uuid))
                    found.Add(new Voice(st.GetProperty("id").GetInt32(), name, st.GetProperty("name").GetString() ?? ""));
            }
        }
        lock (gate) voices = found;
    }

    /// <summary>/import_user_dict に渡す形。読みと核のほかは、/user_dict_word が固有名詞に付ける値と同じ</summary>
    static byte[] DictionaryJson(Dictionary<string, Reading> words)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var (id, r) in words)
            {
                w.WriteStartObject(id);
                w.WriteString("surface", r.Surface);
                w.WriteNumber("priority", 10);
                w.WriteNumber("context_id", 1348);
                w.WriteString("part_of_speech", "名詞");
                w.WriteString("part_of_speech_detail_1", "固有名詞");
                w.WriteString("part_of_speech_detail_2", "一般");
                foreach (var key in new[] { "part_of_speech_detail_3", "inflectional_type", "inflectional_form", "stem", "accent_associative_rule" })
                    w.WriteString(key, "*");
                w.WriteString("yomi", r.Pronunciation);
                w.WriteString("pronunciation", r.Pronunciation);
                w.WriteNumber("accent_type", r.Accent);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    /// <summary>ユーザー辞書に足りない読みを足す (読みの違う語は直す)。足した・直した語の数</summary>
    public async Task<int> SyncDictionary(IReadOnlyList<Reading>? readings = null)
    {
        var dict = await JsonOf(await Call("/user_dict", timeout: 10_000));
        // エンジンは表記を全角にして持つ。地名は全角なので、そのまま比べる
        var bySurface = new Dictionary<string, (string Id, string Pronunciation, double Accent)>();
        foreach (var p in dict.EnumerateObject())
        {
            var w = p.Value;
            bySurface[w.GetProperty("surface").GetString() ?? ""] = (p.Name, w.GetProperty("pronunciation").GetString() ?? "", w.GetProperty("accent_type").GetDouble());
        }
        // 1 語ずつ足すとエンジンがそのたびに辞書を組み直し、700 語で十数秒かかる。まとめて 1 回で入れる
        var words = new Dictionary<string, Reading>();
        foreach (var r in readings ?? Readings.All)
        {
            var has = bySurface.TryGetValue(r.Surface, out var have);
            if (has && have.Pronunciation == r.Pronunciation && have.Accent == r.Accent) continue;
            words[has ? have.Id : Guid.NewGuid().ToString()] = r;
        }
        if (words.Count == 0) return 0;
        using var content = new ByteArrayContent(DictionaryJson(words));
        content.Headers.ContentType = new("application/json");
        using var _ = await Call("/import_user_dict?override=true", HttpMethod.Post, content);
        return words.Count;
    }

    /// <summary>
    /// つながりを確かめる。つながり直したら、声の一覧と辞書を読み直し、決まった文を下ごしらえする。
    /// 前の確かめが終わっていなければ、それを待つ (重ねて走らせると、同じ語が辞書に二重に入る)
    /// </summary>
    public Task<bool> Check()
    {
        TaskCompletionSource<bool> done;
        lock (gate)
        {
            if (checking is { } c) return c;
            done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            checking = done.Task;
        }
        _ = Task.Run(async () =>
        {
            var ok = await CheckOnce();
            lock (gate) checking = null;
            done.SetResult(ok);
        });
        return done.Task;
    }

    async Task<bool> CheckOnce()
    {
        try
        {
            version = (await JsonOf(await Call("/version", timeout: 5_000))).ToString();
            var held = parts?.Held ?? 0;
            var was = available;
            var before = Speaker;
            await LoadVoices();
            var changed = await SyncDictionary();
            if (changed > 0) Clear();
            parts?.Confirm(held, changed == 0);
            available = true;
            var speaker = Speaker;
            if (shared) rev = SpeechParts.KeyOf(version, speaker);
            if (!was || changed > 0)
            {
                Console.WriteLine($"[voicevox] つながりました (選べる声 {VoiceList.Count}、辞書に足した語 {changed}、読む声 {speaker})");
                Warm(speaker);
            }
            // 声の一覧を読んで、選んである声が読めるようになった (または無くなった)
            if (speaker != before) VoiceChanged();
            else BuildParts(speaker);
            return true;
        }
        catch (Exception err)
        {
            if (available) Console.Error.WriteLine($"[voicevox] つながりません: {Fetching.Describe(err)}");
            available = false;
            // 辞書を入れたが返事だけ受けられなかったのかもしれない。辞書の無い間の音と区別できないので、合成中の音と預かった部品は持たない
            lock (gate) generation++;
            parts?.Confirm(0, false);
            return false;
        }
    }

    void Clear()
    {
        lock (gate)
        {
            generation++;
            cache.Clear();
            bytes = 0;
        }
    }

    /// <summary>つながりを定期に確かめる。止める関数を返す</summary>
    public Action Start()
    {
        var stop = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            if (!await Check())
                Console.Error.WriteLine($"[voicevox] {Url} につながりません。つながるまで、画面は端末の読み上げで読みます");
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(CheckMs));
            try
            {
                while (await timer.WaitForNextTickAsync(stop.Token)) _ = Check();
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
        return () =>
        {
            stop.Cancel();
            stop.Dispose();
        };
    }

    /// <summary>WAV の音の秒数 (data の大きさ ÷ fmt の 1 秒あたりのバイト数)。WAV として読めなければ null</summary>
    public static double? WavSeconds(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 12) return null;
        static string Tag(ReadOnlySpan<byte> b, int at) => Encoding.Latin1.GetString(b.Slice(at, 4));
        if (Tag(wav, 0) != "RIFF" || Tag(wav, 8) != "WAVE") return null;
        uint byteRate = 0;
        for (long at = 12; at + 8 <= wav.Length;)
        {
            var i = (int)at;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(wav[(i + 4)..]);
            if (Tag(wav, i) == "fmt " && i + 20 <= wav.Length) byteRate = BinaryPrimitives.ReadUInt32LittleEndian(wav[(i + 16)..]);
            if (Tag(wav, i) == "data") return byteRate > 0 ? Math.Min(size, wav.Length - i - 8) / (double)byteRate : null;
            at += 8 + (long)size + (size % 2);
        }
        return null;
    }

    /// <summary>
    /// 環境変数から作る。VOICEVOX_URL が空なら作らない (画面は端末の読み上げで読む)。選んである声は DB に持つ。
    /// 前の VOICEVOX_SPEAKER は読まない (声は画面で選ぶ)
    /// </summary>
    public static Voicevox? FromEnv(Settings settings, Database db, HttpClient http, WebAssets assets)
    {
        var url = settings.Env("VOICEVOX_URL") is { } raw ? ForeignJs.Trim(raw) : "";
        if (url.Length == 0) return null;
        // 前は端末ごとの声を「使われている声」としてファイルに覚えていた。もう読まないので消す
        try
        {
            File.Delete(Path.Combine(settings.DataDir, "voices.json"));
        }
        catch (Exception)
        {
            // 消せなくても読まないだけ
        }
        var parts = new SpeechParts(Path.Combine(settings.DataDir, "speech"), () => SpeechParts.CityNames(assets.Files.GetValueOrDefault("/areas/cities.json")?.FullPath));
        return new Voicevox(url, http, settings.Public ? null : new DbVoiceStore(db), parts: parts, shared: settings.Public);
    }
}

/// <summary>読み上げの VOICEVOX。VOICEVOX_URL が無ければ Voice は null</summary>
public sealed class Speech(Voicevox? voice)
{
    public Voicevox? Voice { get; } = voice;
    Action? stop;

    /// <summary>VOICEVOX につなぎ始める (受信を止めていても、「試しに鳴らす」で読み上げられるように)。起動したときに 1 回だけ</summary>
    public void Start()
    {
        if (Voice is null)
        {
            Console.WriteLine("[voicevox] VOICEVOX_URL が無いので、読み上げは端末の読み上げ (speechSynthesis) で読みます");
            return;
        }
        if (stop is not null) return;
        stop = Voice.Start();
    }

    public void Stop()
    {
        stop?.Invoke();
        stop = null;
    }
}
