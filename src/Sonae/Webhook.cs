using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

// Webhook の送り手と、送り先の保存 (docs/design.md の 2.4、運用は docs/push.md)。
// Discord や Slack の Incoming Webhook へ、Web Push と同じ報を同じ見出しと本文で送る。
// - 鳴らすかどうかは Web Push と同じ判定と控え (PlanSends)。条件は行ごとに持ち、条件を変えるとその人の全部を替える
// - URL は秘密 (知っていれば誰でも投稿できる)。画面にも記録にもホストだけを出す。送れなかった理由も HTTP の状態か決まった言葉だけ
// - 宛先のアドレスは縛らない (家の中の Home Assistant など)。代わりにリダイレクトは追わず、相手の本文は読まずに捨てる
// - 送るのは待たない。10 秒で切る。送り直しもしない

/// <summary>Webhook の送り先。URL は秘密 (画面と記録には <see cref="Webhooks.HostOf"/> だけ)</summary>
public sealed record Webhook(long Id, string Subject, string Url, PushPrefs Prefs, long CreatedAt, string? LastStatus, long? LastSentAt);

/// <summary>機械が読むイベントの中身 (denpa が緊急地震速報で局を切り替えるのに使う)。kind・cancelled は緊急地震速報だけ</summary>
public sealed record WebhookEvent(string Type, string? Kind, bool? Cancelled, bool Matched);

public sealed partial class Webhooks
{
    /// <summary>1 人が持てる Webhook の数</summary>
    public const int Max = 10;
    /// <summary>URL の長さの上限</summary>
    const int MaxUrl = 2048;
    /// <summary>Discord の content の上限 (字数)</summary>
    public const int DiscordContentLimit = 2000;

    /// <summary>送り先にできる URL か。http か https で、ホストがあり、長すぎないもの</summary>
    public static bool ValidUrl(string raw) =>
        raw.Length <= MaxUrl && Uri.TryCreate(raw, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0;

    /// <summary>画面と記録に出す送り先。ホストだけ (パスとクエリ、ユーザー情報は秘密を含みうる)</summary>
    public static string HostOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return "(読めない URL)";
        var host = u.HostNameType == UriHostNameType.IPv6 ? $"[{u.IdnHost.Trim('[', ']')}]" : u.IdnHost;
        return u.IsDefaultPort || u.Port < 0 ? host : $"{host}:{u.Port.ToString(CultureInfo.InvariantCulture)}";
    }

    [GeneratedRegex(@"^(?:(?:ptb|canary)\.)?discord(?:app)?\.com\z")]
    private static partial Regex DiscordHost();

    [GeneratedRegex(@"^/api(?:/v[0-9]+)?/webhooks/[^/]+/[^/]+/?\z")]
    private static partial Regex DiscordPath();

    /// <summary>Discord の Webhook の URL か (本文を content で受ける。末尾が /slack のものは Slack と同じ形式で送る)</summary>
    public static bool Discord(string raw) =>
        Uri.TryCreate(raw, UriKind.Absolute, out var u) && DiscordHost().IsMatch(u.IdnHost) && DiscordPath().IsMatch(u.AbsolutePath);

    /// <summary>Slack の Incoming Webhook の URL か</summary>
    public static bool Slack(string raw) => Uri.TryCreate(raw, UriKind.Absolute, out var u) && u.IdnHost == "hooks.slack.com";

    /// <summary>Slack の text で、そのままだと書式として読まれる字を逃がす</summary>
    static string SlackEscape(string s) => s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>
    /// 人が読む本文。見出し・本文と、押すと開く画面の URL (PUBLIC_URL があるときだけ)。
    /// Discord と Slack では URL を &lt;...&gt; で囲む (Discord はリンクの見本を出さない、Slack はリンクとして読む)
    /// </summary>
    public static string TextOf(PushPayload payload, string url, string? origin)
    {
        var link = origin is { Length: > 0 } ? $"{origin}{payload.Url}" : "";
        if (Slack(url))
        {
            var s = new List<string> { SlackEscape(payload.Title), SlackEscape(payload.Body) };
            if (link.Length > 0) s.Add($"<{link}>");
            return string.Join('\n', s);
        }
        var lines = new List<string> { payload.Title, payload.Body };
        if (link.Length > 0) lines.Add(Discord(url) ? $"<{link}>" : link);
        return string.Join('\n', lines);
    }

    /// <summary>送ると決めた通知と、その送り先の条件から、機械が読むイベントの中身を作る</summary>
    public static WebhookEvent EventOf(Notice n, PushPrefs prefs)
    {
        var matched = Notify.Matches(n, prefs);
        return n.Event.Data is Eew e ? new WebhookEvent(n.Event.Type, e.Kind, e.Cancelled, matched) : new WebhookEvent(n.Event.Type, null, null, matched);
    }

    /// <summary>
    /// 送る本文 (JSON)。Discord は content だけで、上限を超えたら切り詰め、メンションは全部切る。
    /// ほかの送り先は、Slack が読む text と機械が読む項目を一緒に送る。event は報から送るときだけ
    /// </summary>
    public static string BodyOf(string url, PushPayload payload, string? origin, long sentAt, WebhookEvent? ev = null)
    {
        var text = TextOf(payload, url, origin);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Json.Options.Encoder }))
        {
            w.WriteStartObject();
            if (Discord(url))
            {
                // 字 (コードポイント) で数えて切る (サロゲートペアの途中で切らない)
                var runes = text.EnumerateRunes().ToList();
                var content = runes.Count > DiscordContentLimit ? string.Concat(runes.Take(DiscordContentLimit - 1).Select(r => r.ToString())) + "…" : text;
                w.WriteString("content", content);
                w.WriteStartObject("allowed_mentions");
                w.WriteStartArray("parse");
                w.WriteEndArray();
                w.WriteEndObject();
            }
            else
            {
                w.WriteString("text", text);
                w.WriteString("title", payload.Title);
                w.WriteString("body", payload.Body);
                w.WriteString("tag", payload.Tag);
                w.WriteString("url", origin is { Length: > 0 } ? $"{origin}{payload.Url}" : payload.Url);
                w.WriteString("timestamp", Time.Iso((long)payload.Timestamp));
                w.WriteString("sentAt", Time.Iso(sentAt));
                if (ev is not null)
                {
                    w.WriteStartObject("event");
                    w.WriteString("type", ev.Type);
                    if (ev.Kind is not null) w.WriteString("kind", ev.Kind);
                    if (ev.Cancelled is { } c) w.WriteBoolean("cancelled", c);
                    w.WriteBoolean("matched", ev.Matched);
                    w.WriteEndObject();
                }
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    readonly Database db;
    readonly HttpClient http;
    readonly Func<long> now;
    readonly string? origin;
    readonly SentLog log = new("webhook_log");

    public Webhooks(Database db, HttpClient http, string? origin = null, Func<long>? now = null)
    {
        this.db = db;
        this.http = http;
        this.origin = origin;
        this.now = now ?? ((Func<long>)(static () => Time.NowMs()));
    }

    /// <summary>足す。足した id、数の上限なら null</summary>
    public long? Add(string subject, string url, PushPrefs prefs)
    {
        var at = now();
        return db.Use(c =>
        {
            using var tx = c.BeginTransaction();
            var n = Convert.ToInt64(Sql.Scalar(c, "SELECT COUNT(*) AS n FROM webhooks WHERE subject = ?", subject) ?? 0L, CultureInfo.InvariantCulture);
            if (n >= Max)
            {
                tx.Commit();
                return (long?)null;
            }
            Sql.Run(c, "INSERT INTO webhooks (subject, url, prefs, created_at, updated_at) VALUES (?, ?, ?, ?, ?)", subject, url, PushPrefsJson.ToJson(prefs), at, at);
            var id = Convert.ToInt64(Sql.Scalar(c, "SELECT last_insert_rowid()"), CultureInfo.InvariantCulture);
            tx.Commit();
            return id;
        });
    }

    /// <summary>その人の Webhook を消す。消したら true</summary>
    public bool Remove(string subject, long id) => db.Use(c => Sql.Run(c, "DELETE FROM webhooks WHERE subject = ? AND id = ?", subject, id) > 0);

    /// <summary>その人の Webhook 全部の条件を替える (「通知」の条件を変えたとき)。替えた数を返す</summary>
    public int SetPrefs(string subject, PushPrefs prefs) =>
        db.Use(c => Sql.Run(c, "UPDATE webhooks SET prefs = ?, updated_at = ? WHERE subject = ?", PushPrefsJson.ToJson(prefs), now(), subject));

    static Webhook FromRow(SqliteDataReader r)
    {
        var status = r.GetOrdinal("last_status");
        var sent = r.GetOrdinal("last_sent_at");
        return new Webhook(r.GetInt64(r.GetOrdinal("id")), r.GetString(r.GetOrdinal("subject")), r.GetString(r.GetOrdinal("url")),
            PushPrefsJson.Normalize(r.GetString(r.GetOrdinal("prefs"))), r.GetInt64(r.GetOrdinal("created_at")),
            r.IsDBNull(status) ? null : r.GetString(status), r.IsDBNull(sent) ? null : r.GetInt64(sent));
    }

    public List<Webhook> List(string? subject = null) => db.Use(c => subject is null
        ? Sql.Rows(c, "SELECT * FROM webhooks", FromRow)
        : Sql.Rows(c, "SELECT * FROM webhooks WHERE subject = ? ORDER BY id", FromRow, subject));

    /// <summary>1 度に条件を見る数 (DB を続けて握らず、受信を待たせない)</summary>
    const int PlanAtOnce = 200;
    readonly Lock gate = new();
    /// <summary>条件を見る列 (受けた順に決めて控える)</summary>
    Task planning = Task.CompletedTask;

    /// <summary>Broker から受けたイベントを、条件に合う Webhook に送る。呼ぶ側 (受信) は待たせない</summary>
    public async Task<string[]> HandleAsync(SonaeEvent e)
    {
        if (Notify.NoticeOf(e, now()) is not { } n) return [];
        Task<List<Task<string>>> plan;
        lock (gate) planning = plan = PlanAsync(planning, n);
        return await Task.WhenAll(await plan);
    }

    async Task<List<Task<string>>> PlanAsync(Task before, Notice n)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.SuppressThrowing);
        var sends = new List<Task<string>>();
        foreach (var page in List().Chunk(PlanAtOnce))
            // 前の投稿を置き換えられないので、注意報だけの通知の鳴らさない続報は送らない
            foreach (var j in log.PlanSends(db, n, page, w => w.Prefs, w => w.Id, now(), replaceable: false)) sends.Add(DeliverAsync(j));
        return sends;
    }

    async Task<string> DeliverAsync(Job<Webhook> j)
    {
        var r = await SendAsync(j.Target, Notify.PayloadOf(j.Notice, j.Renotify), EventOf(j.Notice, j.Target.Prefs));
        // 送れなかったら控えを送る前に戻す (次の続報で送り直せるように)
        if (r != "ok") log.UndoJob(db, j.Target.Id, j);
        return r;
    }

    /// <summary>
    /// 1 つの Webhook に送り、結果を行に残す。戻り値も同じ結果 (ok か失敗の理由)。
    /// 「試しに送る」はこれを待つ。<paramref name="ev"/> は報から送るときだけ渡す
    /// </summary>
    public async Task<string> SendAsync(Webhook hook, PushPayload payload, WebhookEvent? ev = null)
    {
        var at = now();
        var status = "ok";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, hook.Url)
            {
                Content = new StringContent(BodyOf(hook.Url, payload, origin, at, ev), Encoding.UTF8),
            };
            req.Content.Headers.ContentType = new("application/json");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            // 外の送り先が内側の URL へ飛ばしても、そこへは送らない (HttpClient の側で転送を切ってある)。
            // 本文は読まずに捨てる (内側のサービスの中身を読み出す道具にしない)
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var code = (int)res.StatusCode;
            if (code is >= 300 and < 400) status = $"{code} (リダイレクトは追いません)";
            else if (code is < 200 or > 299) status = code.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception err)
        {
            status = WebPush.Failure(err);
        }
        db.Use(c => Sql.Run(c, "UPDATE webhooks SET last_status = ?, last_sent_at = ? WHERE id = ?", status, at, hook.Id));
        if (status != "ok") Console.Error.WriteLine($"[webhook] 送れませんでした ({HostOf(hook.Url)}): {status}");
        return status;
    }

    /// <summary>古い控えを捨てる</summary>
    public int Prune(int days = SentLog.Days) => log.Prune(db, now() - days * 24L * 60 * 60_000);
}
