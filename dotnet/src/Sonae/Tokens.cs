using System.Buffers.Text;
using System.Security.Cryptography;

namespace Sonae;

public static class Tokens
{
    /// <summary>推測できない文字列 (base64url)。state・nonce・PKCE の verifier・セッション ID に使う</summary>
    public static string New(int bytes = 32) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes));
}
