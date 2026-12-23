using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>読み上げの情報 (GET /api/speech)。Rev は公開モードだけで、エンジン・読み・アクセントのどれかが変わると変わる (覚えさせた音を取り直させる)</summary>
public sealed record SpeechInfo(bool Available, string? Rev = null)
{
    public void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteBoolean("available", Available);
        // 声を選べたころの画面を開いたままの端末のため (voices が無いと止まる)。声は剣崎雌雄だけ
        w.WriteNumber("voice", 21);
        w.WriteStartArray("voices");
        w.WriteStartObject();
        w.WriteNumber("id", 21);
        w.WriteString("name", "剣崎雌雄");
        w.WriteString("style", "ノーマル");
        w.WriteEndObject();
        w.WriteEndArray();
        if (Rev is not null) w.WriteString("rev", Rev);
        w.WriteEndObject();
    }
}

/// <summary>
/// VOICEVOX CORE (合成だけの子プロセス。SpeechChild) で読み上げの音を作る (docs/design.md の 2.4)。声は剣崎雌雄 (ノーマル) だけ。
/// 事象を受けたら原稿の変わる文を合成して持つ。決まった文は、起動したときに合成しておく。
/// 合成は 1 つずつ順に (緊急地震速報・津波・地震の文、ほかの事象の文、決まった文、部品の順)。
/// 合成できる文は、決まった文と、受けた事象の原稿の文だけ (勝手な文を読ませない)
/// </summary>
public sealed class Voicevox
{
    /// <summary>子プロセスが動いているかを確かめる間隔</summary>
    const int CheckMs = 60_000;
    /// <summary>一度に合成する長さ (字)。長い文ほどメモリが要り、増えたまま減らないので、これより長い文は区切る</summary>
    internal const int PieceMax = 80;
    /// <summary>合成してよい文 (受けた事象の原稿) を覚える数 (気象警報・注意報は 1 通で市町村等ごとの文を通すので多めに)</summary>
    const int AllowedTextsMax = 20_000;
    /// <summary>人が開いた事象の報を覚える数 (府県予報区は種別ごとに 1 つ)</summary>
    internal const int OpenedMax = 300;

    sealed record Job(string Text, Func<Task> Run);

    readonly ISpeechEngine engine;
    readonly Func<double> now;
    readonly long maxBytes;
    readonly Lock gate = new();
    volatile bool available;
    /// <summary>起こせなかったことを、もう知らせた</summary>
    bool told;

    readonly OrderedDictionary<string, byte[]> cache = [];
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
    readonly string? rev;
    bool working;
    /// <summary>値は、ほかの文より先に合成するか (緊急地震速報・津波・地震の文)</summary>
    readonly OrderedDictionary<string, bool> allowed = [];
    /// <summary>人が開いた事象の文 (報ごと)。別に持ち、古い事象を次々に開かれても、受けた事象の文 (allowed) を押し出さない</summary>
    readonly OrderedDictionary<string, HashSet<string>> opened = [];

    public Voicevox(ISpeechEngine engine, Func<double>? now = null, long maxBytes = 64L * 1024 * 1024, SpeechParts? parts = null, bool shared = false)
    {
        this.engine = engine;
        this.parts = parts;
        if (shared) rev = SpeechParts.KeyOf(engine.Version);
        this.now = now ?? (() => Time.NowMs());
        this.maxBytes = maxBytes;
        foreach (var t in Readout.FixedTexts) allowed.TryAdd(t, true);
    }

    public bool Available => available;

    /// <summary>画面に渡す情報</summary>
    public SpeechInfo Info() => new(available, rev);

    public bool IsAllowed(string text)
    {
        lock (gate) return allowed.ContainsKey(text) || opened.Values.Any(t => t.Contains(text));
    }

    public bool IsCached(string text)
    {
        lock (gate) return cache.ContainsKey(text);
    }

    /// <summary>合成を待っているか (試験が、列が空くまで待つ)</summary>
    internal bool Busy
    {
        get
        {
            lock (gate) return working || building || pending.Count > 0;
        }
    }

    static void Forget(Task t) => t.ContinueWith(x => _ = x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    /// <summary>受けた事象の原稿を合成しておく</summary>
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
        foreach (var p in texts)
            if (!Readout.IsFixed(p)) Forget(Audio(p));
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
    public Task<byte[]> Audio(string text, bool urgent = true)
    {
        // 部品がそろっていれば、合成を待たずにつないで返す
        if (parts?.Join(text) is { } joined) return Task.FromResult(joined);
        TaskCompletionSource<byte[]> done;
        lock (gate)
        {
            if (cache.Remove(text, out var hit))
            {
                // 新しく使ったものを後ろへ (古いものから捨てる)
                cache.Add(text, hit);
                return Task.FromResult(hit);
            }
            if (pending.TryGetValue(text, out var running))
            {
                if (urgent) Promote(text);
                return running;
            }
            done = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var job = new Job(text, async () =>
            {
                try
                {
                    var wav = await Synthesize(text);
                    lock (gate)
                    {
                        Store(text, wav);
                        pending.Remove(text);
                    }
                    done.SetResult(wav);
                }
                catch (Exception err)
                {
                    lock (gate) pending.Remove(text);
                    done.SetException(err);
                }
            });
            if (urgent) Queue(job);
            else background.Add(job);
            pending[text] = done.Task;
        }
        Pump();
        return done.Task;
    }

    void Promote(string text)
    {
        var i = background.FindIndex(j => j.Text == text);
        if (i < 0) return;
        var job = background[i];
        background.RemoveAt(i);
        Queue(job);
    }

    /// <summary>急ぐ列に足す (gate の中で呼ぶ)。緊急地震速報・津波・地震の文は、ほかの文の前に入れる</summary>
    void Queue(Job job)
    {
        bool First(Job j) => allowed.GetValueOrDefault(j.Text);
        var at = First(job) ? urgent.FindIndex(j => !First(j)) : -1;
        urgent.Insert(at < 0 ? urgent.Count : at, job);
    }

    /// <summary>部品を作った後に休む時間。合成にかかった時間の 3 倍 (合成しているのは長くて 4 分の 1)</summary>
    internal Func<TimeSpan, TimeSpan> PartRest { get; init; } = took => took * 3 < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : took * 3;

    /// <summary>足りない部品を、1 つずつ間を空けて作る。もう作っていれば何もしない</summary>
    void BuildParts()
    {
        if (parts is null) return;
        parts.Open();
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
                // 次に子プロセスを確かめたとき (1 分ごと) に続きから作る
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
                    var started = Stopwatch.GetTimestamp();
                    var (before, after) = SpeechParts.Edge(text);
                    parts!.Put(text, await engine.Synthesize(text, before, after));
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
                bool idle;
                lock (gate) idle = urgent.Count == 0 && background.Count == 0;
                // 手が空いたので、増えたメモリを返す (起こし直しは 1 秒ほど)
                if (idle && engine.Heavy)
                {
                    try
                    {
                        await engine.Restart();
                    }
                    catch (Exception err)
                    {
                        // 次の合成か、次の確かめで起こす
                        Console.Error.WriteLine($"[voicevox] 合成の子プロセスを起こし直せませんでした: {Fetching.Describe(err)}");
                    }
                }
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

    /// <summary>持つ (gate の中で呼ぶ)。決まった文は捨てない</summary>
    void Store(string text, byte[] wav)
    {
        cache[text] = wav;
        bytes += wav.Length;
        foreach (var k in cache.Keys.ToArray())
        {
            if (bytes <= maxBytes) break;
            if (k == text || Readout.IsFixed(k)) continue;
            bytes -= cache[k].Length;
            cache.Remove(k);
        }
    }

    /// <summary>文を、一度に合成する長さに区切る。句点で切り、まだ長ければ読点で切る</summary>
    internal static List<string> Pieces(string text)
    {
        var pieces = new List<string>();
        while (text.Length > PieceMax)
        {
            var at = text.LastIndexOf('。', PieceMax - 1);
            if (at < 0) at = text.LastIndexOf('、', PieceMax - 1);
            // 読点の無い長い文は、次の区切りまで
            if (at < 0) at = text.AsSpan().IndexOfAny('。', '、');
            if (at < 0 || at == text.Length - 1) break;
            pieces.Add(text[..(at + 1)]);
            text = text[(at + 1)..];
        }
        pieces.Add(text);
        return pieces;
    }

    /// <summary>
    /// 合成する。長い文は区切ってつなぐ (間は部品のつなぎと同じ)。かかった秒数と音の秒数を 1 行で出す
    /// (話している間に次の文が間に合うかを見るため。文の中身は出さず、字数だけ)
    /// </summary>
    async Task<byte[]> Synthesize(string text)
    {
        var started = Stopwatch.GetTimestamp();
        var pieces = Pieces(text);
        var wavs = new List<byte[]>(pieces.Count);
        foreach (var (i, piece) in pieces.Index())
            wavs.Add(await engine.Synthesize(piece, i == 0 ? 0.1 : SpeechParts.Before, i == pieces.Count - 1 ? 0.1 : SpeechParts.Pause));
        var wav = wavs is [var whole] ? whole : SpeechParts.Concat(wavs) ?? throw new InvalidDataException("区切った音をつなげません");
        var took = Stopwatch.GetElapsedTime(started).TotalSeconds;
        var sound = WavSeconds(wav);
        Console.WriteLine($"[voicevox] 合成 {(Readout.IsFixed(text) ? "決まった文" : "事象の文")} {text.Length} 字: " +
            $"{ForeignJs.ToFixed(took, 2)} 秒 / 音 {(sound is { } s ? ForeignJs.ToFixed(s, 2) : "?")} 秒");
        return wav;
    }

    /// <summary>子プロセスを確かめ、動いていなければ起こす。使えるようになったら決まった文を合成しておく</summary>
    public async Task<bool> Check()
    {
        try
        {
            await engine.Start();
        }
        catch (Exception err)
        {
            if (!told) Console.Error.WriteLine($"[voicevox] 使えません。使えるようになるまで、画面は端末の読み上げで読みます: {Fetching.Describe(err)}");
            told = true;
            available = false;
            return false;
        }
        if (!available)
        {
            available = true;
            told = false;
            Console.WriteLine("[voicevox] 使えます");
            foreach (var t in Readout.FixedTexts) Forget(Audio(t, false));
        }
        BuildParts();
        return true;
    }

    /// <summary>子プロセスを起こし、定期に確かめる。止める関数を返す</summary>
    public Action Start()
    {
        var stop = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(CheckMs));
            try
            {
                do await Check();
                while (await timer.WaitForNextTickAsync(stop.Token));
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
        return () =>
        {
            stop.Cancel();
            stop.Dispose();
            engine.Stop();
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

    /// <summary>この機械に CORE が入っていれば作る (手元の開発などで無ければ、画面は端末の読み上げで読む)</summary>
    public static Voicevox? Find(Settings settings, WebAssets assets) => SpeechChild.Find() is { } engine
        ? new(engine, parts: new(Path.Combine(settings.DataDir, "speech"), engine.Version, () => SpeechParts.CityNames(assets.Files.GetValueOrDefault("/areas/cities.json")?.FullPath)), shared: settings.Public)
        : null;
}

/// <summary>読み上げの VOICEVOX。CORE が無ければ Voice は null</summary>
public sealed class Speech(Voicevox? voice)
{
    public Voicevox? Voice { get; } = voice;
    Action? stop;

    /// <summary>子プロセスを起こす (受信を止めていても、「試しに鳴らす」で読み上げられるように)。起動したときに 1 回だけ</summary>
    public void Start()
    {
        if (Voice is null)
        {
            Console.WriteLine($"[voicevox] {Path.GetFullPath(SpeechCore.Dir)} が無いので、読み上げは端末の読み上げ (speechSynthesis) で読みます");
            return;
        }
        stop ??= Voice.Start();
    }

    public void Stop()
    {
        stop?.Invoke();
        stop = null;
    }
}
