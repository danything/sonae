using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Sonae.Model;

namespace Sonae.Tests;

/// <summary>SSE の流し方 (tests/sse.test.ts の意図)</summary>
[TestClass]
public sealed class SseTests
{
    public TestContext TestContext { get; set; } = null!;

    static SonaeEvent Ev(long seq) => new(seq, "advisory", $"{{\"id\":\"a{seq}\"}}");

    /// <summary>書いたものを、書いている途中でも読める本文</summary>
    sealed class Sink : MemoryStream
    {
        readonly Lock gate = new();

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (gate) base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            lock (gate) base.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public string Text
        {
            get
            {
                lock (gate) return Encoding.UTF8.GetString(ToArray());
            }
        }
    }

    sealed class Run(DefaultHttpContext http, Sink body, CancellationTokenSource abort, Task task)
    {
        public HttpResponse Response => http.Response;
        public string Text => body.Text;
        public CancellationTokenSource Abort => abort;
        public Task Task => task;

        /// <summary>needle が出るまで待ち、出た所までの本文を返す</summary>
        public async Task<string> Until(string needle, int from = 0)
        {
            for (var i = 0; i < 200; i++)
            {
                var t = Text;
                var at = t.IndexOf(needle, from, StringComparison.Ordinal);
                if (at >= 0) return t[from..(at + needle.Length)];
                await Task.Delay(10);
            }
            Assert.Fail($"{needle} が来ません: {Text}");
            return "";
        }

        public async Task Close()
        {
            await abort.CancelAsync();
            await task;
        }
    }

    static Run Start(SseOptions o, bool abortFirst = false)
    {
        var http = new DefaultHttpContext();
        var body = new Sink();
        http.Response.Body = body;
        var abort = new CancellationTokenSource();
        if (abortFirst) abort.Cancel();
        http.RequestAborted = abort.Token;
        return new Run(http, body, abort, Sse.Stream(http, o, NullLogger.Instance));
    }

    static int Count(string s, string needle)
    {
        var n = 0;
        for (var i = s.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = s.IndexOf(needle, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }

    [TestMethod]
    public async Task 埋め直しから生の配信に移り番号で重複を除きpingと状況を送る()
    {
        var broker = new Broker();
        var run = Start(new SseOptions
        {
            Backlog = _ => [Ev(2), Ev(3)],
            LatestSeq = () => 3,
            Subscribe = broker.Subscribe,
            Status = () => Sse.Frame("[]", "status"),
            Ping = TimeSpan.FromMilliseconds(20),
        });
        var first = await run.Until("event: status");
        Assert.StartsWith("text/event-stream", run.Response.ContentType ?? "");
        Assert.AreEqual("no-cache, no-transform", run.Response.Headers.CacheControl.ToString());
        Assert.AreEqual("no", run.Response.Headers["x-accel-buffering"].ToString());
        Assert.Contains("retry: 5000", first);
        Assert.Contains("id: 2\nevent: advisory\ndata: {\"id\":\"a2\"}\n\n", first);
        Assert.Contains("id: 3\n", first);

        broker.Publish(Ev(3)); // 埋め直しで送ったもの
        broker.Publish(Ev(4));
        var later = await run.Until(": ping", first.Length);
        await run.Until("id: 4\n");
        Assert.DoesNotContain("id: 3\n", later);
        Assert.AreEqual(1, Count(run.Text, "id: 3\n"));

        await run.Close();
        Assert.AreEqual(0, broker.Size);
    }

    [TestMethod]
    public async Task 状況が作れなくてもpingは続ける()
    {
        var calls = 0;
        var run = Start(new SseOptions
        {
            Backlog = _ => [],
            LatestSeq = () => 0,
            Subscribe = new Broker().Subscribe,
            Status = () => ++calls == 1 ? Sse.Frame("[]", "status") : throw new InvalidOperationException("壊れた"),
            Ping = TimeSpan.FromMilliseconds(5),
        });
        var first = await run.Until("event: status");
        await run.Until(": ping", first.Length);
        var second = run.Text.Length;
        await run.Until(": ping", second);
        await run.Close();
    }

    [TestMethod]
    public async Task 埋め直しで例外が出たら購読を残さずに閉じる()
    {
        var broker = new Broker();
        var run = Start(new SseOptions
        {
            LatestSeq = () => 0,
            Backlog = _ => throw new InvalidOperationException("DB が読めない"),
            Subscribe = broker.Subscribe,
        });
        // 自分で閉じる (切られるのを待たない)
        await run.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        Assert.Contains("retry: 5000", run.Text);
        Assert.AreEqual(0, broker.Size);
    }

    [TestMethod]
    public async Task 始める前に切れていたら購読もpingのタイマーも残さずに閉じる()
    {
        var broker = new Broker();
        var pings = 0;
        var run = Start(new SseOptions
        {
            LatestSeq = () => 0,
            Backlog = _ => [],
            Subscribe = broker.Subscribe,
            Status = () =>
            {
                Interlocked.Increment(ref pings);
                return "";
            },
            Ping = TimeSpan.FromMilliseconds(5),
        }, abortFirst: true);
        await run.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        Assert.AreEqual("", run.Text);
        Assert.AreEqual(0, broker.Size);
        await Task.Delay(30, TestContext.CancellationToken);
        Assert.AreEqual(0, pings);
    }

    [TestMethod]
    public async Task 最初の状況を送る間に切れたらpingのタイマーを始めない()
    {
        var broker = new Broker();
        var statuses = 0;
        var abort = new CancellationTokenSource();
        var http = new DefaultHttpContext { RequestAborted = abort.Token };
        http.Response.Body = new Sink();
        var task = Sse.Stream(http, new SseOptions
        {
            LatestSeq = () => 0,
            Backlog = _ => [],
            Subscribe = broker.Subscribe,
            Status = () =>
            {
                Interlocked.Increment(ref statuses);
                abort.Cancel();
                return "";
            },
            Ping = TimeSpan.FromMilliseconds(5),
        }, NullLogger.Instance);
        await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        await Task.Delay(30, TestContext.CancellationToken);
        Assert.AreEqual(0, broker.Size);
        Assert.AreEqual(1, statuses);
    }

    [TestMethod]
    public async Task 埋め直しが上限を超えたら送らずにresyncを送りいまの最後から生の配信に移る()
    {
        var broker = new Broker();
        var asked = 0;
        var run = Start(new SseOptions
        {
            Backlog = limit =>
            {
                asked = limit;
                return [.. new[] { Ev(2), Ev(3), Ev(4), Ev(5) }.Take(limit)];
            },
            LatestSeq = () => 5,
            BacklogLimit = 3,
            Subscribe = broker.Subscribe,
            Ping = TimeSpan.FromMilliseconds(20),
        });
        var first = await run.Until("event: resync");
        // 超えたと分かるよう、上限より 1 件多く尋ねる
        Assert.AreEqual(4, asked);
        await run.Until("data: {\"after\":5}\n\n");
        Assert.Contains("id: 5\nevent: resync\ndata: {\"after\":5}\n\n", run.Text);
        Assert.DoesNotContain("event: advisory", first);

        broker.Publish(Ev(5)); // resync の番号までは送らない
        broker.Publish(Ev(6));
        await run.Until("id: 6\n");
        await run.Until(": ping", run.Text.IndexOf("id: 6\n", StringComparison.Ordinal));
        Assert.AreEqual(1, Count(run.Text, "id: 5\n"));
        await run.Close();
    }

    [TestMethod]
    public async Task 上限ちょうどならresyncは送らずに全部埋め直す()
    {
        var run = Start(new SseOptions
        {
            Backlog = limit => [.. new[] { Ev(2), Ev(3), Ev(4) }.Take(limit)],
            LatestSeq = () => 4,
            BacklogLimit = 3,
            Subscribe = _ => () => { },
            Ping = TimeSpan.FromMilliseconds(20),
        });
        var text = await run.Until(": ping");
        Assert.DoesNotContain("resync", text);
        Assert.Contains("id: 4\n", text);
        await run.Close();
    }

    [TestMethod]
    public async Task イベントのほかの配信をつないだときと替わったときに送り閉じたらやめる()
    {
        var listeners = new List<Action<int>>();
        var gate = new Lock();
        static string Frame(int id) => Sse.Frame($"{{\"voice\":{id}}}", "voice");
        var run = Start(new SseOptions
        {
            Backlog = _ => [],
            LatestSeq = () => 0,
            Subscribe = _ => () => { },
            Notices = send =>
            {
                send(Frame(21));
                void Fn(int id) => send(Frame(id));
                lock (gate) listeners.Add(Fn);
                return () =>
                {
                    lock (gate) listeners.Remove(Fn);
                };
            },
        });
        Assert.Contains("event: voice\ndata: {\"voice\":21}\n\n", await run.Until("event: voice\ndata: {\"voice\":21}\n\n"));
        Action<int>[] now;
        lock (gate) now = [.. listeners];
        foreach (var fn in now) fn(52);
        await run.Until("data: {\"voice\":52}");
        await run.Close();
        lock (gate) Assert.IsEmpty(listeners);
    }
}
