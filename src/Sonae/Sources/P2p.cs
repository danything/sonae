using System.Text.Json;
using Sonae.Model;

namespace Sonae.Sources;

public sealed record P2pOptions
{
    public string Url { get; init; } = "wss://api.p2pquake.net/v2/ws";
    public string HistoryUrl { get; init; } = "https://api.p2pquake.net/v2/history";
    public Func<string, ISocket>? Connect { get; init; }
    public HttpClient? Http { get; init; }
    public Action<string>? Log { get; init; }
    public Backoff? Backoff { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public TimeProvider? Time { get; init; }
}

/// <summary>
/// P2P地震情報 API v2 の WebSocket。IP ごとに 2 接続までなので 1 つだけ使う。
/// 同じ情報が何度も届くので id で除く (DB の raw_messages の鍵)。
/// 張り直したら /v2/history (60 回/分まで) で、切れていた間の分を埋める
/// </summary>
public sealed class P2pSource : ISource
{
    static readonly HttpClient SharedHttp = new();

    readonly ISourceContext ctx;
    readonly P2pOptions o;
    readonly StatusTracker status;
    readonly Action<string> log;
    readonly Lock taking = new();

    public P2pSource(ISourceContext ctx, P2pOptions? options = null)
    {
        this.ctx = ctx;
        o = options ?? new P2pOptions();
        status = new StatusTracker("p2p", ctx.OnStatus, new SourceTransport { Kind = "websocket" }, o.Time);
        log = o.Log ?? Console.WriteLine;
    }

    public string Id => "p2p";
    public SourceStatus Status() => status.Get();

    void Take(JsonElement value)
    {
        if (JsJson.Text(JsJson.Get(value, "id")) is not { } id) return;
        var items = P2pJson.Parse(value);
        if (items.Count == 0) return;
        // 埋め直しと受信が同時に走るので、もう受けたかの確かめと渡すことを 1 つずつにする
        lock (taking)
        {
            if (ctx.Seen("p2p", id)) return;
            status.Seen(true);
            ctx.Emit(new Incoming
            {
                Source = "p2p",
                Key = id,
                // 扱う code は数だけ (P2pJson.Parse)
                Code = JsNumber.Text(JsJson.Get(value, "code").GetDouble()),
                Body = JsJson.Stringify(value),
                Items = items,
            });
        }
    }

    /// <summary>切れていた間の分。古い順に入れる</summary>
    async Task Backfill(CancellationToken stop)
    {
        var query = string.Join("&", P2pJson.Codes.Select(c => $"codes={c}")) + "&limit=30";
        var url = o.HistoryUrl + (o.HistoryUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?") + query;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("user-agent", Fetching.UserAgent);
        using var res = await (o.Http ?? SharedHttp).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"history が {(int)res.StatusCode} を返しました");
        var text = await Fetching.ReadTextCapped(res, url, timeout.Token);
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
        foreach (var item in doc.RootElement.EnumerateArray().Reverse()) Take(item);
    }

    public Task RunAsync(CancellationToken stop) => SocketLoop.Run(new SocketLoopOptions
    {
        Url = o.Url,
        Status = status,
        Connect = o.Connect,
        Backoff = o.Backoff,
        Sleep = o.Sleep,
        Log = log,
        Time = o.Time,
        // P2P は heartbeat を送ってこない (静かなときは何分も何も来ない)。切れたことは close で知る
        IdleMs = null,
        OnOpen = _ => Backfill(stop),
        OnMessage = (text, _) =>
        {
            status.Seen(false);
            using var doc = JsonDocument.Parse(text);
            Take(doc.RootElement);
        },
    }, stop);
}
