using System.Text.Json.Serialization;
using Sonae.Model;

namespace Sonae;

/// <summary>管理画面で替えられるもの (docs/design.md の 2.16)。Rev は替えるたびに増える</summary>
public sealed class SiteState
{
    public long Rev { get; set; }
    /// <summary>お知らせの帯の文。しまっても残す</summary>
    public string Notice { get; set; } = "";
    public bool NoticeOn { get; set; }
    /// <summary>緊急地震速報を出すか (画面・音・通知の全部)</summary>
    public bool Eew { get; set; } = true;
    /// <summary>Web Push を送るか</summary>
    public bool Push { get; set; } = true;
    /// <summary>緊急地震速報を Web Push で送るか</summary>
    public bool PushEew { get; set; } = true;
    /// <summary>止めている情報源</summary>
    public string[] Off { get; set; } = [];

    public SiteState Copy() => (SiteState)MemberwiseClone();
}

/// <summary>見る人の画面に渡す分 (SSE の event: site と /api/page の site)。Push は on・no-eew・off</summary>
public sealed record SiteView(long Rev, string? Notice, bool Eew, string Push);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SiteState))]
[JsonSerializable(typeof(SiteView))]
sealed partial class SiteJson : JsonSerializerContext;

public sealed record AdminLogRow(long At, string Who, string What);

/// <summary>
/// 公開モードの切り替え。DB の settings の site に持ち、起動し直しても残る。替えた記録は admin_log に残す (消す道は無く、DB も消すのを断る)。
/// 家族用では読まず、いつも全部オン
/// </summary>
public sealed class SiteControls
{
    public const int NoticeMax = 200;
    const string Key = "site";

    readonly Database db;
    readonly TimeProvider time;
    readonly Lock gate = new();
    volatile SiteState now = new();

    /// <summary>替わったとき (新しい値は <see cref="Now"/>)</summary>
    public event Action? Changed;

    public SiteControls(Database db, Settings settings, TimeProvider time)
    {
        this.db = db;
        this.time = time;
        if (settings.Public && HomeSettings.Read(db, Key) is { } saved) now = System.Text.Json.JsonSerializer.Deserialize(saved, SiteJson.Default.SiteState) ?? now;
    }

    public SiteState Now => now;

    public bool Receives(string source) => !now.Off.Contains(source);

    /// <summary>画面・音・通知に渡してよいか</summary>
    public bool Shows(SonaeEvent e) => e.Type != "eew" || now.Eew;

    public bool Sends(Notice n) => now is var s && s.Push && (n.Event.Data is not Eew || (s.Eew && s.PushEew));

    public SiteView View
    {
        get
        {
            var s = now;
            return new(s.Rev, s.NoticeOn ? s.Notice : null, s.Eew, !s.Push ? "off" : s.Eew && s.PushEew ? "on" : "no-eew");
        }
    }

    public string ViewJson => Write(View);

    public static string Write(SiteView v) => System.Text.Json.JsonSerializer.Serialize(v, SiteContext.SiteView);

    /// <summary>日本語を \u にしない</summary>
    static readonly SiteJson SiteContext = new(new System.Text.Json.JsonSerializerOptions(SiteJson.Default.Options) { Encoder = Json.Options.Encoder });

    void Change(string who, Func<SiteState, bool> same, string what, Action<SiteState> set)
    {
        lock (gate)
        {
            if (same(now)) return;
            var next = now.Copy();
            set(next);
            next.Rev++;
            var at = time.GetUtcNow().ToUnixTimeMilliseconds();
            db.Use(c =>
            {
                using var tx = c.BeginTransaction();
                HomeSettings.Write(db, Key, System.Text.Json.JsonSerializer.Serialize(next, SiteContext.SiteState), who, at);
                Sql.Run(c, "INSERT INTO admin_log (at, who, what) VALUES (?, ?, ?)", at, who, what);
                tx.Commit();
            });
            now = next;
        }
        // 1 つが投げても、残りには知らせる
        foreach (var tell in Delegate.EnumerateInvocationList(Changed))
            try
            {
                tell();
            }
            catch (Exception err)
            {
                Console.Error.WriteLine($"[admin] 切り替えを知らせられませんでした: {err.Message}");
            }
    }

    /// <summary>お知らせの帯。文は 1 行の平文にする。長すぎるか、空の文を出そうとしたら理由を返す</summary>
    public string? SetNotice(string who, string text, bool on)
    {
        text = string.Join(' ', new string([.. text.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > NoticeMax) return $"お知らせは {NoticeMax} 字までです";
        if (on && text.Length == 0) return "お知らせの文がありません";
        Change(who, s => s.NoticeOn == on && (!on || s.Notice == text), on ? $"お知らせを出した: {text}" : "お知らせをしまった", x =>
        {
            if (text.Length > 0) x.Notice = text;
            x.NoticeOn = on;
        });
        return null;
    }

    /// <summary>替えられるもの。情報源は source:id。公開で受けない源は入れない</summary>
    public static string? NameOf(string name) => name switch
    {
        "eew" => "緊急地震速報",
        "push" => "通知の送信",
        "push-eew" => "緊急地震速報の通知",
        _ when name.StartsWith("source:", StringComparison.Ordinal) && name["source:".Length..] is var id && !PublicMode.Skips(id) => Receiver.SourceLabel.GetValueOrDefault(id),
        _ => null,
    };

    /// <summary>オン・オフを替える。知らない名前なら false</summary>
    public bool Set(string who, string name, bool on)
    {
        if (NameOf(name) is not { } label) return false;
        var id = name.StartsWith("source:", StringComparison.Ordinal) ? name["source:".Length..] : "";
        Change(who, s => (name switch { "eew" => s.Eew, "push" => s.Push, "push-eew" => s.PushEew, _ => !s.Off.Contains(id) }) == on, $"{label}を{(on ? "再開した" : "止めた")}", s =>
        {
            switch (name)
            {
                case "eew": s.Eew = on; break;
                case "push": s.Push = on; break;
                case "push-eew": s.PushEew = on; break;
                default: s.Off = on ? [.. s.Off.Where(x => x != id)] : [.. s.Off, id]; break;
            }
        });
        return true;
    }

    public List<AdminLogRow> Log(int limit) => db.Use(c =>
        Sql.Rows(c, "SELECT at, who, what FROM admin_log ORDER BY id DESC LIMIT ?", r => new AdminLogRow(r.GetInt64(0), r.GetString(1), r.GetString(2)), limit));
}
