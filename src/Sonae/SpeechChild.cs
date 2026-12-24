using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Sonae;

/// <summary>1 つの文を音にするもの。本物は子プロセス (SpeechChild)、試験は代わり</summary>
public interface ISpeechEngine
{
    /// <summary>声が変わるもののバージョン。変わったら部品を作り直す</summary>
    string Version { get; }
    /// <summary>動いていなければ起こす。起こせなければ投げる</summary>
    Task Start();
    /// <summary>before・after は前と後ろの無音 (秒)</summary>
    Task<byte[]> Synthesize(string text, double before, double after);
    /// <summary>メモリが増えた。手の空いたときに Restart する</summary>
    bool Heavy { get; }
    Task Restart();
    void Stop();
}

/// <summary>
/// 合成だけの子プロセス (`sonae --speech &lt;スレッドの数&gt;`)。CORE が落ちても、情報の受信と配信は止まらない。
/// 標準入力に 1 文ずつ [長さ int32][前の無音 f64][後ろの無音 f64][文] を書き、標準出力から [0 か 1][長さ int32][WAV か誤りの説明] を読む
/// (数はリトルエンディアン)。用意ができたら、子がまず空の返事を 1 つ書く。標準入力を閉じると子は終わる
/// </summary>
public sealed class SpeechChild : ISpeechEngine
{
    /// <summary>起こすのと、1 回の合成を待つ上限</summary>
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
    /// <summary>子のメモリがこれを超えたら、手の空いたときに起こし直す。CORE は長い文を合成すると増えたまま減らない</summary>
    const long HeavyBytes = 512L * 1024 * 1024;
    /// <summary>これを超えたら、手が空くのを待たずに次の合成の前に起こし直す (chart のメモリの上限に届かせない)</summary>
    const long MaxBytes = 1024L * 1024 * 1024;

    /// <summary>子が返した誤り。子は動いている</summary>
    sealed class Refused(string message) : Exception(message);

    readonly SemaphoreSlim one = new(1);
    readonly Func<ProcessStartInfo> command;
    Process? child;
    volatile bool stopped;

    public string Version { get; }

    public SpeechChild(string version, Func<ProcessStartInfo>? command = null)
    {
        Version = version;
        this.command = command ?? (() => new(Environment.ProcessPath!, ["--speech", Threads.ToString(CultureInfo.InvariantCulture)]));
    }

    /// <summary>この機械に CORE が入っていれば作る</summary>
    public static SpeechChild? Find()
    {
        var version = Path.Combine(SpeechCore.Dir, "version.txt");
        return File.Exists(version) ? new(File.ReadAllText(version)) : null;
    }

    /// <summary>合成のスレッドの数。CPU の半分、多くて 6 (それより増やしても速くならず、受信が待たされる)</summary>
    static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

    public bool Heavy => child is { } c && Bytes(c) > HeavyBytes;

    /// <summary>使っているメモリ。終わっていれば 0</summary>
    static long Bytes(Process c)
    {
        try
        {
            c.Refresh();
            return c.WorkingSet64;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    public Task Start() => Alone(async () =>
    {
        await Running();
        return true;
    });

    public Task Restart() => Alone(async () =>
    {
        End();
        await Running();
        return true;
    });

    public Task<byte[]> Synthesize(string text, double before, double after) => Alone(async () =>
    {
        for (var retried = false; ; retried = true)
        {
            if (child is { } old && Bytes(old) > MaxBytes) End();
            var c = await Running();
            try
            {
                return await Ask(c, Request(text, before, after));
            }
            // 子が落ちた。1 度だけ起こし直してやり直す
            catch (IOException) when (!retried)
            {
                Console.Error.WriteLine($"[voicevox] 合成の子プロセスが終わりました (終了コード {(c.WaitForExit(1000) ? c.ExitCode : "?")})。起こし直します");
                End();
            }
        }
    });

    async Task<T> Alone<T>(Func<Task<T>> run)
    {
        await one.WaitAsync();
        try
        {
            return await run();
        }
        catch (Exception err) when (err is not Refused)
        {
            End();
            throw;
        }
        finally
        {
            one.Release();
        }
    }

    async Task<Process> Running()
    {
        ObjectDisposedException.ThrowIf(stopped, this);
        if (child is { HasExited: false } running) return running;
        End();
        var start = command();
        start.RedirectStandardInput = start.RedirectStandardOutput = start.CreateNoWindow = true;
        // nosemgrep: csharp_injection_rule-CommandInjection -- 動かすのは自分の実行ファイルだけ。シェルを通さず、引数は決まった文字とスレッドの数
        child = Process.Start(start)!;
        try
        {
            await Ask(child, []);
        }
        catch (Refused)
        {
            // CORE を読み込めなかった子は、断ってすぐ終わる
            End();
            throw;
        }
        return child;
    }

    /// <summary>書いて、返事を待つ</summary>
    static Task<byte[]> Ask(Process c, byte[] request) => Task.Run(async () =>
    {
        await c.StandardInput.BaseStream.WriteAsync(request);
        await c.StandardInput.BaseStream.FlushAsync();
        var output = c.StandardOutput.BaseStream;
        var head = new byte[5];
        await output.ReadExactlyAsync(head);
        var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(1))];
        await output.ReadExactlyAsync(body);
        return head[0] == 0 ? body : throw new Refused(Encoding.UTF8.GetString(body));
    }).WaitAsync(Limit);

    void End()
    {
        if (child is not { } c) return;
        child = null;
        try
        {
            c.Kill();
        }
        catch (InvalidOperationException)
        {
            // もう終わっている
        }
        c.Dispose();
    }

    public void Stop()
    {
        stopped = true;
        End();
    }

    static byte[] Request(string text, double before, double after)
    {
        var body = Encoding.UTF8.GetBytes(text);
        var all = new byte[20 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(all, body.Length);
        BinaryPrimitives.WriteDoubleLittleEndian(all.AsSpan(4), before);
        BinaryPrimitives.WriteDoubleLittleEndian(all.AsSpan(12), after);
        body.CopyTo(all, 20);
        return all;
    }

    /// <summary>子の側 (`sonae --speech &lt;スレッドの数&gt;`)</summary>
    public static void Run(int threads)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        void Answer(byte status, ReadOnlySpan<byte> body)
        {
            Span<byte> head = stackalloc byte[5];
            head[0] = status;
            BinaryPrimitives.WriteInt32LittleEndian(head[1..], body.Length);
            output.Write(head);
            output.Write(body);
            output.Flush();
        }
        SpeechCore core;
        try
        {
            core = new(threads);
        }
        catch (Exception err)
        {
            Answer(1, Encoding.UTF8.GetBytes(err.Message));
            return;
        }
        Answer(0, []);
        var request = new byte[20];
        while (input.ReadAtLeast(request, request.Length, throwOnEndOfStream: false) == request.Length)
        {
            var text = new byte[BinaryPrimitives.ReadInt32LittleEndian(request)];
            input.ReadExactly(text);
            try
            {
                Answer(0, core.Synthesize(Encoding.UTF8.GetString(text), BinaryPrimitives.ReadDoubleLittleEndian(request.AsSpan(4)), BinaryPrimitives.ReadDoubleLittleEndian(request.AsSpan(12))));
            }
            catch (InvalidOperationException err)
            {
                Answer(1, Encoding.UTF8.GetBytes(err.Message));
            }
        }
    }
}
