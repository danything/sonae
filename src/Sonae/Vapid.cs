using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sonae;

public static class Vapid
{
    /// <summary>
    /// P-256 の ECDSA の秘密鍵を作り、JWK の JSON にする。Bun 版 (<c>crypto.subtle.exportKey("jwk", …)</c>) と同じ欄と並び (名前の順)
    /// </summary>
    public static string NewPrivateJwk()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(includePrivateParameters: true);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("crv", "P-256");
            w.WriteString("d", Base64Url.EncodeToString(p.D));
            w.WriteBoolean("ext", true);
            w.WriteStartArray("key_ops");
            w.WriteStringValue("sign");
            w.WriteEndArray();
            w.WriteString("kty", "EC");
            w.WriteString("x", Base64Url.EncodeToString(p.Q.X));
            w.WriteString("y", Base64Url.EncodeToString(p.Q.Y));
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
