using System.Net;
using System.Text.Json.Nodes;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae.Tests;

/// <summary>海外の地震・国際津波の試験の道具 (偽の受け手・偽の HTTP・偽の WebSocket・golden の形)</summary>
static class ForeignKit
{
    /// <summary>受けたものを並べ、鍵で除く受け手 (tests/helpers.ts の sourceContext)</summary>
    public sealed class Context : ISourceContext
    {
        public readonly List<Incoming> Got = [];
        readonly HashSet<string> keys = [];

        public void Emit(Incoming m)
        {
            lock (Got)
            {
                Got.Add(m);
                keys.Add($"{m.Source}\n{m.Key}");
            }
        }

        public bool Seen(string source, string key)
        {
            lock (Got) return keys.Contains($"{source}\n{key}");
        }
    }

    public sealed record Call(string Url, Dictionary<string, string> Headers);

    /// <summary>偽の HTTP。応答は呼ぶたびに作る</summary>
    public sealed class Handler(Func<string, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public readonly List<Call> Calls = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.OriginalString;
            int n;
            lock (Calls)
            {
                Calls.Add(new Call(url, request.Headers.NonValidated.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(", ", h.Value))));
                n = Calls.Count;
            }
            return Task.FromResult(respond(url, n));
        }
    }

    public static HttpResponseMessage Ok(string body, params (string Name, string Value)[] headers)
    {
        var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        foreach (var (k, v) in headers)
            if (!res.Headers.TryAddWithoutValidation(k, v)) res.Content.Headers.TryAddWithoutValidation(k, v);
        return res;
    }

    public static HttpResponseMessage Status(int status) => new((HttpStatusCode)status) { Content = new ByteArrayContent([]) };

    /// <summary>n 回待ったら止める sleep。待った時間を並べる</summary>
    public static Func<double, CancellationToken, Task> SleepThenStop(List<double> waits, CancellationTokenSource stop, int n) => (ms, _) =>
    {
        waits.Add(ms);
        if (waits.Count >= n) stop.Cancel();
        return Task.CompletedTask;
    };

    /// <summary>決まった文を送って閉じる偽の WebSocket</summary>
    public sealed class Socket(IEnumerable<string> messages) : ISocket
    {
        readonly Queue<string> queue = new(messages);
        public Task ConnectAsync(CancellationToken stop) => Task.CompletedTask;
        public Task SendAsync(string text, CancellationToken stop) => Task.CompletedTask;
        public Task<string?> ReceiveAsync(CancellationToken stop) => Task.FromResult(queue.TryDequeue(out var m) ? m : null);
        public Task CloseAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Incoming を TS と同じ形の JSON に (error は無い)</summary>
    public static JsonNode Of(Incoming m)
    {
        var o = new JsonObject { ["source"] = m.Source, ["key"] = m.Key, ["code"] = m.Code };
        if (m.Body is not null) o["body"] = m.Body;
        o["items"] = JsonNode.Parse(NormalizedJson.Of(m.Items));
        return o;
    }

    public static string Of(IEnumerable<Incoming> items) => new JsonArray([.. items.Select(Of)]).ToJsonString(Json.NodeOptions);

    /// <summary>読み手のお知らせ (Store が埋める updatedAt・cancelled を外す)</summary>
    public static JsonNode Of(Advisory a)
    {
        var o = JsonNode.Parse(Json.Write(a))!.AsObject();
        o.Remove("updatedAt");
        o.Remove("cancelled");
        return o;
    }

    public static JsonNode Of(BosaiTsunami.ListItem i)
    {
        var o = new JsonObject { ["time"] = i.Time, ["fname"] = i.Fname };
        if (i.Lat is not null) o["lat"] = i.Lat;
        if (i.Lon is not null) o["lon"] = i.Lon;
        if (i.Depth is { } d) o["depth"] = d;
        if (i.Mag is { } m) o["mag"] = m;
        return o;
    }

    public static string Text(JsonNode? n) => n?.ToJsonString(Json.NodeOptions) ?? "null";
}
