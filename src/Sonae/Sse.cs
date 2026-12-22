using System.Text;
using System.Threading.Channels;
using Sonae.Model;

namespace Sonae;

/// <summary>SSE の流し方 (docs/design.md の 2.3)</summary>
public sealed class SseOptions
{
    /// <summary>埋め直し。上限を超えたと分かるよう、limit より 1 件多く返してよい</summary>
    public required Func<int, List<SonaeEvent>> Backlog { get; init; }
    /// <summary>いまの最後の番号 (resync の id: にして、張り直しをそこから始める)</summary>
    public required Func<long> LatestSeq { get; init; }
    public int BacklogLimit { get; init; } = Sse.BacklogLimit;
    public required Func<Action<SonaeEvent>, Action> Subscribe { get; init; }
    /// <summary>定期に送る状況 (ping と一緒に)</summary>
    public Func<string>? Status { get; init; }
    /// <summary>イベントのほかに送るもの (番号は付けない。埋め直しもしない)。生の配信に移ったときに呼ぶ。やめる関数を返す</summary>
    public Func<Action<string>, Action>? Notices { get; init; }
    public TimeSpan Ping { get; init; } = Sse.Ping;
}

public static class Sse
{
    /// <summary>Cloudflare のプロキシの 100 秒の無通信の切断より十分短く</summary>
    public static readonly TimeSpan Ping = TimeSpan.FromSeconds(30);
    /// <summary>
    /// 埋め直しで送る上限。超えるときは埋め直しを送らずに resync を送り、ブラウザに一覧を取り直させる
    /// (長く切れていたとき。途中までの埋め直しでは、抜けたものに気づけない)
    /// </summary>
    public const int BacklogLimit = 500;

    /// <summary>SSE の 1 件。data は JSON の 1 行 (JSON の中に改行は入らない)</summary>
    public static string Frame(string json, string? @event = null, long? id = null)
    {
        var sb = new StringBuilder();
        if (id is { } n) sb.Append("id: ").Append(n).Append('\n');
        if (!string.IsNullOrEmpty(@event)) sb.Append("event: ").Append(@event).Append('\n');
        return sb.Append("data: ").Append(json).Append("\n\n").ToString();
    }

    /// <summary>つなぐ数の上限を超えた (公開モード)。画面に混んでいると伝えて閉じる (503 だと EventSource には理由が分からない)</summary>
    public static Task Full(HttpContext http)
    {
        http.Response.ContentType = "text/event-stream; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store, no-transform";
        return http.Response.WriteAsync("retry: 60000\n\n" + Frame("{}", "full"), http.RequestAborted);
    }

    static string EventFrame(SonaeEvent e) => Frame(e.Data, e.Type, e.Seq);

    /// <summary>
    /// 埋め直し → 生の配信。埋め直しの間に来たものを取りこぼさないよう、先に購読してから埋め直しを送り、
    /// 番号で重複を除く。埋め直しが上限を超えるときは event: resync を送る
    /// </summary>
    public static async Task Stream(HttpContext http, SseOptions o, ILogger log)
    {
        var res = http.Response;
        res.ContentType = "text/event-stream; charset=utf-8";
        // no-transform: 途中で圧縮させない (圧縮すると溜めてから届く)
        res.Headers.CacheControl = "no-cache, no-transform";
        // 途中のプロキシに溜めさせない
        res.Headers["x-accel-buffering"] = "no";
        res.Headers.Connection = "keep-alive";
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();

        var stop = http.RequestAborted;
        // 始める前に切れていたら、購読もタイマーも始めずに閉じる
        if (stop.IsCancellationRequested) return;
        var outbox = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        void Send(string s) => outbox.Writer.TryWrite(s);

        var sync = new Lock();
        long last = 0;
        var live = false;
        var queued = new List<SonaeEvent>();
        void Deliver(SonaeEvent e)
        {
            if (e.Seq <= last) return;
            last = e.Seq;
            Send(EventFrame(e));
        }

        Action unsubscribe = () => { };
        Action unnotice = () => { };
        PeriodicTimer? timer = null;
        try
        {
            unsubscribe = o.Subscribe(e =>
            {
                lock (sync)
                {
                    if (live) Deliver(e);
                    else queued.Add(e);
                }
            });
            try
            {
                // 張り直しの間隔の目安 (ミリ秒)。EventSource の既定 (3 秒ほど) より少し長めに
                Send("retry: 5000\n\n");
                var backlog = o.Backlog(o.BacklogLimit + 1);
                lock (sync)
                {
                    if (backlog.Count > o.BacklogLimit)
                    {
                        // 多すぎる。埋め直しは送らず、いまの最後から生の配信に移る。ブラウザは一覧を取り直す
                        last = o.LatestSeq();
                        Send(Frame($"{{\"after\":{last}}}", "resync", last));
                    }
                    else
                    {
                        foreach (var e in backlog) Deliver(e);
                    }
                    foreach (var e in queued) Deliver(e);
                    queued.Clear();
                    live = true;
                }
            }
            catch (Exception err)
            {
                log.LogWarning("[sse] 埋め直しに失敗しました: {Error}", err.Message);
                // ここまでに積んだもの (retry) は送ってから閉じる
                unsubscribe();
                unsubscribe = () => { };
                outbox.Writer.TryComplete();
            }
            if (live)
            {
                if (o.Status is { } status) Send(status());
                // 最初の状況を送る間に切れていたら、ほかの配信も ping のタイマーも始めない
                if (o.Notices is { } notices && !stop.IsCancellationRequested) unnotice = notices(Send);
                if (!stop.IsCancellationRequested)
                {
                    timer = new PeriodicTimer(o.Ping);
                    var ticks = timer;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            while (await ticks.WaitForNextTickAsync(stop))
                            {
                                Send(": ping\n\n");
                                // 状況が作れなくても ping は続ける
                                try
                                {
                                    if (o.Status is { } s) Send(s());
                                }
                                catch (Exception err)
                                {
                                    log.LogWarning("[sse] 状況を送れませんでした: {Error}", err.Message);
                                }
                            }
                        }
                        catch (OperationCanceledException) { }
                    }, CancellationToken.None);
                }
            }

            await res.StartAsync(stop);
            var reader = outbox.Reader;
            while (await reader.WaitToReadAsync(stop))
            {
                while (reader.TryRead(out var frame)) await res.WriteAsync(frame, stop);
                await res.Body.FlushAsync(stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // 閉じられた
        }
        catch (IOException)
        {
            // 書けなかった (相手が切った)
        }
        finally
        {
            timer?.Dispose();
            outbox.Writer.TryComplete();
            unsubscribe();
            unnotice();
        }
    }
}
