using System.Net;
using Microsoft.Extensions.Logging.Abstractions;

namespace Sonae.Tests;

/// <summary>J-SHIS のお知らせ (tests/jshis-news.test.ts の意図)</summary>
[TestClass]
public sealed class JshisNewsTests
{
    public TestContext TestContext { get; set; } = null!;

    static string Item(string title, string date) =>
        $"<item><title>{title}</title><link>https://example.test/</link><pubDate>{date}</pubDate><category><![CDATA[お知らせ]]></category></item>";

    static string Feed(params string[] items) => $"<?xml version=\"1.0\"?><rss><channel><title>J-SHIS</title>{string.Concat(items)}</channel></rss>";

    static readonly string A = Item("データを公開しました", "Thu, 30 Oct 2026 01:00:00 +0000");
    static readonly string B = Item("メンテナンスによるサービス一時停止のお知らせ", "Thu, 17 Dec 2026 08:48:50 +0000");
    static readonly string C = Item("<![CDATA[地図画像の差し替えについて]]>", "Fri, 25 Dec 2026 01:00:00 +0000");

    sealed class Handler(Queue<object> bodies) : HttpMessageHandler
    {
        public List<Dictionary<string, string>> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Calls) Calls.Add(request.Headers.NonValidated.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(", ", h.Value)));
            var b = bodies.Dequeue();
            if (b is int status) return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent([]) });
            var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent((string)b) };
            res.Headers.TryAddWithoutValidation("etag", "\"e1\"");
            return Task.FromResult(res);
        }
    }

    sealed class Setup
    {
        public long T = 1_000_000;
        public required Handler Handler;
        public required JshisNews News;
        public readonly List<List<string>> Seen = [];
        public Func<bool> Fail = () => false;
    }

    static Setup Make(params object[] bodies)
    {
        var handler = new Handler(new Queue<object>(bodies));
        Setup? s = null;
        s = new Setup
        {
            Handler = handler,
            News = new JshisNews(new HttpClient(handler), NullLogger.Instance, items =>
            {
                if (s!.Fail()) throw new InvalidOperationException("x");
                s.Seen.Add([.. items.Select(i => i.Title)]);
                return Task.CompletedTask;
            }, () => Interlocked.Read(ref s!.T)),
        };
        return s;
    }

    [TestMethod]
    public void RSSの題と出た時刻を読む()
    {
        var items = JshisNews.ParseFeed(Feed(A, C));
        Assert.HasCount(2, items);
        Assert.AreEqual(new JshisNews.FeedItem("データを公開しました", new DateTimeOffset(2026, 10, 30, 1, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()), items[0]);
        Assert.AreEqual(new JshisNews.FeedItem("地図画像の差し替えについて", new DateTimeOffset(2026, 12, 25, 1, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()), items[1]);
        // RSS の時差は +0900 の形でも読む
        Assert.AreEqual(new DateTimeOffset(2026, 12, 25, 1, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(),
            JshisNews.ParseFeed(Feed(Item("x", "Fri, 25 Dec 2026 10:00:00 +0900")))[0].At);
    }

    [TestMethod]
    public async Task 初めて見たときは捨てずその後に出たお知らせで捨てる()
    {
        var s = Make(Feed(B, A), 304, Feed(C, B, A));
        await s.News.CheckAsync();
        Assert.IsEmpty(s.Seen);
        await s.News.CheckAsync();
        Assert.AreEqual("\"e1\"", s.Handler.Calls[1]["if-none-match"]);
        Assert.IsEmpty(s.Seen);
        await s.News.CheckAsync();
        Assert.HasCount(1, s.Seen);
        Assert.AreSequenceEqual(new[] { "地図画像の差し替えについて" }, s.Seen[0]);
    }

    [TestMethod]
    public async Task メンテナンスの知らせだけなら捨てない()
    {
        var s = Make(Feed(A), Feed(B, A));
        await s.News.CheckAsync();
        await s.News.CheckAsync();
        Assert.IsEmpty(s.Seen);
    }

    [TestMethod]
    public async Task 見るのは1日に1回まで取れなければ1時間後に見直す()
    {
        var s = Make(500, Feed(A), Feed(A));
        async Task Poke()
        {
            s.News.Poke();
            await Task.Delay(100, TestContext.CancellationToken);
        }
        await Poke();
        await Poke();
        Assert.HasCount(1, s.Handler.Calls);
        Interlocked.Add(ref s.T, 3_600_000);
        await Poke();
        Assert.HasCount(2, s.Handler.Calls);
        Interlocked.Add(ref s.T, 3_600_000);
        await Poke();
        Assert.HasCount(2, s.Handler.Calls);
        Interlocked.Add(ref s.T, 86_400_000);
        await Poke();
        Assert.HasCount(3, s.Handler.Calls);
    }

    [TestMethod]
    public async Task 捨てられなかったら次に見たときに同じお知らせで捨て直す()
    {
        var fail = true;
        var s = Make(Feed(A), Feed(C, A), Feed(C, A));
        s.Fail = () => fail;
        await s.News.CheckAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(s.News.CheckAsync);
        fail = false;
        await s.News.CheckAsync();
        Assert.HasCount(1, s.Seen);
        Assert.AreSequenceEqual(new[] { "地図画像の差し替えについて" }, s.Seen[0]);
    }
}
