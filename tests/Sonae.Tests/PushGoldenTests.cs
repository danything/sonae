using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sonae.Tests;

/// <summary>
/// Web Push の暗号と VAPID を golden (Golden/push.json) と比べる。golden は使い捨ての鍵と、Bun 版
/// (@block65/webcrypto-web-push) が送った本文と頭。受け手 (ブラウザ) の鍵で golden の本文を復号できる道具で、C# の本文も復号し、
/// 頭と JWT の形が同じかを見る。鍵・購読・Webhook の URL の読み方も比べる
/// </summary>
[TestClass]
public sealed class PushGoldenTests
{
    const string Group = "push";

    public TestContext TestContext { get; set; } = null!;

    static JsonObject Send => Golden.Expected(Group, "send")!.AsObject();

    static Func<string, string?> Env(JsonNode? env) => name => (string?)env?[name];

    /// <summary>RFC 8291 で受け手 (ブラウザ) がする復号。本文の頭 (レコードの大きさ 4096・鍵の長さ 65) も確かめる</summary>
    internal static string Decrypt(byte[] body, JsonNode ua)
    {
        Assert.AreEqual(4096u, BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16)));
        Assert.AreEqual(65, body[20]);
        var salt = body[..16];
        var asPublic = body[21..86];
        var ciphertext = body[86..];
        using var key = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = WebPush.FromB64Url((string)ua["d"]!),
            Q = new ECPoint { X = WebPush.FromB64Url((string)ua["x"]!), Y = WebPush.FromB64Url((string)ua["y"]!) },
        });
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..] },
        });
        var secret = key.DeriveRawSecretAgreement(sender.PublicKey);
        var uaPublic = WebPush.FromB64Url((string)ua["public"]!);
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. uaPublic, .. asPublic];
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, WebPush.FromB64Url((string)ua["auth"]!), keyInfo);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());
        var plain = new byte[ciphertext.Length - 16];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, ciphertext[..^16], ciphertext[^16..], plain);
        // 最後のレコードは 0x02 で区切り、後ろは 0 で埋まる
        var end = plain.Length - 1;
        while (end >= 0 && plain[end] == 0) end--;
        Assert.AreEqual(2, plain[end]);
        return Encoding.UTF8.GetString(plain, 0, end);
    }

    /// <summary>Authorization (vapid t=JWT, k=公開鍵) を確かめ、JWT の頭の部分と claims を返す</summary>
    static (string Header, JsonObject Claims) CheckVapid(string authorization, string publicKey, string vapidJwk)
    {
        Assert.StartsWith("vapid t=", authorization);
        var parts = authorization["vapid t=".Length..].Split(", k=");
        Assert.AreEqual(publicKey, parts[1]);
        var jwt = parts[0].Split('.');
        Assert.HasCount(3, jwt);
        var jwk = JsonNode.Parse(vapidJwk)!;
        using var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = WebPush.FromB64Url((string)jwk["x"]!), Y = WebPush.FromB64Url((string)jwk["y"]!) },
        });
        Assert.IsTrue(key.VerifyData(Encoding.ASCII.GetBytes($"{jwt[0]}.{jwt[1]}"), WebPush.FromB64Url(jwt[2]), HashAlgorithmName.SHA256));
        Assert.AreEqual("""{"typ":"JWT","alg":"ES256"}""", Encoding.UTF8.GetString(WebPush.FromB64Url(jwt[0])));
        var claims = JsonNode.Parse(WebPush.FromB64Url(jwt[1]))!.AsObject();
        Assert.AreSequenceEqual(new[] { "iat", "aud", "exp", "sub" }, claims.Select(p => p.Key).ToArray());
        Assert.AreEqual(12 * 60 * 60, (long)claims["exp"]! - (long)claims["iat"]!);
        return (jwt[0], claims);
    }

    sealed class Capture(HttpStatusCode status) : HttpMessageHandler
    {
        public List<(string Url, Dictionary<string, string> Headers, byte[] Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(", ", h.Value));
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            Calls.Add((request.RequestUri!.ToString(), headers, body));
            return new HttpResponseMessage(status);
        }
    }

    [TestMethod]
    public void goldenの本文を受け手の鍵で復号できる()
    {
        var s = Send;
        var sent = s["sent"]!;
        Assert.AreEqual((string)s["payloadJson"]!, Decrypt(WebPush.FromB64Url((string)sent["body"]!), s["ua"]!));
    }

    [TestMethod]
    public async Task CSharpで送った本文と頭がgoldenと同じ形になる()
    {
        var s = Send;
        var (vapid, problem) = WebPush.FromEnv(Env(s["env"]));
        Assert.IsNull(problem);
        Assert.IsNotNull(vapid);
        // 同じ鍵からは同じ公開鍵 (applicationServerKey) を作る
        Assert.AreEqual((string)s["publicKey"]!, vapid.PublicKey);
        using var kit = new NotifyKit.TempDb();
        var capture = new Capture(HttpStatusCode.Created);
        using var http = new HttpClient(capture);
        var now = (long)s["now"]!;
        var pusher = new Pusher(kit.Db, vapid, http, () => now);
        var p = s["payload"]!;
        var payload = new PushPayload((string)p["title"]!, (string)p["body"]!, (string)p["tag"]!, (string)p["url"]!, (bool)p["renotify"]!, (bool)p["sticky"]!, (double)p["timestamp"]!);
        var ua = s["ua"]!;
        var result = await pusher.SendAsync(new Subscription((string)s["endpoint"]!, (string)ua["public"]!, (string)ua["auth"]!), payload, 120, "high", "0123456789abcdef0123456789abcdef");
        Assert.AreEqual((string)s["result"]!, result);
        Assert.HasCount(1, capture.Calls);
        var (url, headers, body) = capture.Calls[0];
        Assert.AreEqual((string)s["endpoint"]!, url);
        Assert.AreEqual((string)s["payloadJson"]!, Decrypt(body, ua));

        var bun = s["sent"]!["headers"]!.AsObject();
        Assert.AreSequenceEqual(bun.Select(h => h.Key).Order().ToArray(), headers.Keys.Order().ToArray());
        foreach (var (k, v) in bun)
            if (k is not ("authorization" or "content-length")) Assert.AreEqual((string)v!, headers[k], k);
        // golden は 4096 まで埋めていた。いまは 1024 の倍数 (頭 86・印 16)
        Assert.AreEqual("1126", headers["content-length"]);
        var jwk = (string)s["env"]!["VAPID_PRIVATE_JWK"]!;
        var (bunHeader, bunClaims) = CheckVapid((string)bun["authorization"]!, vapid.PublicKey, jwk);
        var (header, claims) = CheckVapid(headers["authorization"], vapid.PublicKey, jwk);
        Assert.AreEqual(bunHeader, header);
        Assert.AreEqual((string)bunClaims["aud"]!, (string)claims["aud"]!);
        Assert.AreEqual((string)bunClaims["sub"]!, (string)claims["sub"]!);
        Assert.AreEqual(now / 1000, (long)claims["iat"]!);
    }

    [TestMethod]
    public void VAPIDの鍵をgoldenと同じに読む()
    {
        var actual = new JsonArray();
        foreach (var c in Golden.Expected(Group, "vapid")!.AsArray())
        {
            var (vapid, problem) = WebPush.FromEnv(Env(c!["env"]));
            actual.Add(new JsonObject
            {
                ["env"] = c["env"]!.DeepClone(),
                ["vapid"] = vapid is null ? null : new JsonObject { ["publicKey"] = vapid.PublicKey, ["subject"] = vapid.Subject },
                ["problem"] = problem,
            });
        }
        Golden.AssertSame(Group, "vapid", actual.ToJsonString());
    }

    [TestMethod]
    public void 購読をgoldenと同じに確かめる()
    {
        var actual = new JsonArray();
        foreach (var c in Golden.Expected(Group, "subscriptions")!.AsArray())
        {
            var input = c!["input"];
            var sub = WebPush.ParseSubscription(JsonDocument.Parse(input?.ToJsonString() ?? "null").RootElement.Clone());
            actual.Add(new JsonObject
            {
                ["input"] = input?.DeepClone(),
                ["output"] = sub is null ? null : new JsonObject { ["endpoint"] = sub.Endpoint, ["p256dh"] = sub.P256dh, ["auth"] = sub.Auth },
            });
        }
        Golden.AssertSame(Group, "subscriptions", actual.ToJsonString());
    }

    [TestMethod]
    public void WebhookのURLをgoldenと同じに読む()
    {
        var actual = new JsonArray();
        foreach (var c in Golden.Expected(Group, "urls")!.AsArray())
        {
            var url = (string)c!["url"]!;
            actual.Add(new JsonObject
            {
                ["url"] = url,
                ["webhookUrl"] = Webhooks.ValidUrl(url),
                ["host"] = Webhooks.HostOf(url),
                ["discord"] = Webhooks.Discord(url),
                ["slack"] = Webhooks.Slack(url),
            });
        }
        Golden.AssertSame(Group, "urls", actual.ToJsonString());
    }

    [TestMethod]
    public void 既定の条件はgoldenと同じ()
    {
        Golden.AssertSame(Group, "defaultPrefs", PushPrefsJson.ToJson(PushPrefs.Default));
    }
}
