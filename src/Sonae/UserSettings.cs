using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Sonae.Model;
using HttpError = Sonae.PushRoutes.HttpError;

namespace Sonae;

/// <summary>その人の端末どうしでそろえる設定。通知の条件 (住んでいる地域と範囲) と、一覧に出す種類 (null はすべて)</summary>
public sealed record SharedSettings(PushPrefs Prefs, string? Only, long Rev);

/// <summary>
/// 端末から来た変更。無い項目は変えない。Age は替えてからの時間 (ミリ秒。端末の時計のずれを持ち込まない)。
/// Create は初めてそろえるとき。Endpoint はこのブラウザの Web Push の購読 (あれば条件をそろえた設定に合わせる)
/// </summary>
public sealed record SettingsChange
{
    public bool Create { get; init; }
    public string? Endpoint { get; init; }
    public (Home? Value, long Age)? Home { get; init; }
    /// <summary>住んでいる地域のほかに登録した地域 (並びごと)</summary>
    public (IReadOnlyList<Home> Value, long Age)? Places { get; init; }
    /// <summary>地域のほかの条件 (範囲と震度)</summary>
    public (PushPrefs Value, long Age)? Scopes { get; init; }
    public (string? Value, long Age)? Only { get; init; }
}

/// <summary>
/// ログインした人の端末どうしでそろえる設定 (docs/design.md の 2.4 の「端末どうしでそろえる」)。持つのは subject と設定だけ。
/// 項目 (住んでいる地域・ほかの地域・範囲・一覧の種類) ごとに、後から替えたほうが勝つ。替わったら、開いている端末 (SSE) に知らせ、
/// 前の設定と同じ条件だった Web Push の購読も替える (まだそろえていない端末の、違う条件の購読は触らない)
/// </summary>
public sealed class UserSettings(Database db, TimeProvider time)
{
    /// <summary>使わなければ消すまで。ログインの控え (Sessions.Ttl) と同じ 180 日</summary>
    const long TtlMs = Sessions.Ttl * 1000;
    const long DayMs = 24L * 60 * 60 * 1000;

    /// <summary>書いて知らせるのと、つないでいまの姿を送るのを、入れ違わせない</summary>
    readonly Lock gate = new();
    readonly List<(string Subject, Action<string> Send)> open = [];

    long Now => time.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>端末が「前と同じ人か」を見分ける印 (sub そのものは端末に覚えさせない)</summary>
    public static string WhoOf(string subject) => Sessions.HashOf(subject)[..16];

    sealed record Row(PushPrefs Prefs, string? Only, long HomeAt, long PlacesAt, long ScopesAt, long OnlyAt, long Rev)
    {
        public SharedSettings Shared => new(Prefs, Only, Rev);
    }

    static Row? Read(SqliteConnection c, string subject) => Sql.Rows(c,
        "SELECT prefs, list_only, home_at, places_at, scopes_at, only_at, rev FROM user_settings WHERE subject = ?",
        r => new Row(PushPrefsJson.Normalize(r.GetString(0)), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6)),
        subject).FirstOrDefault();

    public SharedSettings? Get(string subject) => db.Use(c => Read(c, subject))?.Shared;

    /// <summary>
    /// 変更を入れ、いまの設定を返す。まだ無いときは、初めて (Create) なら作り、そうでなければ作らずに null (消された)。
    /// 初めてのはずが、もうあれば (ほかの端末が先に作った) 何も変えずにそれを返す
    /// </summary>
    public SharedSettings? Put(string subject, SettingsChange change)
    {
        lock (gate)
        {
            var now = Now;
            var (before, after) = db.Use(c =>
            {
                using var tx = c.BeginTransaction();
                var old = Read(c, subject);
                if ((old is null) != change.Create) return (old, old);
                var next = Merge(old ?? new Row(PushPrefs.Default, null, 0, 0, 0, 0, now - 1), change, now);
                if (old is not null && next.Only == old.Only && PushPrefsJson.ToJson(next.Prefs) == PushPrefsJson.ToJson(old.Prefs))
                    next = next with { Rev = old.Rev };
                Sql.Run(c, """
                    INSERT INTO user_settings (subject, prefs, list_only, home_at, places_at, scopes_at, only_at, rev, used_at)
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
                    ON CONFLICT (subject) DO UPDATE SET prefs = excluded.prefs, list_only = excluded.list_only,
                      home_at = excluded.home_at, places_at = excluded.places_at, scopes_at = excluded.scopes_at, only_at = excluded.only_at,
                      rev = excluded.rev, used_at = excluded.used_at
                    """, subject, PushPrefsJson.ToJson(next.Prefs), next.Only, next.HomeAt, next.PlacesAt, next.ScopesAt, next.OnlyAt, next.Rev, now);
                Follow(c, subject, old, next, change.Endpoint, now);
                tx.Commit();
                return (old, next);
            });
            if (after is not null && after.Rev != before?.Rev) Tell(subject, after.Shared);
            return after?.Shared;
        }
    }

    /// <summary>項目ごとに、替えた時刻が新しければ入れる</summary>
    static Row Merge(Row row, SettingsChange change, long now)
    {
        long At(long age) => now - Math.Clamp(age, 0, now);
        var next = row with { Rev = row.Rev + 1 };
        if (change.Home is { } h && At(h.Age) >= row.HomeAt)
            next = next with { Prefs = next.Prefs with { Home = h.Value }, HomeAt = At(h.Age) };
        if (change.Places is { } p && At(p.Age) >= row.PlacesAt)
            next = next with { Prefs = next.Prefs with { Places = p.Value }, PlacesAt = At(p.Age) };
        // 住んでいる地域と重なったほかの地域は外す
        if (next.Prefs.Places.Any(x => x.Code == next.Prefs.Home?.Code))
            next = next with { Prefs = next.Prefs with { Places = [.. next.Prefs.Places.Where(x => x.Code != next.Prefs.Home?.Code)] } };
        if (change.Scopes is { } s && At(s.Age) >= row.ScopesAt)
            next = next with { Prefs = s.Value with { Home = next.Prefs.Home, Places = next.Prefs.Places }, ScopesAt = At(s.Age) };
        if (change.Only is { } o && At(o.Age) >= row.OnlyAt)
            next = next with { Only = o.Value, OnlyAt = At(o.Age) };
        return next;
    }

    /// <summary>
    /// Web Push の購読の条件を替える。替えるのは、前の設定と同じ条件だった購読と、送ってきたブラウザの購読 (endpoint) だけ。
    /// 違う条件の購読は、まだそろえていない端末のもの (どちらを使うかを、その端末で人が選ぶ)
    /// </summary>
    static void Follow(SqliteConnection c, string subject, Row? old, Row next, string? endpoint, long now)
    {
        var (from, to) = (old is null ? null : PushPrefsJson.ToJson(old.Prefs), PushPrefsJson.ToJson(next.Prefs));
        foreach (var (ep, raw) in Sql.Rows(c, "SELECT endpoint, prefs FROM push_subscriptions WHERE subject = ?", r => (r.GetString(0), r.GetString(1)), subject))
        {
            var prefs = PushPrefsJson.ToJson(PushPrefsJson.Normalize(raw));
            if (prefs != to && (prefs == from || ep == endpoint))
                Sql.Run(c, "UPDATE push_subscriptions SET prefs = ?, updated_at = ? WHERE endpoint = ?", to, now, ep);
        }
    }

    /// <summary>
    /// 共用の人 (信頼するネットワーク) として登録したブラウザの購読を、ログインした人に移す。移したら true。
    /// そのブラウザだけが知る鍵まで同じものだけ。そろえた設定があれば条件を合わせ、控えとお出かけ先は続ける
    /// </summary>
    public bool Adopt(string subject, Subscription sub)
    {
        lock (gate)
        {
            return db.Use(c =>
            {
                using var tx = c.BeginTransaction();
                var now = Now;
                var moved = Sql.Run(c, """
                    UPDATE push_subscriptions SET subject = ?, updated_at = ?
                    WHERE endpoint = ? AND p256dh = ? AND auth = ? AND subject = ?
                      AND (SELECT count(*) FROM push_subscriptions WHERE subject = ?) < ?
                    """, subject, now, sub.Endpoint, sub.P256dh, sub.Auth, Trust.TrustedSubject, subject, Pusher.MaxPerUser) > 0;
                if (moved && Read(c, subject) is { } row) Follow(c, subject, row, row, sub.Endpoint, now);
                tx.Commit();
                return moved;
            });
        }
    }

    /// <summary>その人の設定を消し、開いている端末に知らせる。端末の設定と、購読の条件はそのまま</summary>
    public void Remove(string subject)
    {
        lock (gate)
        {
            db.Use(c => Sql.Run(c, "DELETE FROM user_settings WHERE subject = ?", subject));
            Tell(subject, null);
        }
    }

    /// <summary>使わなくなった人の設定を捨てる (Receiver が 1 時間ごとに呼ぶ)</summary>
    public int Prune()
    {
        lock (gate) return db.Use(c => Sql.Run(c, "DELETE FROM user_settings WHERE used_at < ?", Now - TtlMs));
    }

    /// <summary>その人の画面をつなぐ。いまの設定を送り、替わるたびに送る。使った日も控える。やめる関数を返す</summary>
    public Action Connect(string subject, Action<string> send)
    {
        lock (gate)
        {
            var now = Now;
            db.Use(c => Sql.Run(c, "UPDATE user_settings SET used_at = ? WHERE subject = ? AND used_at < ?", now, subject, now - DayMs));
            // 読めなければ、一覧に足さずに投げる (やめる関数を渡せないので、足すと残り続ける)
            var frame = Frame(subject, Get(subject));
            var entry = (subject, send);
            open.Add(entry);
            send(frame);
            return () =>
            {
                lock (gate) open.Remove(entry);
            };
        }
    }

    void Tell(string subject, SharedSettings? s)
    {
        var frame = Frame(subject, s);
        foreach (var o in open.Where(o => o.Subject == subject))
        {
            // もう書いた後なので、1 つに送れなくても、ほかの端末と書いた人への答えは続ける
            try
            {
                o.Send(frame);
            }
            catch (Exception err)
            {
                Console.Error.WriteLine($"[settings] 知らせられませんでした: {err.Message}");
            }
        }
    }

    /// <summary>つないでいる画面の数</summary>
    public int Size
    {
        get
        {
            lock (gate) return open.Count;
        }
    }

    static string Frame(string subject, SharedSettings? s) => Sse.Frame(ToJson(subject, s), "settings");

    /// <summary>{ who, settings: { prefs, only, rev } | null }</summary>
    public static string ToJson(string subject, SharedSettings? s)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Json.Options.Encoder }))
        {
            w.WriteStartObject();
            w.WriteString("who", WhoOf(subject));
            if (s is null) w.WriteNull("settings");
            else
            {
                w.WriteStartObject("settings");
                w.WritePropertyName("prefs");
                PushPrefsJson.Write(w, s.Prefs);
                w.WriteString("only", s.Only);
                w.WriteNumber("rev", s.Rev);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    // --- /api/settings (読むのは SSE の event: settings。ここは書くだけ) ---

    public static readonly (string Path, string[] Methods)[] Routes = [("/api/settings", ["PUT", "DELETE"]), ("/api/settings/push", ["PUT"])];

    public static void Map(WebApplication app)
    {
        app.MapMethods("/api/settings", ["PUT"], (HttpContext http, UserSettings s) => PushRoutes.Handle(http, () => PutRoute(http, s)));
        app.MapMethods("/api/settings", ["DELETE"], (HttpContext http, UserSettings s) => PushRoutes.Handle(http, () => DeleteRoute(http, s)));
        app.MapMethods("/api/settings", ["GET", "HEAD", "POST", "PATCH", "OPTIONS"], (HttpContext http) =>
            App.Text(http, 405, $"{http.Request.Method} method not allowed", ("allow", "PUT, DELETE")));
        app.MapMethods("/api/settings/push", ["PUT"], (HttpContext http, UserSettings s) => PushRoutes.Handle(http, () => AdoptRoute(http, s)));
        app.MapMethods("/api/settings/push", ["GET", "HEAD", "POST", "PATCH", "DELETE", "OPTIONS"], (HttpContext http) =>
            App.Text(http, 405, $"{http.Request.Method} method not allowed", ("allow", "PUT")));
    }

    /// <summary>
    /// 設定をそろえてよい人の subject と本文。1 人と決まらない人 (信頼するネットワークから来た人) は 404。
    /// 画面が思っている人 (who) と違えば 409 (同じブラウザの別のタブで、別の人がログインした)
    /// </summary>
    static async Task<(string Subject, JsonElement Body)> Asked(HttpContext http)
    {
        if (http.Items[typeof(User)] is not User { Account: true } user) throw new HttpError(404, "ログインしていないので、設定はこの端末だけです");
        var b = await PushRoutes.JsonBody(http, true);
        if (Text(b, "who") != WhoOf(user.Subject)) throw new HttpError(409, "ログインしている人が替わりました");
        return (user.Subject, b);
    }

    static string? Text(JsonElement o, string name) => PushRoutes.Prop(o, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    static Task Reply(HttpContext http, string subject, SharedSettings? s) =>
        PushRoutes.Json(http, w => w.WriteRawValue(ToJson(subject, s), skipInputValidation: true), 200, ("cache-control", "no-store"));

    /// <summary>{ who, create?, endpoint?, changes: { home?, places?, scopes?, only? }, age: { 同じ名前 } }。いまの設定を返す</summary>
    static async Task PutRoute(HttpContext http, UserSettings s)
    {
        var (subject, b) = await Asked(http);
        await Reply(http, subject, s.Put(subject, ReadChange(b)));
    }

    /// <summary>{ who, subscription: PushSubscription.toJSON() }。{ moved } を返す</summary>
    static async Task AdoptRoute(HttpContext http, UserSettings s)
    {
        var (subject, b) = await Asked(http);
        var sub = WebPush.ParseSubscription(PushRoutes.Prop(b, "subscription")) ?? throw new HttpError(400, "購読を読めません");
        var moved = s.Adopt(subject, sub);
        await PushRoutes.Json(http, w =>
        {
            w.WriteStartObject();
            w.WriteBoolean("moved", moved);
            w.WriteEndObject();
        });
    }

    static async Task DeleteRoute(HttpContext http, UserSettings s)
    {
        var (subject, _) = await Asked(http);
        s.Remove(subject);
        await Reply(http, subject, null);
    }

    /// <summary>本文を読む。読めない地域や種類は 400 (「選ばない」と取り違えて消さない)</summary>
    static SettingsChange ReadChange(JsonElement b)
    {
        var changes = PushRoutes.Prop(b, "changes") ?? default;
        var ages = PushRoutes.Prop(b, "age") ?? default;
        // 無いか読めなければ断る (0 とみなすと、古い変更が必ず勝つ)
        long Age(string name) => PushRoutes.Prop(ages, name) is { ValueKind: JsonValueKind.Number } n && n.GetDouble() is >= 0 and < 1e15 and var ms
            ? (long)ms
            : throw new HttpError(400, "いつ替えたかを読めません");
        var change = new SettingsChange
        {
            Create = PushRoutes.Prop(b, "create") is { ValueKind: JsonValueKind.True },
            Endpoint = Text(b, "endpoint"),
        };
        if (PushRoutes.Prop(changes, "home") is { } home)
        {
            var value = PushPrefsJson.Normalize(changes).Home;
            if (value is null && home.ValueKind != JsonValueKind.Null) throw new HttpError(400, "住んでいる地域を読めません");
            change = change with { Home = (value, Age("home")) };
        }
        if (PushRoutes.Prop(changes, "places") is { } places)
        {
            if (places.ValueKind != JsonValueKind.Array) throw new HttpError(400, "ほかの地域を読めません");
            change = change with { Places = (PushPrefsJson.Normalize(changes).Places, Age("places")) };
        }
        if (PushRoutes.Prop(changes, "scopes") is { } scopes)
        {
            if (scopes.ValueKind != JsonValueKind.Object) throw new HttpError(400, "知らせる範囲を読めません");
            change = change with { Scopes = (PushPrefsJson.Normalize(scopes), Age("scopes")) };
        }
        if (PushRoutes.Prop(changes, "only") is { } only)
        {
            var kind = only.ValueKind == JsonValueKind.String ? only.GetString() : null;
            if (only.ValueKind != JsonValueKind.Null && !Format.Kinds.Any(k => k.Kind == kind)) throw new HttpError(400, "一覧の種類を読めません");
            change = change with { Only = (kind, Age("only")) };
        }
        return change;
    }
}
