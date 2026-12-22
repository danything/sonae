using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sonae.Sources;

namespace Sonae;

/// <summary>
/// 「&lt;市町村&gt;には、&lt;種類&gt;が出ています。」の部品 (docs/design.md の 2.4 の「部品」)。前もって合成してディスクに置き、つないで 1 つの WAV にする。
/// 部品は「厚木市には、」「レベル3大雨警報、」「雷注意報が出ています。」。1 つでも無ければつながない (その場で合成する)。
/// 置き場は <c>&lt;データ&gt;/speech/&lt;鍵&gt;/</c>。無くなっても作り直せるので、バックアップは要らない。
/// 読めない・書けない・空きが足りないときは、部品を使わないだけにする
/// </summary>
public sealed class SpeechParts(string root, Func<IEnumerable<string>> cities, Func<long>? free = null)
{
    /// <summary>部品の作り方を変えたら 1 つ進める (作り直す)</summary>
    const int Format = 1;
    const string To = "には、";
    const string End = "が出ています。";
    /// <summary>部品を書いた後もディスクに残す空き。DB と同じボリュームのことがあるので多めに</summary>
    internal const long Reserve = 256L * 1024 * 1024;

    readonly Lock gate = new();
    readonly Func<long> free = free ?? (() => new DriveInfo(Path.GetFullPath(root)).AvailableFreeSpace);
    static readonly HashSet<string> Kinds = [.. BosaiWeather.KindNames.Values.Select(Readout.KindWords)];

    /// <summary>要る部品の全部 (種類を先に)。電文で初めて見た市町村等の名前は後から足す</summary>
    readonly OrderedDictionary<string, bool> texts = [];
    /// <summary>先に作る部品 (電文に出た市町村)</summary>
    readonly Queue<string> wanted = [];
    /// <summary>作れなかった部品 (鍵が変わるまでやり直さない)</summary>
    readonly HashSet<string> failed = [];
    /// <summary>合成がエラーになった回数。3 回で諦める</summary>
    readonly Dictionary<string, int> errors = [];
    readonly HashSet<string> have = [];
    /// <summary>合成したが、読みの辞書が入っていたことをまだ確かめていない部品</summary>
    readonly List<(string Text, byte[] Wav)> held = [];
    string? key;
    int speaker;
    bool full;
    bool broken;

    /// <summary>エンジンのバージョン・声・読み・アクセント・作り方のどれかが変わったら変わる</summary>
    public static string KeyOf(string version, int speaker)
    {
        var s = new StringBuilder();
        s.Append(CultureInfo.InvariantCulture, $"{Format}\n{version}\n{speaker}\n{Accents.Source}\n");
        foreach (var r in Readings.All) s.Append(CultureInfo.InvariantCulture, $"{r.Surface}\t{r.Pronunciation}\t{r.Accent}\n");
        return Hash(s.ToString());
    }

    static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];

    string Dir => Path.Combine(root, key!);
    string PathOf(string text) => Path.Combine(Dir, Hash(text) + ".wav");

    /// <summary>市町村等の名前 (cities.json の 1 列目)。同じ字で読みが違うものは、府県予報区の名前の付いた形にする</summary>
    public static IEnumerable<string> CityNames(string? path)
    {
        if (path is null || !File.Exists(path)) return [];
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        return
        [
            .. doc.RootElement.EnumerateObject().Select(c => c.Value[0].GetString() ?? "").Where(n => n.Length > 0 && !Readout.SameNames.Contains(n)),
            .. Readings.All.Select(r => r.Surface).Where(s => Readout.SameNames.Any(n => s.Length > n.Length && s.EndsWith(n, StringComparison.Ordinal))),
        ];
    }

    /// <summary>文を部品に分ける。部品で作れる形でなければ null</summary>
    public static List<string>? Split(string text)
    {
        if (!text.EndsWith(End, StringComparison.Ordinal)) return null;
        var at = text.IndexOf(To, StringComparison.Ordinal);
        if (at <= 0 || at + To.Length >= text.Length - End.Length) return null;
        var kinds = text[(at + To.Length)..^End.Length].Split('、');
        if (!kinds.All(Kinds.Contains)) return null;
        return [text[..(at + To.Length)], .. kinds[..^1].Select(k => k + "、"), kinds[^1] + End];
    }

    /// <summary>部品の前と後ろの無音 (秒)。つなぐと、一度に作った文の間 (0.4 秒ほど) と同じになる</summary>
    public static (double Before, double After) Edge(string part) => (0.05, part.EndsWith('。') ? 0.1 : 0.31);

    /// <summary>この鍵の部品を使う。もうある部品を数える</summary>
    public void Use(string version, int voice)
    {
        var next = KeyOf(version, voice);
        lock (gate)
        {
            if (next == key) return;
            held.Clear();
            failed.Clear();
            errors.Clear();
            have.Clear();
            wanted.Clear();
            var before = key;
            key = next;
            speaker = voice;
            try
            {
                if (texts.Count == 0)
                {
                    foreach (var k in Kinds)
                    {
                        texts.TryAdd(k + "、", true);
                        texts.TryAdd(k + End, true);
                    }
                    foreach (var c in cities()) texts.TryAdd(Readout.Clean(c) + To, true);
                }
                Directory.CreateDirectory(Dir);
                var files = Directory.EnumerateFiles(Dir, "*.wav").Select(Path.GetFileNameWithoutExtension).ToHashSet();
                foreach (var t in texts.Keys)
                    if (files.Contains(Hash(t))) have.Add(t);
                // 残すのは 1 つ前まで (声を何度も替えても増え続けない)
                if (before is not null) RemoveOthers(before);
                broken = false;
            }
            catch (Exception err)
            {
                Broken(err);
                key = null;
            }
        }
    }

    void Broken(Exception err)
    {
        if (!broken) Console.Error.WriteLine($"[voicevox] 部品を置けません。文はその場で合成します: {Fetching.Describe(err)}");
        broken = true;
    }

    /// <summary>電文に出た文の部品を先に作る</summary>
    public void Want(string text)
    {
        if (Split(text) is not { } parts) return;
        lock (gate)
            foreach (var p in parts)
            {
                if (key is null) return;
                // 市町村等の表に無い名前 (区分けの変わったものなど)。前に作ったものがあれば使う
                if (texts.TryAdd(p, true) && File.Exists(PathOf(p))) have.Add(p);
                if (!have.Contains(p) && !wanted.Contains(p)) wanted.Enqueue(p);
            }
    }

    /// <summary>次に作る部品。もう無ければ (空きが足りなければ) null</summary>
    public string? Next()
    {
        lock (gate)
        {
            if (key is null || full || broken) return null;
            bool Missing(string t) => !have.Contains(t) && !failed.Contains(t) && !held.Any(h => h.Text == t);
            while (wanted.TryDequeue(out var w))
                if (Missing(w)) return w;
            return texts.Keys.FirstOrDefault(Missing);
        }
    }

    /// <summary>合成した部品を預かる。書くのは、辞書が入っていたことを確かめてから (Confirm)</summary>
    public void Hold(int voice, string text, byte[] wav)
    {
        lock (gate)
        {
            if (key is null || voice != speaker) return;
            if (Sound(wav).Data.IsEmpty) failed.Add(text);
            else held.Add((text, wav));
        }
    }

    /// <summary>合成がエラーになった。同じ部品が 3 回続けて止めたら飛ばし、後ろの部品へ進む</summary>
    public void Fail(string text)
    {
        lock (gate)
            if ((errors[text] = errors.GetValueOrDefault(text) + 1) >= 3) failed.Add(text);
    }

    /// <summary>いま預かっている数。辞書を確かめる前に数え、Confirm に渡す</summary>
    public int Held
    {
        get
        {
            lock (gate) return held.Count;
        }
    }

    /// <summary>預かった部品のうち先の count 個を書く。エンジンが起動し直して辞書が消えていたら (ok が false)、読みが違うかもしれないので全部捨てる</summary>
    public void Confirm(int count, bool ok)
    {
        lock (gate)
        {
            if (key is null) return;
            if (!ok) held.Clear();
            var ready = held.Take(count).ToList();
            held.RemoveRange(0, ready.Count);
            try
            {
                // 書けるようになったかを見る (書けない間は部品を作らない)
                if (broken)
                {
                    var test = Path.Combine(Dir, "test.tmp");
                    File.WriteAllBytes(test, [0]);
                    File.Delete(test);
                }
                broken = false;
                var size = ready.Sum(p => (long)p.Wav.Length);
                var was = full;
                if (free() - size < Reserve) RemoveOthers();
                full = free() - size < Reserve;
                if (full)
                {
                    if (!was) Console.Error.WriteLine("[voicevox] ディスクの空きが足りないので、部品を作るのを止めます。無い部品の文はその場で合成します");
                    return;
                }
                foreach (var (text, wav) in ready)
                {
                    var path = PathOf(text);
                    File.WriteAllBytes(path + ".tmp", wav);
                    File.Move(path + ".tmp", path, true);
                    have.Add(text);
                }
                if (ready.Count > 0 && texts.Keys.All(t => have.Contains(t) || failed.Contains(t)))
                {
                    Console.WriteLine($"[voicevox] 部品がそろいました ({have.Count} 個)");
                    RemoveOthers();
                }
            }
            catch (Exception err)
            {
                Broken(err);
            }
        }
    }

    /// <summary>いまの鍵 (と keep) のほかの部品を消す (名前が鍵の形のフォルダだけ)</summary>
    void RemoveOthers(string? keep = null)
    {
        foreach (var d in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(d);
            if (name != key && name != keep && name.Length == 16 && name.All(char.IsAsciiHexDigitLower)) Directory.Delete(d, true);
        }
    }

    /// <summary>部品をつないだ WAV。部品がそろっていなければ null</summary>
    public byte[]? Join(int voice, string text)
    {
        if (Split(text) is not { } parts) return null;
        string[] paths;
        lock (gate)
        {
            if (key is null || voice != speaker || !parts.All(have.Contains)) return null;
            paths = [.. parts.Select(PathOf)];
        }
        var files = new byte[paths.Length][];
        for (var i = 0; i < paths.Length; i++)
        {
            try
            {
                files[i] = File.ReadAllBytes(paths[i]);
                if (!Sound(files[i]).Data.IsEmpty) continue;
            }
            catch (Exception err)
            {
                Console.Error.WriteLine($"[voicevox] 部品を読めませんでした: {Fetching.Describe(err)}");
            }
            // 壊れた・消えた部品は作り直す
            lock (gate) have.Remove(parts[i]);
            return null;
        }
        return Concat(files);
    }

    /// <summary>同じ形の WAV をつなぐ。形が違えば null</summary>
    internal static byte[]? Concat(IReadOnlyList<byte[]> wavs)
    {
        var format = Sound(wavs[0]).Format;
        var size = 0;
        foreach (var w in wavs)
        {
            var s = Sound(w);
            if (s.Data.IsEmpty || !s.Format.SequenceEqual(format)) return null;
            size += s.Data.Length;
        }
        var o = new byte[44 + size];
        "RIFF"u8.CopyTo(o);
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(4), 36 + size);
        "WAVEfmt "u8.CopyTo(o.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(16), 16);
        format.CopyTo(o.AsSpan(20));
        "data"u8.CopyTo(o.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(40), size);
        var at = 44;
        foreach (var w in wavs)
        {
            var d = Sound(w).Data;
            d.CopyTo(o.AsSpan(at));
            at += d.Length;
        }
        return o;
    }

    readonly ref struct Wav(ReadOnlySpan<byte> format, ReadOnlySpan<byte> data)
    {
        /// <summary>fmt の 16 バイト (PCM)</summary>
        public ReadOnlySpan<byte> Format { get; } = format;
        public ReadOnlySpan<byte> Data { get; } = data;
    }

    /// <summary>WAV の形と音。読めなければ空</summary>
    static Wav Sound(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 12 || !wav[..4].SequenceEqual("RIFF"u8) || !wav[8..12].SequenceEqual("WAVE"u8)) return default;
        ReadOnlySpan<byte> format = default;
        for (var at = 12; at + 8 <= wav.Length;)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(wav[(at + 4)..]);
            var body = wav[(at + 8)..];
            if (size > body.Length) return default;
            if (wav.Slice(at, 4).SequenceEqual("fmt "u8) && size >= 16) format = body[..16];
            if (wav.Slice(at, 4).SequenceEqual("data"u8)) return format.IsEmpty ? default : new Wav(format, body[..(int)size]);
            at += 8 + (int)size + (int)(size % 2);
        }
        return default;
    }
}
