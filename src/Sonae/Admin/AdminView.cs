using System.Globalization;
using System.Reflection;
using System.Text;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>折れ線 1 本。Path は 100 × 100 の枠の SVG の path (動いていなかった所は線を切る)</summary>
public sealed record ChartView(string Title, string Most, int Top, string Path, string Data, List<(double Left, string Text)> Ticks, List<(string When, string Most)> Rows, string RowHead);

public sealed record SwitchRow(string Name, string Label, string Text, bool On, string Stop, string Start, string? Confirm = null)
{
    public string? Note { get; init; }
    /// <summary>切り替えられるか (ほかの切り替えで止まっていれば false)</summary>
    public bool Can { get; init; } = true;
}

public sealed record AdminSource(StatusRow Row, bool On, bool Can);

public sealed record AdminPush(string When, string Type, string Ok, string Missed, string Took);

/// <summary>管理画面の値 (字は整形済み。Slices/Admin.cshtml が描く)</summary>
public sealed record AdminView
{
    public required WebAssets Assets { get; init; }
    public required string Who { get; init; }
    public required string At { get; init; }
    public required string Open { get; init; }
    public required ChartView Day { get; init; }
    public required ChartView Month { get; init; }
    public required SiteState Site { get; init; }
    public required List<SwitchRow> Switches { get; init; }
    public required List<AdminSource> Sources { get; init; }
    public required List<StatusRow> Relays { get; init; }
    public required List<(string Label, string Value)> Push { get; init; }
    public required List<AdminPush> Pushes { get; init; }
    public required List<(string Label, string Value)> Server { get; init; }
    public required List<(string When, string Who, string What)> Log { get; init; }

    static readonly string Version = typeof(AdminView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    static string Jst(long ms, string format) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToOffset(Time.Jst).ToString(format, CultureInfo.InvariantCulture);
    const string Minute = "M/d HH:mm";

    static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    static string Size(long bytes) => $"{(bytes / 1024.0 / 1024).ToString("N1", CultureInfo.InvariantCulture)} MB";

    static string Took(long? ms) => ms switch
    {
        null => "—",
        < 60_000 => $"{(ms.Value / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)} 秒",
        _ => $"{ms.Value / 60_000} 分 {ms.Value / 1000 % 60} 秒",
    };

    static string TypeName(string type) => type switch
    {
        "eew" => "緊急地震速報",
        "quake" => "地震",
        "tsunami" => "津波",
        "volcano" => "火山",
        "warning" => "警報・注意報",
        "weather" => "気象",
        _ => "お知らせ",
    };

    /// <summary>目盛りのいちばん上。半分の線も整数になる</summary>
    internal static int TopOf(int max)
    {
        for (long unit = 1; ; unit *= 10)
            foreach (var m in new[] { 4, 10, 20 })
                if (m * unit >= max) return (int)Math.Min(int.MaxValue, m * unit);
    }

    internal static string PathOf(int?[] values, int top)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] is not { } v) continue;
            var alone = i == 0 || values[i - 1] is null;
            sb.Append(CultureInfo.InvariantCulture, $"{(alone ? 'M' : 'L')}{i * 100.0 / (values.Length - 1):0.##} {100 - v * 100.0 / top:0.##}");
            // 前後が無い 1 点だけの所も見えるように
            if (alone) sb.Append("h0");
        }
        return sb.ToString();
    }

    static ChartView Chart(UsageStats stats, long now, string title, int width, int count, int tick, string tickFormat, int row, string rowHead, string rowFormat)
    {
        const long jst = 9 * 60;
        var values = stats.Series(width, count);
        var last = now / 60_000 / width;
        var first = last - count + 1;
        var most = stats.Most(width * count);
        var top = TopOf(values.Max() ?? 0);
        var ticks = new List<(double, string)>();
        // 日本時間で切りのよい所
        for (var t = ((first * width + jst) / tick + 1) * tick - jst; t < (last + 1) * width; t += tick)
            if ((t / (double)width - first) / (count - 1) * 100 is var left and > 3 and < 94) ticks.Add((left, Jst(t * 60_000, tickFormat)));
        var rows = values.Select((v, i) => (At: (first + i) * width, v))
            .GroupBy(x => (x.At + jst) / row)
            .Select(g => (Jst((g.Key * row - jst) * 60_000, rowFormat), g.Max(x => x.v) is { } m ? N(m) : "—")).Reverse().ToList();
        return new(title, $"最大 {N(most.Count)} ({Jst(most.Minute * 60_000, Minute)})", top, PathOf(values, top),
            $"{first * width * 60_000},{width * 60_000};{string.Join(',', values.Select(v => v?.ToString(CultureInfo.InvariantCulture) ?? ""))}", ticks, rows, rowHead);
    }

    public static AdminView Of(IServiceProvider services, string who)
    {
        T Get<T>() where T : notnull => services.GetRequiredService<T>();
        var (stats, controls, settings) = (Get<UsageStats>(), Get<SiteControls>(), Get<Settings>());
        var now = Get<TimeProvider>().GetUtcNow().ToUnixTimeMilliseconds();
        var site = controls.Now;
        var pusher = Get<Notifiers>().Pusher;
        var (day, month) = (stats.PushTotal(1), stats.PushTotal(UsageStats.Days));
        static string Total(PushRow r) => $"届けた {N(r.Ok)}・失敗 {N(r.Error)}・期限切れ {N(r.Dropped)}・登録が消えた {N(r.Gone)}";
        long db = 0;
        foreach (var file in new[] { settings.DbPath, $"{settings.DbPath}-wal" })
            if (new FileInfo(file) is { Exists: true } f) db += f.Length;
        return new()
        {
            Assets = Get<WebAssets>(),
            Who = who,
            At = Jst(now, "HH:mm:ss"),
            Open = N(stats.Open),
            Day = Chart(stats, now, "24 時間", 5, 24 * 12, 6 * 60, "H:mm", 60, "時", "M/d H 時"),
            Month = Chart(stats, now, "30 日", 180, UsageStats.Days * 8, 7 * 24 * 60, "M/d", 24 * 60, "日", "M/d"),
            Site = site,
            Switches =
            [
                new("eew", "緊急地震速報", site.Eew ? "出しています" : "止めています", site.Eew, "止める", "再開する", "緊急地震速報を、全員の画面・音・通知から消します。よろしいですか?")
                {
                    Note = "止めると、画面・音・通知のどれにも出ません。見る人の画面に「緊急地震速報を止めています」と出ます。",
                },
                new("push", "通知の送信 (Web Push)", pusher is null ? "鍵が無いので送りません" : site.Push ? "送っています" : "止めています", site.Push, "止める", "再開する", "全員への通知を止めます。よろしいですか?")
                {
                    Note = "止めている間は、新しい登録も受けません。止めている間に出た発表は、再開しても送りません。",
                    Can = pusher is not null,
                },
                new("push-eew", "緊急地震速報の通知", pusher is null ? "鍵が無いので送りません" : !site.Push ? "通知をすべて止めています" : !site.Eew ? "緊急地震速報を止めています" : site.PushEew ? "送っています" : "止めています",
                    site.PushEew, "止める", "再開する", "緊急地震速報の通知だけを止めます。よろしいですか?") { Can = pusher is not null && site.Push && site.Eew },
            ],
            Sources = [.. Get<Receiver>().Statuses().Select(s => new AdminSource(Views.SourceRow(s), controls.Receives(s.Id), s.State != "off" || !controls.Receives(s.Id)))],
            Relays = [.. Views.RelayRows(Get<Relay>().Statuses())],
            Push =
            [
                ("登録しているブラウザ", N(stats.Subscriptions())),
                ("24 時間", Total(day)),
                ("30 日", Total(month)),
            ],
            Pushes = [.. stats.Pushes(10).Select(r => new AdminPush(Jst(r.At, Minute), TypeName(r.Type), N(r.Ok), N(r.Error + r.Gone + r.Dropped), Took(r.Ms)))],
            Server =
            [
                ("音声の合成待ち", Get<Speech>().Voice is { } voice ? N(voice.Waiting) : "VOICEVOX なし"),
                ("使っているメモリ", Size(Environment.WorkingSet)),
                ("DB の大きさ", Size(db)),
                ("バージョン", Version.Length > 12 && !Version.Contains('.') ? Version[..12] : Version),
                ("起動した時刻", Jst(stats.Started, Minute)),
            ],
            Log = [.. controls.Log(20).Select(l => (Jst(l.At, Minute), l.Who, l.What))],
        };
    }
}
