using System.Net;
using System.Security.Cryptography;
using Sonae.Model;

namespace Sonae.Tests;

/// <summary>通知の試験で使うイベントと条件の組み立て (tests/events.ts と同じ作り物)・偽の HTTP</summary>
static class PushKit
{
    public static readonly long Now = DateTimeOffset.Parse("2026-11-14T00:10:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    public static readonly Quake BaseQuake = new()
    {
        Id = "20261114090000",
        EventId = "20261114090000",
        Status = "normal",
        OriginTime = "2026-11-14T09:05:00+09:00",
        Hypocenter = new Hypocenter { Name = "千葉県北西部" },
        Magnitude = 5.1,
        MaxInt = "4",
        Areas =
        [
            new AreaIntensity { Code = "341", Name = "千葉県北西部", Int = "4" },
            new AreaIntensity { Code = "350", Name = "東京都２３区", Int = "3" },
        ],
        Stations = [],
        Comments = [],
        Foreign = false,
        Cancelled = false,
        Provisional = false,
        Sources = ["jma"],
        Reports = [],
        UpdatedAt = "2026-11-14T00:06:00Z",
    };

    public static readonly Eew BaseEew = new()
    {
        EventId = "20261114090800",
        Serial = 1,
        IssuedAt = "2026-11-14T00:09:30Z",
        Kind = "forecast",
        Final = false,
        Cancelled = false,
        Status = "normal",
        Assumed = false,
        Hypocenter = new Hypocenter { Name = "茨城県南部" },
        Magnitude = 4.8,
        WarnAreas = [],
        Sources = ["wolfx"],
        UpdatedAt = "2026-11-14T00:09:30Z",
    };

    public static readonly Tsunami BaseTsunami = new()
    {
        Id = "20261114085500",
        EventIds = ["20261114085500"],
        Status = "normal",
        IssuedAt = "2026-11-14T00:00:00Z",
        Areas =
        [
            new TsunamiArea { Name = "岩手県", Grade = "watch", KindName = "津波注意報" },
            new TsunamiArea { Name = "宮城県", Grade = "forecast", KindName = "津波予報" },
        ],
        Observations = [],
        Cancelled = false,
        Ended = false,
        Provisional = false,
        Sources = ["jma"],
        UpdatedAt = "2026-11-14T00:00:00Z",
    };

    public static SonaeEvent Quake(Func<Quake, Quake>? over = null) => new(1, "quake", Json.Write((over ?? (q => q))(BaseQuake)));
    public static SonaeEvent Eew(Func<Eew, Eew>? over = null) => new(2, "eew", Json.Write((over ?? (e => e))(BaseEew)));
    public static SonaeEvent Tsunami(Func<Tsunami, Tsunami>? over = null) => new(3, "tsunami", Json.Write((over ?? (t => t))(BaseTsunami)));

    /// <summary>東京都千代田区 (地震は東京都２３区)</summary>
    public static readonly Home Tokyo = new("1310100", "東京都千代田区", new CodeName { Code = "350", Name = "東京都２３区" }, "130000", "130010");

    /// <summary>試しの VAPID の鍵 (試験の中でだけ作る)</summary>
    public static VapidKey Vapid()
    {
        var (vapid, _) = WebPush.FromEnv(name => name switch
        {
            "VAPID_PRIVATE_JWK" => Sonae.Vapid.NewPrivateJwk(),
            "PUBLIC_URL" => "https://s.example",
            _ => null,
        });
        return vapid!;
    }

    /// <summary>ブラウザの購読の代わり (鍵は本物の P-256 の点)</summary>
    public static Subscription Subscription(string endpoint)
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(false);
        return new Subscription(endpoint, WebPush.B64Url([0x04, .. p.Q.X!, .. p.Q.Y!]), WebPush.B64Url(RandomNumberGenerator.GetBytes(16)));
    }

    /// <summary>偽の HTTP。答えは関数が決める (呼ばれた順に控える)</summary>
    public sealed class FakeHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<(string Url, Dictionary<string, string> Headers, string Body)> Calls { get; } = [];

        public FakeHttp(Func<string, HttpStatusCode> status) : this(r => Task.FromResult(new HttpResponseMessage(status(r.RequestUri!.ToString()))))
        {
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(", ", h.Value));
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Calls) Calls.Add((request.RequestUri!.ToString(), headers, body));
            return await respond(request);
        }
    }
}
