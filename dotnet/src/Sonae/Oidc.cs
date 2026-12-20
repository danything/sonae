using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Sources;

namespace Sonae;

/// <summary>ログインの途中 (state・nonce・PKCE の verifier と、ログインし終わったら戻る先)。Cookie に JSON で預ける</summary>
public sealed record Pending(string State, string Nonce, string Verifier, string To)
{
    /// <summary>JSON.stringify(pending) と同じ並び</summary>
    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Model.Json.Options.Encoder }))
        {
            w.WriteStartObject();
            w.WriteString("state", State);
            w.WriteString("nonce", Nonce);
            w.WriteString("verifier", Verifier);
            w.WriteString("to", To);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}

/// <summary>ID トークンの中身のうち使うもの</summary>
public sealed record Claims
{
    public required string Sub { get; init; }
    public string? Name { get; init; }
    public string? PreferredUsername { get; init; }
    public string? Email { get; init; }
    public List<string>? Groups { get; init; }
    public List<string>? Roles { get; init; }
    /// <summary>OIDC_ROLE_CLAIM で指定した claim の値 (指定したときだけ)</summary>
    public List<string>? Custom { get; init; }
    /// <summary>_claim_names に groups があるか (グループが多すぎて載っていない)</summary>
    public bool GroupsOverflow { get; init; }
    public required string Iss { get; init; }
    public required List<string> Aud { get; init; }
    public required double Exp { get; init; }
    public double? Nbf { get; init; }
    public string? Nonce { get; init; }
}

/// <summary>
/// OIDC (認可コードフロー + PKCE) で、sonae を開いてよい人かを確かめる (oidc.ts。docs/design.md の 2.6)。
/// ライブラリは入れていない。使うのは discovery・authorize・token・jwks の 4 つで、HttpClient と System.Security.Cryptography で足りる。
/// 通すのは id_token のロール (またはグループ) に OIDC_ROLE (既定 admin) を持つ人だけ。ここは「誰か」を確かめるだけで、画面を守るのは関所 (App.Guard)
/// </summary>
public sealed partial class Oidc(Settings settings, HttpClient http, Func<long>? now = null)
{
    sealed record Discovery(string Issuer, string AuthorizationEndpoint, string TokenEndpoint, string JwksUri);

    const int Skew = 60;

    Discovery? discovered;
    /// <summary>kid ごとの公開鍵。見つからなければ取り直す (相手が鍵を入れ替えたとき)</summary>
    readonly ConcurrentDictionary<string, RSA> keys = new();

    string Issuer => TrailingSlashes().Replace(settings.OidcIssuer, "");
    string Env(string name, string fallback) => settings.Env(name) is { Length: > 0 } v ? v : fallback;
    string Scope => Env("OIDC_SCOPE", "openid profile");
    /// <summary>通すロール (またはグループ) の値</summary>
    string Role => Env("OIDC_ROLE", "admin");
    /// <summary>ロールを読む claim。点でつなぐと入れ子をたどる。空なら roles と groups の両方を読む</summary>
    string RoleClaim => Env("OIDC_ROLE_CLAIM", "");

    [GeneratedRegex("/+\\z")]
    private static partial Regex TrailingSlashes();

    /// <summary>3 つ揃っていなければ、ログインできない</summary>
    public bool Enabled => settings.OidcEnabled;

    /// <summary>テスト用。覚えているものを捨てる</summary>
    public void Forget()
    {
        discovered = null;
        keys.Clear();
    }

    static async Task<JsonElement> ReadJson(HttpResponseMessage res, CancellationToken ct)
    {
        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return doc.RootElement.Clone();
    }

    async Task<Discovery> Discover()
    {
        if (discovered is { } d) return d;
        var url = $"{Issuer}/.well-known/openid-configuration";
        using var cts = new CancellationTokenSource(10_000);
        using var res = await http.GetAsync(url, cts.Token);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"OIDC の設定を読めません ({(int)res.StatusCode}) {url}");
        var doc = await ReadJson(res, cts.Token);
        string Key(string key) =>
            doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()!
                : throw new InvalidOperationException($"OIDC の設定に {key} がありません");
        discovered = new Discovery(Key("issuer"), Key("authorization_endpoint"), Key("token_endpoint"), Key("jwks_uri"));
        return discovered;
    }

    /// <summary>PKCE の code_challenge (S256)</summary>
    public static string ChallengeOf(string verifier) => Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));

    /// <summary>戻る先は自分のところの絶対パスだけ。//evil や /\evil で外へ飛ばす踏み台にしない。決まっていなければ "/"</summary>
    public static string SafeReturn(string? to)
    {
        if (to is null || !to.StartsWith('/') || (to.Length > 1 && to[1] is '/' or '\\')) return "/";
        // URL として読むとき、タブや改行は捨てられる (/\t/evil が //evil になる)。制御文字・空白・バックスラッシュはどこにあっても通さない
        foreach (var c in to)
            if (c <= 0x20 || c == 0x7f || c == '\\') return "/";
        return to;
    }

    /// <summary>IdP のクライアントに登録しておく戻り先</summary>
    public static string RedirectUri(string origin) => $"{origin.TrimEnd('/')}/auth/callback";

    public static Pending? ReadPending(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var v = doc.RootElement;
            if (v.ValueKind != JsonValueKind.Object) return null;
            string? S(string k) => v.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } s ? s : null;
            return S("state") is { } state && S("nonce") is { } nonce && S("verifier") is { } verifier && S("to") is { } to
                ? new Pending(state, nonce, verifier, to)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<(string Url, Pending Pending)> Start(string redirect, string to)
    {
        var doc = await Discover();
        var pending = new Pending(Tokens.New(), Tokens.New(), Tokens.New(), to);
        // Entra ID の roles は openid だけで載る。profile は表示名のため。IdP によってはロールに別の scope が要る (OIDC_SCOPE)
        var q = YoutubeSource.Form([
            ("client_id", settings.OidcClientId),
            ("response_type", "code"),
            ("redirect_uri", redirect),
            ("scope", Scope),
            ("state", pending.State),
            ("nonce", pending.Nonce),
            ("code_challenge", ChallengeOf(pending.Verifier)),
            ("code_challenge_method", "S256"),
        ]);
        return ($"{doc.AuthorizationEndpoint}?{q}", pending);
    }

    /// <summary>コードを id_token に換える。秘密を使うのはここだけ (client_secret_post)</summary>
    async Task<string> Exchange(string code, string redirect, string verifier)
    {
        var doc = await Discover();
        using var cts = new CancellationTokenSource(15_000);
        using var body = new StringContent(YoutubeSource.Form([
            ("grant_type", "authorization_code"),
            ("code", code),
            ("redirect_uri", redirect),
            ("client_id", settings.OidcClientId),
            ("client_secret", settings.OidcClientSecret),
            ("code_verifier", verifier),
        ]), Encoding.UTF8);
        // TS の URLSearchParams と同じく charset を付けない
        body.Headers.ContentType = new("application/x-www-form-urlencoded");
        using var res = await http.PostAsync(doc.TokenEndpoint, body, cts.Token);
        JsonElement json;
        try
        {
            json = await ReadJson(res, cts.Token);
        }
        catch (JsonException)
        {
            json = default;
        }
        string? Str(string k) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (!res.IsSuccessStatusCode || Str("id_token") is not { } token)
            throw new InvalidOperationException(ForeignJs.Trim($"引き換えに失敗しました ({(int)res.StatusCode}) {Str("error_description") ?? ""}"));
        return token;
    }

    async Task<RSA> PublicKey(string kid)
    {
        if (keys.TryGetValue(kid, out var cached)) return cached;
        var doc = await Discover();
        using var cts = new CancellationTokenSource(10_000);
        using var res = await http.GetAsync(doc.JwksUri, cts.Token);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"鍵を読めません ({(int)res.StatusCode})");
        var jwks = await ReadJson(res, cts.Token);
        if (jwks.ValueKind == JsonValueKind.Object && jwks.TryGetProperty("keys", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var jwk in list.EnumerateArray())
            {
                string? S(string k) => jwk.ValueKind == JsonValueKind.Object && jwk.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (S("kid") is not { } id || S("kty") != "RSA" || S("n") is not { } n || S("e") is not { } e) continue;
                // 覚えた鍵は作り直さない (取り直すたびに RSA が増えないように)
                if (keys.ContainsKey(id)) continue;
                var rsa = RSA.Create();
                rsa.ImportParameters(new RSAParameters { Modulus = Base64Url.DecodeFromChars(n), Exponent = Base64Url.DecodeFromChars(e) });
                // 同時に取り直したほうが先に入れていれば、作ったものは捨てる
                if (!keys.TryAdd(id, rsa)) rsa.Dispose();
            }
        return keys.TryGetValue(kid, out var found) ? found : throw new InvalidOperationException($"ID トークンの鍵 ({kid}) が見つかりません");
    }

    /// <summary>JS のテンプレートに入れたときの文字 (`${header.alg}`)</summary>
    static string TemplateText(JsonElement? v) => v switch
    {
        null => "undefined",
        { ValueKind: JsonValueKind.String } s => s.GetString()!,
        { ValueKind: JsonValueKind.Null } => "null",
        { ValueKind: JsonValueKind.True } => "true",
        { ValueKind: JsonValueKind.False } => "false",
        { ValueKind: JsonValueKind.Number } n => ForeignJs.NumberText(n.GetDouble()),
        { ValueKind: JsonValueKind.Array } a => string.Join(",", a.EnumerateArray().Select(x => TemplateText(x))),
        _ => "[object Object]",
    };

    static JsonElement ParsePart(string raw)
    {
        using var doc = JsonDocument.Parse(Base64Url.DecodeFromChars(raw));
        return doc.RootElement.Clone();
    }

    static List<string>? Strings(JsonElement? v) =>
        v is { ValueKind: JsonValueKind.Array } a ? [.. a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : null;

    Claims ReadClaims(JsonElement o)
    {
        JsonElement? Get(JsonElement x, string k) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(k, out var v) ? v : null;
        string? Str(string k) => Get(o, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
        if (Str("sub") is not { } sub || Str("iss") is not { } iss || Get(o, "exp") is not { ValueKind: JsonValueKind.Number } exp)
            throw new InvalidOperationException("ID トークンの形式が違います");
        var aud = Str("aud") is { } one ? [one] : Strings(Get(o, "aud")) ?? throw new InvalidOperationException("ID トークンに aud がありません");
        List<string>? custom = null;
        if (RoleClaim is { Length: > 0 } path)
        {
            JsonElement? v = o;
            foreach (var key in path.Split('.')) v = v is { ValueKind: JsonValueKind.Object } x ? Get(x, key) : null;
            custom = v is { ValueKind: JsonValueKind.String } s ? [s.GetString()!] : Strings(v) ?? [];
        }
        return new Claims
        {
            Custom = custom,
            Sub = sub,
            Iss = iss,
            Exp = exp.GetDouble(),
            Aud = aud,
            Nbf = Get(o, "nbf") is { ValueKind: JsonValueKind.Number } nbf ? nbf.GetDouble() : null,
            Nonce = Str("nonce"),
            Name = Str("name"),
            PreferredUsername = Str("preferred_username"),
            Email = Str("email"),
            Groups = Strings(Get(o, "groups")),
            Roles = Strings(Get(o, "roles")),
            GroupsOverflow = Get(o, "_claim_names") is { ValueKind: JsonValueKind.Object } names && names.TryGetProperty("groups", out _),
        };
    }

    /// <summary>
    /// ID トークンを開いて中身を確かめる。署名まで見る (認可コードフローでは TLS 越しに相手から直に受け取るので仕様上は省けるが、
    /// 省くと「どこから受け取ったか」に安全が乗る)
    /// </summary>
    public async Task<Claims> Verify(string token, string nonce, long? at = null)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) throw new InvalidOperationException("ID トークンの形式が違います");
        var (rawHeader, rawPayload, rawSignature) = (parts[0], parts[1], parts[2]);
        var header = ParsePart(rawHeader);
        JsonElement? H(string k) => header.ValueKind == JsonValueKind.Object && header.TryGetProperty(k, out var v) ? v : null;
        // none を受けると署名を見ない経路ができる。受けるのは RS256 だけ
        if (H("alg") is not { ValueKind: JsonValueKind.String } alg || alg.GetString() != "RS256")
            throw new InvalidOperationException($"受けられない署名方式です ({TemplateText(H("alg"))})");
        if (H("kid") is not { ValueKind: JsonValueKind.String } kid) throw new InvalidOperationException("ID トークンに鍵の名前がありません");

        var key = await PublicKey(kid.GetString()!);
        var ok = key.VerifyData(Encoding.ASCII.GetBytes($"{rawHeader}.{rawPayload}"), Base64Url.DecodeFromChars(rawSignature),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (!ok) throw new InvalidOperationException("ID トークンの署名が合いません");

        var claims = ReadClaims(ParsePart(rawPayload));
        var doc = await Discover();
        if (claims.Iss != doc.Issuer) throw new InvalidOperationException("ID トークンの発行元が違います");
        if (!claims.Aud.Contains(settings.OidcClientId)) throw new InvalidOperationException("ID トークンの宛先が違います");
        var seconds = Math.Floor((at ?? now?.Invoke() ?? Time.NowMs()) / 1000.0);
        if (claims.Exp + Skew < seconds) throw new InvalidOperationException("ID トークンの期限が切れています");
        if (claims.Nbf is { } nbf && nbf - Skew > seconds) throw new InvalidOperationException("ID トークンがまだ有効ではありません");
        if (claims.Nonce != nonce) throw new InvalidOperationException("ID トークンの nonce が合いません");
        if (claims.Sub.Length == 0) throw new InvalidOperationException("ID トークンに sub がありません");
        return claims;
    }

    /// <summary>通していい人か。誰であるかではなく、ロール (またはグループ) で決める。通さないなら理由</summary>
    public string? Refusal(Claims claims)
    {
        var role = Role;
        var held = claims.Custom ?? [.. claims.Groups ?? [], .. claims.Roles ?? []];
        if (held.Count == 0)
            return claims.GroupsOverflow
                ? "グループが多すぎて ID トークンに載っていません (Entra ID の _claim_names)。グループではなくアプリのロールを使ってください"
                : $"ID トークンにロールがありません。IdP でこのユーザーに {role} のロールを割り当て、ロールが ID トークンに載るようにしてください ({(RoleClaim is { Length: > 0 } c ? c : "roles / groups")})";
        return held.Contains(role) ? null : $"ロール {role} を持っていません";
    }

    static string DisplayName(Claims c) => c.Name ?? c.PreferredUsername ?? c.Email ?? "";

    public async Task<(string Subject, string Name)> Complete(string code, string redirect, Pending pending)
    {
        var claims = await Verify(await Exchange(code, redirect, pending.Verifier), pending.Nonce);
        if (Refusal(claims) is { } reason) throw new InvalidOperationException(reason);
        return (claims.Sub, DisplayName(claims));
    }
}
