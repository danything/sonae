using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sonae;

/// <summary>
/// J-SHIS のお知らせ (WordPress の RSS) を見て、新しいものが出たら中継の J-SHIS の画像を捨てる (docs/map.md の「J-SHIS」。
/// src/lib/server/jshis-news.ts と同じ)。J-SHIS は版を変えずに画像を差し替え、差し替えはお知らせに出す。メンテナンスの知らせのほかは、
/// どれが出ても捨てる。見るのは J-SHIS の図が読まれたときに、前に見てから 1 日たっていれば 1 回だけ (条件付きで取る)
/// </summary>
public sealed partial class JshisNews(HttpClient http, ILogger log, Func<IReadOnlyList<JshisNews.FeedItem>, Task> onNews, Func<long>? now = null)
{
    public const string Feed = "https://www.j-shis.bosai.go.jp/feed/";
    const long CheckEveryMs = 86_400_000;
    const long RetryMs = 3_600_000;
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    const int MaxFeedBytes = 1024 * 1024;

    public sealed record FeedItem(string Title, long At);

    readonly Func<long> clock = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    readonly Lock sync = new();
    long nextAt;
    bool running;
    string? etag;
    string? lastModified;
    long? newest;

    static string Unwrap(string s)
    {
        var m = CdataPattern().Match(s);
        return (m.Success ? m.Groups[1].Value : s).Trim();
    }

    /// <summary>RSS の item の題と出た時刻。読めない item は飛ばす</summary>
    public static List<FeedItem> ParseFeed(string xml)
    {
        var list = new List<FeedItem>();
        foreach (Match m in ItemPattern().Matches(xml))
        {
            var body = m.Groups[1].Value;
            var title = TitlePattern().Match(body);
            var date = DatePattern().Match(body);
            if (!title.Success || !date.Success) continue;
            // Date.parse と同じく曜日は見ない (合わなくても読む)。RFC 822 の時差 (+0900) は .NET が読める +09:00 に直す
            var text = OffsetPattern().Replace(WeekdayPattern().Replace(Unwrap(date.Groups[1].Value), ""), "$1:$2");
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) continue;
            list.Add(new FeedItem(Unwrap(title.Groups[1].Value), at.ToUnixTimeMilliseconds()));
        }
        return list;
    }

    /// <summary>J-SHIS の図が読まれたときに呼ぶ。前に見てから 1 日たっていれば、裏でお知らせを見る</summary>
    public void Poke()
    {
        lock (sync)
        {
            if (running || clock() < nextAt) return;
            running = true;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await CheckAsync();
            }
            catch (Exception e)
            {
                lock (sync) nextAt = clock() + RetryMs;
                log.LogWarning("[jshis-news] お知らせを読めませんでした ({Error})", e.Message);
            }
            finally
            {
                lock (sync) running = false;
            }
        });
    }

    /// <summary>お知らせを 1 回見る (試験から直接呼ぶ)</summary>
    public async Task CheckAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Feed);
        req.Headers.TryAddWithoutValidation("user-agent", Relay.UserAgent);
        if (etag is not null) req.Headers.TryAddWithoutValidation("if-none-match", etag);
        if (lastModified is not null) req.Headers.TryAddWithoutValidation("if-modified-since", lastModified);
        using var timeout = new CancellationTokenSource(Timeout);
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var status = (int)res.StatusCode;
        if (status is 301 or 302 or 303 or 307 or 308) throw new HttpRequestException("redirect");
        if (status == 304)
        {
            lock (sync) nextAt = clock() + CheckEveryMs;
            return;
        }
        if (status is < 200 or > 299) throw new HttpRequestException($"status {status}");
        var body = await Relay.ReadCapped(res, MaxFeedBytes, timeout.Token) ?? throw new InvalidOperationException("too large");
        var items = ParseFeed(Encoding.UTF8.GetString(body));
        if (items.Count == 0) throw new InvalidOperationException("no items");
        var top = items.Max(i => i.At);
        var before = newest;
        List<FeedItem> fresh = before is { } b ? [.. items.Where(i => i.At > b && !i.Title.Contains("メンテナンス", StringComparison.Ordinal))] : [];
        // 捨てられなかったら、見たことにしない (次に見たときに同じお知らせで捨て直す)
        if (fresh.Count > 0) await onNews(fresh);
        newest = Math.Max(top, before ?? top);
        etag = Header(res, "etag");
        lastModified = Header(res, "last-modified");
        lock (sync) nextAt = clock() + CheckEveryMs;
    }

    static string? Header(HttpResponseMessage res, string name) =>
        res.Headers.NonValidated.TryGetValues(name, out var v) || res.Content.Headers.NonValidated.TryGetValues(name, out v)
            ? string.Join(", ", v)
            : null;

    [GeneratedRegex(@"^\s*<!\[CDATA\[([\s\S]*?)\]\]>\s*\z")]
    private static partial Regex CdataPattern();

    [GeneratedRegex(@"([+-][0-9]{2})([0-9]{2})\z")]
    private static partial Regex OffsetPattern();

    [GeneratedRegex(@"^\s*[A-Za-z]+,\s*")]
    private static partial Regex WeekdayPattern();

    [GeneratedRegex(@"<item>([\s\S]*?)</item>")]
    private static partial Regex ItemPattern();

    [GeneratedRegex(@"<title>([\s\S]*?)</title>")]
    private static partial Regex TitlePattern();

    [GeneratedRegex(@"<pubDate>([\s\S]*?)</pubDate>")]
    private static partial Regex DatePattern();
}
