using System.Buffers.Text;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

// Web Push の送り手と、購読の保存 (docs/design.md の 2.4、運用は docs/push.md)。
// - VAPID の鍵は環境変数 VAPID_PRIVATE_JWK (秘密鍵の JWK の JSON) から読む。無ければ機能を切る。公開鍵は秘密鍵の x・y から作る
// - 暗号化 (RFC 8291 の aes128gcm) と VAPID (RFC 8292) の署名は System.Security.Cryptography で書く
//   (本文は 1024 バイトの倍数に埋め、JWT は iat・aud・exp・sub)
// - 404・410 が返った購読は消す (端末の側で購読が切れた)

/// <summary>VAPID の鍵。秘密鍵 (d・x・y、base64url) と、公開鍵 (非圧縮の点、base64url。ブラウザの applicationServerKey) と連絡先</summary>
public sealed record VapidKey(string D, string X, string Y, string PublicKey, string Subject);

/// <summary>購読 (ブラウザの PushSubscription.toJSON() から読んだもの)</summary>
public record Subscription(string Endpoint, string P256dh, string Auth);

public sealed record StoredSubscription(string Endpoint, string P256dh, string Auth, string Subject, PushPrefs Prefs, string Label, long CreatedAt)
    : Subscription(Endpoint, P256dh, Auth)
{
    /// <summary>このブラウザだけのお出かけ先と、消す時刻 (ミリ秒)</summary>
    public (Home Place, long Until)? Away { get; init; }
    /// <summary>前に送ったとき、配信サービスに断られた</summary>
    public bool Refused { get; init; }

    /// <summary>判定に使う条件 (期限の内のお出かけ先を足す)</summary>
    public PushPrefs At(long now) => Away is { } a && a.Until > now ? Prefs.WithAway(a.Place) : Prefs;
}

public static class WebPush
{
    const int RecordSize = 4096;
    /// <summary>頭 (salt・レコードの大きさ・鍵の長さ・鍵) の大きさ</summary>
    const int HeaderSize = 21 + 65;
    /// <summary>配信サービスが受ける 4096 バイトに頭も入るので、本文はここまで (17 は区切りと GCM の印)</summary>
    public const int MaxPlaintext = RecordSize - HeaderSize - 17;

    /// <summary>本文を埋める単位。ほとんどの通知は 1 つ分に収まる (4096 まで埋めると、1 万台に送る量が 4 倍になる)</summary>
    const int PadStep = 1024;

    internal static bool IsB64Url(string s) => s.Length > 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    /// <summary>
    /// base64url を読む (Buffer.from(s, "base64url") と同じく、= で止め、ほかの字は飛ばし、半端な最後のビットは捨てる。
    /// .NET の Convert は余りのビットが 0 でないと断るので、自分で読む)
    /// </summary>
    public static byte[] FromB64Url(string s)
    {
        var bytes = new List<byte>(s.Length * 3 / 4);
        int acc = 0, bits = 0;
        foreach (var c in s)
        {
            int v = c switch
            {
                >= 'A' and <= 'Z' => c - 'A',
                >= 'a' and <= 'z' => c - 'a' + 26,
                >= '0' and <= '9' => c - '0' + 52,
                '-' or '+' => 62,
                '_' or '/' => 63,
                '=' => -2,
                _ => -1,
            };
            if (v == -2) break;
            if (v < 0) continue;
            acc = (acc << 6) | v;
            bits += 6;
            if (bits >= 8)
            {
                bits -= 8;
                bytes.Add((byte)(acc >> bits));
                acc &= (1 << bits) - 1;
            }
        }
        return [.. bytes];
    }

    public static string B64Url(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);

    static ECParameters PublicPoint(ReadOnlySpan<byte> key)
    {
        if (key.Length != 65 || key[0] != 0x04) throw new ArgumentException("P-256 の非圧縮の公開鍵ではありません");
        return new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = key[1..33].ToArray(), Y = key[33..].ToArray() } };
    }

    /// <summary>
    /// 購読 (p256dh と auth) に宛てて本文を暗号にする (RFC 8291 の aes128gcm、1 つきりのレコード)。返すのは頭 + 暗号。
    /// 本文は 0x02 で区切り、0 で <see cref="PadStep"/> の倍数まで埋める (長さから中身を推させない)。
    /// <paramref name="sender"/> と <paramref name="salt"/> は試験のためのもの (ふだんは毎回作る)
    /// </summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> uaPublic, ReadOnlySpan<byte> authSecret, ReadOnlySpan<byte> plaintext, ECDiffieHellman? sender = null, byte[]? salt = null)
    {
        if (plaintext.Length > MaxPlaintext) throw new ArgumentException($"本文が長すぎます ({plaintext.Length} バイト。{MaxPlaintext} まで)");
        using var own = sender is null ? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256) : null;
        var asKey = sender ?? own!;
        salt ??= RandomNumberGenerator.GetBytes(16);
        var p = asKey.ExportParameters(false);
        byte[] asPublic = [0x04, .. p.Q.X!, .. p.Q.Y!];

        using var ua = ECDiffieHellman.Create(PublicPoint(uaPublic));
        var ecdhSecret = asKey.DeriveRawSecretAgreement(ua.PublicKey);

        // RFC 8291 3.3・3.4: 鍵の材料に auth と両方の公開鍵を混ぜる
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. uaPublic, .. asPublic];
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, ecdhSecret, 32, authSecret.ToArray(), keyInfo);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());

        var padded = new byte[Math.Min((plaintext.Length / PadStep + 1) * PadStep, MaxPlaintext + 1)];
        plaintext.CopyTo(padded);
        padded[plaintext.Length] = 0x02;
        var body = new byte[HeaderSize + padded.Length + 16];
        salt.CopyTo(body, 0);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16), RecordSize);
        body[20] = (byte)asPublic.Length;
        asPublic.CopyTo(body, 21);
        using var aes = new AesGcm(cek, 16);
        aes.Encrypt(nonce, padded, body.AsSpan(HeaderSize, padded.Length), body.AsSpan(HeaderSize + padded.Length, 16));
        return body;
    }

    /// <summary>VAPID の Authorization の値 (<c>vapid t=&lt;JWT&gt;, k=&lt;公開鍵&gt;</c>)。aud は送り先の origin、期限は 12 時間</summary>
    public static string Authorization(VapidKey vapid, string endpoint, long nowSeconds)
    {
        var aud = WebUrl.Origin(endpoint) ?? throw new ArgumentException("送り先の URL が読めません");
        static string Part(Action<Utf8JsonWriter> write)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Json.Options.Encoder })) write(w);
            return B64Url(ms.ToArray());
        }
        var header = Part(w =>
        {
            w.WriteStartObject();
            w.WriteString("typ", "JWT");
            w.WriteString("alg", "ES256");
            w.WriteEndObject();
        });
        var claims = Part(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("iat", nowSeconds);
            w.WriteString("aud", aud);
            w.WriteNumber("exp", nowSeconds + 12 * 60 * 60);
            w.WriteString("sub", vapid.Subject);
            w.WriteEndObject();
        });
        var input = $"{header}.{claims}";
        using var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = FromB64Url(vapid.D),
            Q = new ECPoint { X = FromB64Url(vapid.X), Y = FromB64Url(vapid.Y) },
        });
        // ES256 の署名は r || s の 64 バイト (.NET の既定の IEEE P1363 の形)
        var signature = key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256);
        return $"vapid t={input}.{B64Url(signature)}, k={vapid.PublicKey}";
    }

    /// <summary>
    /// 環境変数から VAPID の鍵を読む。無い・読めないときは null (機能を切る)。読めないときは理由 (problem) も返す。
    /// 連絡先は VAPID_SUBJECT、無ければ PUBLIC_URL
    /// </summary>
    public static (VapidKey? Vapid, string? Problem) FromEnv(Func<string, string?> env)
    {
        var raw = env("VAPID_PRIVATE_JWK")?.Trim();
        if (string.IsNullOrEmpty(raw)) return (null, null);
        JsonElement jwk;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            jwk = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return (null, "VAPID_PRIVATE_JWK が JSON として読めません");
        }
        string? Field(string name) =>
            jwk.ValueKind == JsonValueKind.Object && jwk.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static bool Ok(string? v, int bytes) => v is not null && IsB64Url(v) && FromB64Url(v).Length == bytes;
        var (x, y, d) = (Field("x"), Field("y"), Field("d"));
        if (Field("kty") != "EC" || Field("crv") != "P-256" || !Ok(x, 32) || !Ok(y, 32) || !Ok(d, 32))
            return (null, "VAPID_PRIVATE_JWK が P-256 の秘密鍵 (kty EC・crv P-256・x・y・d) ではありません");
        var subjectRaw = env("VAPID_SUBJECT")?.Trim() is { Length: > 0 } s ? s : env("PUBLIC_URL")?.Trim() ?? "";
        var subject = subjectRaw.TrimEnd('/');
        if (!subject.StartsWith("https://", StringComparison.Ordinal) && !subject.StartsWith("mailto:", StringComparison.Ordinal))
            return (null, "VAPID_SUBJECT (無ければ PUBLIC_URL) に https の URL か mailto: を入れてください");
        byte[] pub = [0x04, .. FromB64Url(x!), .. FromB64Url(y!)];
        return (new VapidKey(d!, x!, y!, B64Url(pub), subject), null);
    }

    /// <summary>ブラウザの PushSubscription.toJSON() を確かめる。おかしければ null</summary>
    public static Subscription? ParseSubscription(JsonElement? input)
    {
        if (input is not { ValueKind: JsonValueKind.Object } o) return null;
        if (!o.TryGetProperty("endpoint", out var ep) || ep.ValueKind != JsonValueKind.String) return null;
        var endpoint = ep.GetString()!;
        if (endpoint.Length > 1024 || !PushPrefsJson.PushEndpointOk(endpoint)) return null;
        string? Key(string name) =>
            o.TryGetProperty("keys", out var k) && k.ValueKind == JsonValueKind.Object && k.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;
        var (p256dh, auth) = (Key("p256dh"), Key("auth"));
        if (p256dh is null || auth is null || !IsB64Url(p256dh) || !IsB64Url(auth)) return null;
        // 鍵は P-256 の非圧縮の点 (65 バイト) と、16 バイトの auth
        if (FromB64Url(p256dh).Length != 65 || FromB64Url(auth).Length != 16) return null;
        return new Subscription(endpoint, p256dh, auth);
    }

    /// <summary>通知の中身の JSON</summary>
    public static byte[] PayloadJson(PushPayload p)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Json.Options.Encoder }))
        {
            w.WriteStartObject();
            w.WriteString("title", p.Title);
            w.WriteString("body", p.Body);
            w.WriteString("tag", p.Tag);
            w.WriteString("url", p.Url);
            w.WriteBoolean("renotify", p.Renotify);
            w.WriteBoolean("sticky", p.Sticky);
            w.WritePropertyName("timestamp");
            Json.WriteNumber(w, p.Timestamp);
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    /// <summary>送れなかった理由。例外の文には URL が入りうるので、決まった言葉とソケットのエラーの名前だけにする</summary>
    public static string Failure(Exception error)
    {
        if (error is TimeoutException or OperationCanceledException) return "時間切れです";
        for (Exception? e = error; e is not null; e = e.InnerException)
            if (e is SocketException s) return $"つながりませんでした ({s.SocketErrorCode})";
        return "つながりませんでした";
    }
}

public sealed class Pusher
{
    /// <summary>1 人が持てる購読の数 (ブラウザ・端末の数)</summary>
    public const int MaxPerUser = 20;

    readonly Database db;
    readonly HttpClient http;
    readonly Func<long> now;
    readonly SentLog log = new("push_log");
    /// <summary>送る形に直す (公開モード)。null なら送らない</summary>
    readonly Func<Notice, Notice?> shape;
    /// <summary>断られ続けている購読を消すか (公開モード)</summary>
    readonly bool tidy;

    /// <summary>
    /// 同時に送る数。配信サービスへは HTTP/2 にまとめるので、接続は数本で済む
    /// </summary>
    const int AtOnce = 256;
    /// <summary>続報が前の報の返事を待つ長さ (前の報を送り始めてから)。過ぎたら、順が入れ替わることがあっても遅らせずに送る</summary>
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);
    /// <summary>1 度に条件を見る購読の数 (DB を続けて握らず、受信や画面を待たせない)</summary>
    const int PlanAtOnce = 200;

    /// <summary>送る順番を待つ 1 件</summary>
    sealed class Slot(Job<StoredSubscription> job, int lane)
    {
        public (string Endpoint, string Tag) Key { get; } = (job.Target.Endpoint, job.Notice.Tag);
        public int Lane { get; } = lane;
        /// <summary>前の報の返事を待っている (まだ並べていない)</summary>
        public bool Held { get; set; }
        /// <summary>送り始めたとき</summary>
        public long Started { get; set; }
        public Job<StoredSubscription> Job { get; set; } = job;
        public TaskCompletionSource<string> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly Lock gate = new();
    /// <summary>条件を見る列と、送る順番。0 は緊急地震速報と津波、1 はほか。1 は 0 が空のときだけ進む</summary>
    readonly Task[] planning = [Task.CompletedTask, Task.CompletedTask];
    readonly Queue<Slot>[] waiting = [new(), new()];
    /// <summary>まだ送っていないもの (続報が来たら中身を差し替える)</summary>
    readonly Dictionary<(string Endpoint, string Tag), Slot> pending = [];
    /// <summary>いま送っているもの (最後に送り始めた報)。同時に送ると、前の報が後から届いて新しい報を置き換えることがあるので、続報は返事を待つ</summary>
    readonly Dictionary<(string Endpoint, string Tag), Slot> sending = [];
    int working;
    /// <summary>VAPID の署名。配信サービスごとに 1 時間使い回す</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Until, string Value)> signed = new();

    public VapidKey Vapid { get; }
    /// <summary>続報を待たせる長さを測る時計</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    /// <summary>1 つ送り終えた (結果は <see cref="HandleAsync"/> と同じ)</summary>
    public Action<Notice, string>? Delivered { get; init; }

    public Pusher(Database db, VapidKey vapid, HttpClient http, Func<long>? now = null, Func<Notice, Notice?>? shape = null)
    {
        this.shape = shape ?? (static n => n);
        tidy = shape is not null;
        this.db = db;
        Vapid = vapid;
        this.http = http;
        this.now = now ?? ((Func<long>)(static () => Time.NowMs()));
    }

    /// <summary>
    /// 登録・更新。同じ endpoint を別の人が登録したら、その人のものにする (同じブラウザでログインし直した)。
    /// 奪えないよう、前の登録と鍵が同じ (その購読を持つブラウザ) ときだけで、違えば "other"
    /// </summary>
    public string Save(string subject, Subscription sub, PushPrefs prefs, string label)
    {
        var at = now();
        return db.Use(c =>
        {
            using var tx = c.BeginTransaction();
            var mine = Sql.Texts(c, "SELECT endpoint FROM push_subscriptions WHERE subject = ?", subject);
            if (mine.Count >= MaxPerUser && !mine.Contains(sub.Endpoint))
            {
                tx.Commit();
                return "full";
            }
            var before = Sql.Rows(c, "SELECT subject, p256dh, auth FROM push_subscriptions WHERE endpoint = ?",
                r => (Subject: r.GetString(0), P256dh: r.GetString(1), Auth: r.GetString(2)), sub.Endpoint);
            var moved = before.Count > 0 && before[0].Subject != subject;
            if (moved && (before[0].P256dh != sub.P256dh || before[0].Auth != sub.Auth))
            {
                tx.Commit();
                return "other";
            }
            // 持ち主が替わるなら、前の人に送った控えとお出かけ先は捨てる。共用の人からなら、同じ人がログインしただけなので続ける
            if (moved && before[0].Subject != Trust.TrustedSubject)
            {
                Sql.Run(c, "DELETE FROM push_log WHERE endpoint = ?", sub.Endpoint);
                Sql.Run(c, "UPDATE push_subscriptions SET away = NULL, away_until = NULL WHERE endpoint = ?", sub.Endpoint);
            }
            Sql.Run(c, """
                INSERT INTO push_subscriptions (endpoint, subject, p256dh, auth, prefs, label, created_at, updated_at)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT (endpoint) DO UPDATE SET
                  subject = excluded.subject, p256dh = excluded.p256dh,
                  auth = excluded.auth, prefs = excluded.prefs, label = excluded.label,
                  updated_at = excluded.updated_at
                """, sub.Endpoint, subject, sub.P256dh, sub.Auth, PushPrefsJson.ToJson(prefs), label.Length > 80 ? label[..80] : label, at, at);
            tx.Commit();
            return "ok";
        });
    }

    /// <summary>その人の購読を消す。消したら true</summary>
    public bool Remove(string subject, string endpoint) =>
        db.Use(c => Sql.Run(c, "DELETE FROM push_subscriptions WHERE subject = ? AND endpoint = ?", subject, endpoint) > 0);

    static StoredSubscription FromRow(SqliteDataReader r) => new(
        r.GetString(r.GetOrdinal("endpoint")), r.GetString(r.GetOrdinal("p256dh")), r.GetString(r.GetOrdinal("auth")),
        r.GetString(r.GetOrdinal("subject")), PushPrefsJson.Normalize(r.GetString(r.GetOrdinal("prefs"))),
        r.GetString(r.GetOrdinal("label")), r.GetInt64(r.GetOrdinal("created_at")))
    {
        Refused = r["refused_at"] is long,
        Away = r["away"] is string away && r["away_until"] is long until && ReadAway(away) is { } place ? (place, until) : null,
    };

    static Home? ReadAway(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return PushPrefsJson.ReadPlace(doc.RootElement);
    }

    /// <summary>
    /// 自分の購読に、お出かけ先を付ける (null は外す)。期限は、サーバーの時計で次の朝 5 時より後にはしない。
    /// 前のお出かけ先に送った控えも消す。購読が無ければ false
    /// </summary>
    public bool SetAway(string subject, string endpoint, Home? place, long until = long.MaxValue) => db.Use(c =>
    {
        using var tx = c.BeginTransaction();
        string? json = null;
        if (place is not null)
        {
            using var ms = new MemoryStream();
            using (var w = new System.Text.Json.Utf8JsonWriter(ms, new() { Encoder = Json.Options.Encoder })) PushPrefsJson.WritePlace(w, place);
            json = Encoding.UTF8.GetString(ms.ToArray());
        }
        // 同じ所をもう一度送ったとき (購読の登録し直し・同じ所で足し直した) は、控えをそのままにして鳴らし直さない
        var same = json is not null && Sql.Texts(c, "SELECT away FROM push_subscriptions WHERE endpoint = ? AND subject = ? AND away_until > ?", endpoint, subject, now()).Contains(json);
        var ok = Sql.Run(c, "UPDATE push_subscriptions SET away = ?, away_until = ? WHERE endpoint = ? AND subject = ?",
            json, json is null ? null : Math.Min(until, AwayUntil(now())), endpoint, subject) > 0;
        if (ok && !same) ForgetAway(c, endpoint);
        tx.Commit();
        return ok;
    });

    /// <summary>お出かけ先の控えを消す (tag は Notify.PlaceKey の away)</summary>
    static void ForgetAway(SqliteConnection c, string endpoint) =>
        Sql.Run(c, "DELETE FROM push_log WHERE endpoint = ? AND (tag LIKE 'warning:away:%' OR tag LIKE '%:away')", endpoint);

    /// <summary>期限の過ぎたお出かけ先を消す (Receiver が 1 時間ごとに呼ぶ。判定は期限が過ぎたときから使わない)</summary>
    public int PruneAway() => db.Use(c =>
    {
        using var tx = c.BeginTransaction();
        var ended = Sql.Texts(c, "SELECT endpoint FROM push_subscriptions WHERE away_until <= ?", now());
        foreach (var ep in ended)
        {
            ForgetAway(c, ep);
            Sql.Run(c, "UPDATE push_subscriptions SET away = NULL, away_until = NULL WHERE endpoint = ?", ep);
        }
        tx.Commit();
        return ended.Count;
    });

    /// <summary>お出かけ先を消す時刻。次の朝 5 時 (日本時間)。3 時間も無ければ、その次の朝 (src/lib/push.ts の awayUntil と同じ)</summary>
    public static long AwayUntil(long now)
    {
        const long hour = 3_600_000, day = 24 * hour, shift = 9 * hour - 5 * hour;
        return (now + 3 * hour + shift + day - 1) / day * day - shift;
    }

    public List<StoredSubscription> List(string? subject = null) => db.Use(c => subject is null
        ? Sql.Rows(c, "SELECT * FROM push_subscriptions", FromRow)
        : Sql.Rows(c, "SELECT * FROM push_subscriptions WHERE subject = ? ORDER BY created_at", FromRow, subject));

    /// <summary>登録してあるか</summary>
    public bool Has(string endpoint) => db.Use(c => Sql.Texts(c, "SELECT endpoint FROM push_subscriptions WHERE endpoint = ?", endpoint).Count > 0);

    /// <summary>
    /// Broker から受けたイベントを、条件に合う購読に送る。呼ぶ側 (受信) は待たせない。鳴らすかどうかは受けた順に決めて控える
    /// (続報が続けて来ても、同じ事象で二重に鳴らさない)。返すのは全部送り終えたときの結果
    /// </summary>
    public async Task<string[]> HandleAsync(SonaeEvent e)
    {
        if (Notify.NoticeOf(e, now()) is not { } raw || shape(raw) is not { } n) return [];
        var lane = e.Type is "eew" or "tsunami" ? 0 : 1;
        Task<List<Task<string>>> plan;
        lock (gate) planning[lane] = plan = PlanAsync(planning[lane], n, lane);
        return await Task.WhenAll(await plan);
    }

    async Task<List<Task<string>>> PlanAsync(Task before, Notice n, int lane)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);
        var sends = new List<Task<string>>();
        for (var after = 0L; ;)
        {
            // 急ぐほうが条件を見終わるのを待つ
            if (lane == 1) await planning[0].ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            var page = db.Use(c => Sql.Rows(c, "SELECT rowid AS row, * FROM push_subscriptions WHERE rowid > ? ORDER BY rowid LIMIT ?",
                r => (Row: r.GetInt64(0), Sub: FromRow(r)), after, PlanAtOnce));
            if (page.Count == 0) return sends;
            after = page[^1].Row;
            var at = now();
            foreach (var j in log.PlanSends(db, n, page.Select(p => p.Sub), s => s.At(at), s => s.Endpoint, at)) sends.Add(Enqueue(j, lane));
        }
    }

    /// <summary>
    /// 送る順番に並べる。同じ事象の前の報がまだ並んでいたら、並べずに中身を差し替える。
    /// 前の報を送っている途中なら、返事が来るか (<see cref="Finish"/>) <see cref="Patience"/> が過ぎるまで並べない (送る枠は使わない)
    /// </summary>
    Task<string> Enqueue(Job<StoredSubscription> j, int lane)
    {
        var made = new Slot(j, lane);
        lock (gate)
        {
            if (pending.TryGetValue(made.Key, out var s))
            {
                s.Job = j.InsteadOf(s.Job);
                return s.Done.Task;
            }
            pending[made.Key] = made;
            if (sending.TryGetValue(made.Key, out var before) && Patience - Clock.GetElapsedTime(before.Started) is var left && left > TimeSpan.Zero)
            {
                made.Held = true;
                _ = ReleaseAsync(made, left);
            }
            else Queue(made);
            return made.Done.Task;
        }
    }

    /// <summary>並べる (gate を持って呼ぶ)</summary>
    void Queue(Slot s)
    {
        s.Held = false;
        waiting[s.Lane].Enqueue(s);
        if (working == AtOnce) return;
        working++;
        _ = Task.Run(WorkAsync);
    }

    async Task ReleaseAsync(Slot s, TimeSpan after)
    {
        await Task.Delay(after, Clock);
        lock (gate)
            if (s.Held) Queue(s);
    }

    async Task WorkAsync()
    {
        while (Next() is { } s)
        {
            var result = "error";
            try
            {
                var followed = false;
                try
                {
                    result = await DeliverAsync(s.Job);
                }
                finally
                {
                    followed = Finish(s, result);
                }
                // 送れなかったら控えを送る前に戻す (404・410 は購読ごと消えている)。続報が待っていたら、控えはその続報のもの
                if (!followed && result is not ("ok" or "gone")) log.UndoJob(db, s.Job.Target.Endpoint, s.Job);
                s.Done.SetResult(result);
            }
            catch (Exception err)
            {
                s.Done.SetException(err);
            }
            try
            {
                Delivered?.Invoke(s.Job.Notice, result);
            }
            catch (Exception err)
            {
                Console.Error.WriteLine($"[push] 結果を数えられませんでした: {err.Message}");
            }
        }
    }

    Slot? Next()
    {
        lock (gate)
        {
            if (!waiting[0].TryDequeue(out var s) && !waiting[1].TryDequeue(out s))
            {
                working--;
                return null;
            }
            pending.Remove(s.Key);
            sending[s.Key] = s;
            s.Started = Clock.GetTimestamp();
            return s;
        }
    }

    /// <summary>1 つ送り終えた。待っていた続報があれば並べる。続報があれば (返事を待たずに送った後でも) true を返す</summary>
    bool Finish(Slot s, string result)
    {
        lock (gate)
        {
            var last = sending.GetValueOrDefault(s.Key) == s;
            if (last) sending.Remove(s.Key);
            if (!(last ? pending : sending).TryGetValue(s.Key, out var next)) return false;
            // 届かなかった分は続報に引き継ぐ。ただし時間切れなどは届いていることもあるので、取消と解除は届いたものとして送る
            if (result == "dropped" || (result == "error" && !next.Job.Notice.Closing)) next.Job = next.Job.InsteadOf(s.Job);
            if (next.Held) Queue(next);
            return true;
        }
    }

    async Task<string> DeliverAsync(Job<StoredSubscription> j)
    {
        var (sub, n) = (j.Target, j.Notice);
        var left = n.Expires is { } until ? (int)Math.Ceiling((until - now()) / 1000) : n.Ttl;
        // 期限が過ぎたもの・知らせる前に取り消されたもの・並んでいる間に送るのを止めたものは送らない
        if (left <= 0 || shape(n) is null || (n.Closing && j.Members.All(m => m.Prev is null)))
            return "dropped";
        return await SendAsync(sub, Notify.PayloadOf(n, j.Renotify), Math.Min(left, n.Ttl), n.Urgency, SentLog.TopicOf(n.Tag));
    }

    string Authorization(string endpoint)
    {
        var at = now();
        var origin = WebUrl.Origin(endpoint) ?? "";
        if (signed.TryGetValue(origin, out var have) && have.Until > at) return have.Value;
        var made = WebPush.Authorization(Vapid, endpoint, at / 1000);
        if (signed.Count > 100) signed.Clear();
        signed[origin] = (at + 60 * 60_000, made);
        return made;
    }

    /// <summary>
    /// 断られ続けている購読を消すまでの日数と回数。公開モードだけ (家族用は「ほかのブラウザ」から解除する)
    /// </summary>
    const int RefusedDays = 30, RefusedTimes = 3;

    /// <summary>起動してから断られた購読と、配信サービスごとの最後に届いた時刻</summary>
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> refused = new();
    internal int RefusedCount => refused.Count;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> reached = new();

    /// <summary>配信サービスが受けた。断られた記録があれば戻す</summary>
    void Reached(Subscription sub)
    {
        reached[WebUrl.Origin(sub.Endpoint) ?? ""] = now();
        if (refused.TryRemove(sub.Endpoint, out _) || sub is StoredSubscription { Refused: true })
            db.Use(c => Sql.Run(c, "UPDATE push_subscriptions SET refused_at = NULL, refused = 0 WHERE endpoint = ?", sub.Endpoint));
    }

    /// <summary>
    /// 配信サービスがこの購読を断った。30 日の間、送るたびに断られていたら消す。配信サービスの障害や鍵の間違いで大勢を消さないよう、
    /// 5xx・429・つながらないときは数えず、消すのは同じ配信サービスのほかの購読に 1 日以内に届いているときだけ
    /// </summary>
    void Refuse(Subscription sub)
    {
        var at = now();
        var alive = reached.TryGetValue(WebUrl.Origin(sub.Endpoint) ?? "", out var last) && at - last < 24 * 60 * 60_000;
        var gone = db.Use(c =>
        {
            // 預かっていない宛先 (登録の前の試しの通知) は数えない
            if (Sql.Run(c, "UPDATE push_subscriptions SET refused_at = coalesce(refused_at, ?), refused = refused + 1 WHERE endpoint = ?", at, sub.Endpoint) == 0) return 0;
            refused[sub.Endpoint] = 0;
            return alive ? Sql.Run(c, "DELETE FROM push_subscriptions WHERE endpoint = ? AND refused >= ? AND refused_at <= ?",
                sub.Endpoint, RefusedTimes, at - RefusedDays * 24L * 60 * 60_000) : 0;
        });
        if (gone == 0) return;
        refused.TryRemove(sub.Endpoint, out _);
        Console.WriteLine($"[push] {RefusedDays} 日の間届かなかった購読を消しました");
    }

    /// <summary>1 つの購読に送る。404・410 なら購読を消す。結果は ok / gone / error</summary>
    public async Task<string> SendAsync(Subscription sub, PushPayload payload, int ttl, string urgency, string? topic = null)
    {
        var host = Uri.TryCreate(sub.Endpoint, UriKind.Absolute, out var u) ? u.Host : "";
        try
        {
            // RFC 8291 (aes128gcm) で暗号化し、RFC 8292 (VAPID) の署名を付ける
            var body = WebPush.Encrypt(WebPush.FromB64Url(sub.P256dh), WebPush.FromB64Url(sub.Auth), WebPush.PayloadJson(payload));
            using var req = new HttpRequestMessage(HttpMethod.Post, sub.Endpoint) { Content = new ByteArrayContent(body), Version = HttpVersion.Version20 };
            req.Headers.TryAddWithoutValidation("authorization", Authorization(sub.Endpoint));
            req.Headers.TryAddWithoutValidation("ttl", JsNumber.Text(ttl > 0 ? ttl : 60));
            req.Headers.TryAddWithoutValidation("urgency", urgency);
            if (topic is { Length: > 0 }) req.Headers.TryAddWithoutValidation("topic", topic);
            req.Content.Headers.ContentEncoding.Add("aes128gcm");
            req.Content.Headers.ContentLength = body.Length;
            req.Content.Headers.ContentType = new("application/octet-stream");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            // 受け付けた配信サービスの外へ転送させない (転送は追わず、失敗として扱う。HttpClient の側で切ってある)
            using var res = await http.SendAsync(req, cts.Token);
            if (res.IsSuccessStatusCode)
            {
                if (tidy) Reached(sub);
                return "ok";
            }
            if (res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                db.Use(c => Sql.Run(c, "DELETE FROM push_subscriptions WHERE endpoint = ?", sub.Endpoint));
                Console.WriteLine($"[push] 購読が切れていたので消しました ({host}, {(int)res.StatusCode})");
                return "gone";
            }
            if (tidy && (int)res.StatusCode is >= 400 and < 500 and not 429) Refuse(sub);
            var text = await res.Content.ReadAsStringAsync(cts.Token);
            Console.Error.WriteLine($"[push] 送れませんでした ({host}, {(int)res.StatusCode}): {(text.Length > 200 ? text[..200] : text)}");
            return "error";
        }
        catch (Exception err)
        {
            Console.Error.WriteLine($"[push] 送れませんでした ({host}): {WebPush.Failure(err)}");
            return "error";
        }
    }

    /// <summary>古い控えを捨てる</summary>
    public int Prune(int days = SentLog.Days) => log.Prune(db, now() - days * 24L * 60 * 60_000);
}
