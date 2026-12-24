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
public sealed class SpeechParts(string root, string version, Func<IEnumerable<string>> cities, Func<long>? free = null)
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
    /// <summary>作れなかった部品 (起動し直すまでやり直さない)</summary>
    readonly HashSet<string> failed = [];
    /// <summary>合成がエラーになった回数。3 回で諦める</summary>
    readonly Dictionary<string, int> errors = [];
    readonly HashSet<string> have = [];
    /// <summary>エンジン・読み・アクセント・作り方のどれかが変わったら変わる</summary>
    readonly string key = KeyOf(version);
    bool ready;
    bool full;
    bool broken;

    public static string KeyOf(string version)
    {
        var s = new StringBuilder();
        s.Append(CultureInfo.InvariantCulture, $"{Format}\n{version}\n{Accents.Source}\n");
        foreach (var r in Readings.All) s.Append(CultureInfo.InvariantCulture, $"{r.Surface}\t{r.Pronunciation}\t{r.Accent}\n");
        return Hash(s.ToString());
    }

    static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];

    string Dir => Path.Combine(root, key);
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

    /// <summary>つなぐ音の前と後ろの無音 (秒)。つなぐと、一度に作った文の間 (0.4 秒ほど) と同じになる</summary>
    internal const double Before = 0.05;
    internal const double Pause = 0.31;

    /// <summary>部品の前と後ろの無音 (秒)</summary>
    public static (double Before, double After) Edge(string part) => (Before, part.EndsWith('。') ? 0.1 : Pause);

    /// <summary>使い始める。もうある部品を数える。書けない・空きが足りないときは、直ったかを見る</summary>
    public void Open()
    {
        lock (gate)
        {
            try
            {
                if (!ready)
                {
                    foreach (var k in Kinds)
                    {
                        texts.TryAdd(k + "、", true);
                        texts.TryAdd(k + End, true);
                    }
                    foreach (var c in cities()) texts.TryAdd(Readout.Clean(c) + To, true);
                    Directory.CreateDirectory(Dir);
                    var files = Directory.EnumerateFiles(Dir, "*.wav").Select(Path.GetFileNameWithoutExtension).ToHashSet();
                    foreach (var t in texts.Keys)
                        if (files.Contains(Hash(t))) have.Add(t);
                    ready = true;
                }
                else if (broken)
                {
                    var test = Path.Combine(Dir, "test.tmp");
                    File.WriteAllBytes(test, [0]);
                    File.Delete(test);
                }
                broken = false;
                Room(0);
            }
            catch (Exception err)
            {
                Broken(err);
            }
        }
    }

    /// <summary>size バイトを書く空きがあるかを見る (gate の中で呼ぶ)。足りなければ、ほかの鍵の部品を消す</summary>
    bool Room(long size)
    {
        var was = full;
        if (free() - size < Reserve) RemoveOthers();
        full = free() - size < Reserve;
        if (full && !was) Console.Error.WriteLine("[voicevox] ディスクの空きが足りないので、部品を作るのを止めます。無い部品の文はその場で合成します");
        return !full;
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
                if (!ready) return;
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
            if (!ready || full || broken) return null;
            bool Missing(string t) => !have.Contains(t) && !failed.Contains(t);
            while (wanted.TryDequeue(out var w))
                if (Missing(w)) return w;
            return texts.Keys.FirstOrDefault(Missing);
        }
    }

    /// <summary>合成した部品を書く。そろったら、前の鍵の部品を消す</summary>
    public void Put(string text, byte[] wav)
    {
        lock (gate)
        {
            if (Sound(wav).Data.IsEmpty)
            {
                failed.Add(text);
                return;
            }
            try
            {
                if (!Room(wav.Length)) return;
                var path = PathOf(text);
                File.WriteAllBytes(path + ".tmp", wav);
                File.Move(path + ".tmp", path, true);
                have.Add(text);
                if (!texts.Keys.All(t => have.Contains(t) || failed.Contains(t))) return;
                Console.WriteLine($"[voicevox] 部品がそろいました ({have.Count} 個)");
                RemoveOthers();
            }
            catch (Exception err)
            {
                Broken(err);
            }
        }
    }

    /// <summary>合成がエラーになった。同じ部品が 3 回続けて止めたら飛ばし、後ろの部品へ進む</summary>
    public void Fail(string text)
    {
        lock (gate)
            if ((errors[text] = errors.GetValueOrDefault(text) + 1) >= 3) failed.Add(text);
    }

    /// <summary>いまの鍵のほかの部品を消す (名前が鍵の形のフォルダだけ)</summary>
    void RemoveOthers()
    {
        foreach (var d in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(d);
            if (name != key && name.Length == 16 && name.All(char.IsAsciiHexDigitLower)) Directory.Delete(d, true);
        }
    }

    /// <summary>部品をつないだ WAV。部品がそろっていなければ null</summary>
    public byte[]? Join(string text)
    {
        if (Split(text) is not { } parts) return null;
        string[] paths;
        lock (gate)
        {
            if (!parts.All(have.Contains)) return null;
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

    internal readonly ref struct Wav(ReadOnlySpan<byte> format, ReadOnlySpan<byte> data)
    {
        /// <summary>fmt の 16 バイト (PCM)</summary>
        public ReadOnlySpan<byte> Format { get; } = format;
        public ReadOnlySpan<byte> Data { get; } = data;
    }

    /// <summary>WAV の形と音。読めなければ空</summary>
    internal static Wav Sound(ReadOnlySpan<byte> wav)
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
