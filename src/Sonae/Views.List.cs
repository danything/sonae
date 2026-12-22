using System.Globalization;
using Sonae.Model;
using Sonae.Sources;
using static Sonae.Model.Format;

namespace Sonae;

// 一覧の列の値 (Slices/List.cshtml): チップの数・一覧の先頭に貼るもの・カレンダー・空のとき。
// golden (tests/Sonae.Tests/Golden) は Bun 版の出力

/// <summary>種類で絞るチップ 1 つ (「すべて」と各種類)。Pressed は aria-pressed の字</summary>
public sealed record ChipView(string Key, string Label, int Count, string Pressed, string Testid);

/// <summary>
/// 一覧の先頭に貼るもの 1 つ。Tpl で形を選ぶ: eew (いま出ている緊急地震速報)・tsunami (津波の要約)・special (特別警報)・
/// volcano (噴火速報・噴火警報)・info (お知らせ)
/// </summary>
public sealed record PinnedItem
{
    public required string Key { get; init; }
    public required string Tpl { get; init; }
    /// <summary>押すと選ぶリンク。津波の要約を詳しい内容に置くときは null (section で描く)</summary>
    public string? Href { get; init; }
    public required string Title { get; init; }
    /// <summary>「6/18 22:24 発表」など</summary>
    public required string Issued { get; init; }
    public string? Line { get; init; }
    /// <summary>津波: 区分ごとの予報区</summary>
    public List<GradeGroup>? Groups { get; init; }
    /// <summary>特別警報: 種類のラベル</summary>
    public List<LevelLabel>? Kinds { get; init; }
    /// <summary>お知らせ: 枠の class (急ぐものは warning、ほかは info) と、印 (⚠ か ⓘ)</summary>
    public string? Class { get; init; }
    public bool? Urgent { get; init; }
    public bool? Calm { get; init; }
}

/// <summary>津波の区分 1 つ (ラベルと予報区の名前)</summary>
public sealed record GradeGroup(string Key, string Label, string? Style, string Names);

/// <summary>段のラベル 1 つ (貼った特別警報の種類)</summary>
public sealed record LevelLabel(string Key, string Label, string? Style);

/// <summary>スマホの形の dock に、何も選んでいないときに貼るもの (view.ts の pinFirst)。Red は緊急地震速報 (警報)</summary>
public sealed record DockPin(string Href, string Label, bool? Red);

/// <summary>カレンダー (Slices/Calendar.cshtml) の初めの姿。TS が描き直すので JSON には出さない</summary>
public sealed record CalendarView(string Month, string MonthLabel, bool PrevDisabled, bool NextDisabled, List<List<CalendarDay?>> Weeks);

public sealed record CalendarDay(string Day, int Number, string Label, bool Today, bool Pinned, bool Enabled);

/// <summary>Slices/TsunamiSummary.cshtml に渡すもの。Item が null なら型 (bind の印だけ)</summary>
public sealed record TsunamiSlot(PinnedItem? Item);

/// <summary>Slices/Chips.cshtml に渡すもの (Where は bar か dock)</summary>
public sealed record ChipsSlot(string Where, List<ChipView> Chips);

public static partial class Views
{
    const double Week = 7 * 24 * 60 * 60_000;
    const double Day = 24 * 60 * 60_000;
    const int VolcanoResidential = 4;
    /// <summary>緊急地震速報を「いま出ている」とする時間 (src/lib/eew.ts の EEW_SHOW_MS。PageRoutes.Detail も使う)</summary>
    internal const double EewShowMs = 3 * 60_000;

    /// <summary>一覧の列の値を足す。days は一覧の日と、その日の行の数 (新しい順)</summary>
    static PageView WithList(PageView v, ViewInput d, (string Kind, string Id)? selected, List<Eew> eews, List<OfficeWarnings> offices,
        List<(string Day, int Rows)> days)
    {
        string HrefOf(string kind, string id) => SelectHref(d.Query, kind, id);
        var c = d.Client;

        // 一覧の先頭に貼るもの。いま出ている緊急地震速報・大津波警報・津波警報・特別警報はチップにかかわらず出し、
        // ほかの津波・噴火・お知らせはその種類を出しているとき (JS 無しと最初の HTML ではいつも全部)
        var active = d.Tsunamis.Where(t => Tsunamis.IsActive(t, d.Now)).ToList();
        // いま出ている緊急地震速報は、画面が開いた後だけ
        var liveEews = d.Live ? d.Eews.Where(e => e.Status == "normal" && d.Now - Time.Parse(e.UpdatedAt) < EewShowMs).ToList() : [];
        var pinnedEews = liveEews.Where(e => !e.Cancelled).ToList();
        var pinnedTsunamis = active.Where(Tsunamis.IsWarning).ToList();
        var specials = offices.Where(o => o.Top == 5).ToList();
        var volcanoAlerts = d.Volcanoes
            .Where(x => x.Code == "VFVO56" && !x.Cancelled && Time.Parse(x.EventTime ?? x.ReportedAt) > d.Now - Day)
            .Concat(d.VolcanoLevels.Where(x => Model.Volcanoes.Top(x) >= VolcanoResidential))
            .Where(_ => c.Shown("volcano"));
        var advisories = d.Advisories.Where(a => c.Shown("info") && Advisories.IsPinned(a) && !a.Cancelled && Time.Parse(a.ReportedAt) > d.Now - Week);

        PinnedItem Tsunami(Tsunami t) => TsunamiSummary(t, HrefOf("tsunami", t.Id)) with { Key = $"tsunami:{t.Id}" };
        List<PinnedItem> pinned =
        [
            .. pinnedEews.Select(e => new PinnedItem
            {
                Key = $"eew:{e.EventId}",
                Tpl = "eew",
                Href = HrefOf("eew", e.EventId),
                Title = e.Kind == "warning" ? "緊急地震速報 (警報)" : "緊急地震速報 (予報)",
                Issued = $"{JstClock(e.IssuedAt)} 発表",
                Line = string.Join("・", new[] { PlaceName(e.Hypocenter), EewMaxIntLine(e), e.Kind == "warning" ? string.Join("、", e.WarnAreas) : "" }
                    .Where(s => s.Length > 0)),
            }),
            .. pinnedTsunamis.Select(Tsunami),
            .. specials.Select(o =>
            {
                var kinds = o.Kinds.Where(k => k.Level == 5).ToList();
                return new PinnedItem
                {
                    Key = $"special:{o.Office.Code}",
                    Tpl = "special",
                    Href = HrefOf("weather", $"{OfficePrefix}{o.Office.Code}"),
                    Title = $"{o.Office.Name}に特別警報",
                    Issued = $"{Jst(o.ReportedAt)} 更新",
                    Kinds = [.. kinds.Select(k => new LevelLabel(k.Code, KindText(k.Name), Style(Get(WarningColors, 5))))],
                    Line = string.Join("、", kinds.SelectMany(k => k.Areas.Select(a => a.Name)).Distinct()),
                };
            }),
            .. active.Where(t => c.Shown("tsunami") && !Tsunamis.IsWarning(t)).Select(Tsunami),
            .. volcanoAlerts.Select(x => new PinnedItem
            {
                Key = $"volcano:{x.Id}",
                Tpl = "volcano",
                Href = HrefOf("volcano", x.Id),
                Title = x.Code == "VFVO56" ? $"噴火速報 {string.Join("・", x.Volcanoes.Select(a => a.Name))}" : x.Title,
                Issued = $"{Jst(x.ReportedAt)} 発表",
                Line = x.Headline,
            }),
            .. advisories.Select(a =>
            {
                var urgent = Advisories.IsUrgent(a);
                return new PinnedItem
                {
                    Key = $"info:{a.Id}",
                    Tpl = "info",
                    Href = HrefOf("info", a.Id),
                    Class = $"notice notice-link {(urgent ? "warning" : "info")}",
                    Urgent = urgent ? true : null,
                    Calm = urgent ? null : true,
                    Title = a.Title,
                    Issued = $"{Jst(a.ReportedAt)} 発表",
                    Line = a.Headline,
                };
            }),
        ];

        var empty = days.Count == 0;
        // 絞っている (検索の言葉か種類) ときの空は「当てはまるもの」が無い
        var narrowed = c.Find.Trim().Length > 0 || c.Only is not null;
        // 登録した地域の、今日から先の警報級の可能性 (「高」「中」の日)。気象を出しているときだけ
        var today = JstDate(d.Now);
        var outlooks = new List<OutlookLine>();
        foreach (var (i, p) in (c.Shown("weather") ? c.Places : []).Index())
        {
            var key = $"{p.Office},{p.Ichiji}";
            if (p.Office is not { } office || outlooks.Any(o => o.Key == key)) continue;
            var ahead = Weathers.OutlookFor(d.Outlooks, office, p.Ichiji).Where(x => string.CompareOrdinal(x.Date, today) >= 0).ToList();
            if (ahead.Count == 0) continue;
            outlooks.Add(new(key, $"{(i == 0 && c.HasHome ? "住んでいる地域" : "登録した地域")}の警報級の可能性",
                string.Join("、", ahead.Select(x => $"{OutlookDay(x.Date, d.Now)} {string.Join("・", x.Kinds.Select(k => $"{k.Name} {k.Rank}"))}")),
                HrefOf("weather", $"{OfficePrefix}{office}")));
        }
        // いま出ている緊急地震速報が出ている間を過ぎる時刻 (過ぎたら TS が読み直す)
        var expires = v.Expires;
        foreach (var e in liveEews)
            if (Time.Parse(e.UpdatedAt) + EewShowMs is var until && (expires is null || until < expires)) expires = until;
        foreach (var t in active)
            if (Tsunamis.ActiveUntil(t) is { } until && until > d.Now && (expires is null || until < expires)) expires = until;
        return v with
        {
            Expires = expires,
            Outlooks = outlooks.Count > 0 ? outlooks : null,
            PaneLabel = selected is null ? "一覧" : "詳しい内容",
            Listing = selected is null ? true : null,
            AboutHref = ViewHref(d.Query, ("about", "1")),
            Chips =
            [
                new ChipView("all", "すべて", v.Counts["all"], c.Only is null ? "true" : "false", "filter-all"),
                .. Kinds.Select(k => new ChipView(k.Kind, KindLabel(k.Kind), v.Counts[k.Kind], c.Only == k.Kind ? "true" : "false", $"filter-{k.Kind}")),
            ],
            Pinned = pinned.Count > 0 ? pinned : null,
            DockPin = DockPinOf(pinnedEews, pinnedTsunamis, specials, HrefOf),
            Empty = empty ? true : null,
            EmptyTitle = !empty ? null : narrowed ? "当てはまるものはありません" : "まだ情報を受けていません",
            EmptyNote = !empty || narrowed ? null : "受けると、ここに新しい順で並びます。受信に問題があるときは、ヘッダー (スマホの形は下の操作の 1 行) に注意の印が出ます。",
            Calendar = CalendarOf(days, DayKey(Time.Iso((long)Math.Truncate(d.Now))), PickedDay(d, selected, eews, offices)),
        };
    }

    /// <summary>津波の要約 (Slices/TsunamiSummary.cshtml) の値。href が null なら押せない形 (詳しい内容の中)</summary>
    public static PinnedItem TsunamiSummary(Tsunami t, string? href)
    {
        var groups = Tsunamis.Order.Where(g => g != "none")
            .Select(g => (Grade: g, Areas: t.Areas.Where(a => a.Grade == g).ToList()))
            .Where(x => x.Areas.Count > 0).ToList();
        var top = groups.Count > 0 ? groups[0].Grade : "none";
        var source = t.AreasSource ?? (t.Sources.Contains("jma") ? "jma" : t.Sources.LastOrDefault());
        var early = !t.Provisional
            ? ""
            : source == "wolfx" ? "・Wolfx Project の速報 (気象庁の XML はまだ)" : "・P2P地震情報の速報 (気象庁の XML はまだ)";
        return new PinnedItem
        {
            Key = t.Id,
            Tpl = "tsunami",
            Href = href,
            Title = t.Cancelled
                ? "津波の情報は取り消されました"
                : t.Ended
                    ? "津波の警報・注意報・予報は解除されました"
                    : $"{Tsunamis.GradeLabel(top)}{(top is "major" or "warning" ? "。ただちに避難してください" : "")}",
            Issued = $"{Jst(t.IssuedAt)} 発表{early}",
            Groups = [.. groups.Select(g => new GradeGroup(g.Grade, Tsunamis.GradeLabel(g.Grade), Style(Get(TsunamiColors, g.Grade)), string.Join("、", g.Areas.Select(a => a.Name))))],
        };
    }

    /// <summary>view.ts の pinFirst (一覧の先頭にいつも貼るもののいちばん上)</summary>
    static DockPin? DockPinOf(List<Eew> eews, List<Tsunami> tsunamis, List<OfficeWarnings> specials, Func<string, string, string> hrefOf)
    {
        if (eews.FirstOrDefault(e => !e.Cancelled) is { } e)
            return new(hrefOf("eew", e.EventId),
                $"{(e.Kind == "warning" ? "緊急地震速報 (警報) 強い揺れに警戒" : "緊急地震速報 (予報)")}・{PlaceName(e.Hypocenter)}", e.Kind == "warning" ? true : null);
        if (tsunamis.FirstOrDefault(Tsunamis.IsWarning) is { } t)
        {
            var top = Tsunamis.Top(t);
            var areas = string.Join("、", t.Areas.Where(a => a.Grade == top).Select(a => a.Name));
            return new(hrefOf("tsunami", t.Id), string.Join("・", new[] { Tsunamis.GradeLabel(top), areas }.Where(s => s.Length > 0)), null);
        }
        if (specials.FirstOrDefault() is { } o)
            return new(hrefOf("weather", $"{OfficePrefix}{o.Office.Code}"), $"{o.Office.Name}に特別警報", null);
        return null;
    }

    /// <summary>カレンダーで選んでいる日 (選んだものの日。一覧の材料に無ければ Store から引いたもの (PickedAt))</summary>
    static string? PickedDay(ViewInput d, (string Kind, string Id)? selected, List<Eew> eews, List<OfficeWarnings> offices)
    {
        if (selected is not { } s) return null;
        var id = s.Id;
        var at = s.Kind switch
        {
            "quake" => d.Quakes.FirstOrDefault(q => q.Id == id) is { } q ? QuakeTime(q) : d.PickedAt,
            "tsunami" => d.Tsunamis.FirstOrDefault(t => t.Id == id)?.IssuedAt ?? d.PickedAt,
            "eew" => eews.FirstOrDefault(e => e.EventId == id)?.IssuedAt ?? d.PickedAt,
            "volcano" => d.Volcanoes.FirstOrDefault(x => x.Id == id) is { } x ? x.EventTime ?? x.ReportedAt : d.PickedAt,
            "weather" when id.StartsWith(OfficePrefix, StringComparison.Ordinal) => offices.FirstOrDefault(o => $"{OfficePrefix}{o.Office.Code}" == id)?.ReportedAt,
            "weather" => d.WeatherInfos.FirstOrDefault(x => x.Id == id)?.ReportedAt ?? d.PickedAt,
            "info" => d.Advisories.FirstOrDefault(a => a.Id == id)?.ReportedAt ?? d.PickedAt,
            "foreign" => d.ForeignQuakes.FirstOrDefault(x => x.Id == id)?.OriginTime ?? d.PickedAt,
            _ => null,
        };
        return at is null ? null : DayKey(at);
    }

    static readonly string[] Weekdays = ["日", "月", "火", "水", "木", "金", "土"];

    /// <summary>カレンダーの初めの姿 (src/lib/calendar.ts の monthGrid・monthLabel・stepMonth)</summary>
    public static CalendarView CalendarOf(List<(string Day, int Rows)> days, string today, string? pinned)
    {
        var marks = new Dictionary<string, int>();
        foreach (var (day, rows) in days) marks[day] = rows;
        var month = (pinned ?? today)[..Math.Min(7, (pinned ?? today).Length)];
        var months = marks.Keys.Append(today).Select(x => x[..Math.Min(7, x.Length)]).Where(x => x.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();
        var prev = months.LastOrDefault(m => string.CompareOrdinal(m, month) < 0);
        var next = months.FirstOrDefault(m => string.CompareOrdinal(m, month) > 0);
        var weeks = new List<List<CalendarDay?>>();
        var p = month.Split('-');
        var label = "";
        if (p.Length >= 2 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y > 0
            && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m is >= 1 and <= 12)
        {
            label = $"{y} 年 {m} 月";
            var first = (int)new DateTime(y, m, 1, 0, 0, 0, DateTimeKind.Utc).DayOfWeek;
            var count = DateTime.DaysInMonth(y, m);
            var cells = new List<CalendarDay?>();
            for (var i = 0; i < first; i++) cells.Add(null);
            for (var n = 1; n <= count; n++)
            {
                var day = $"{month}-{n:00}";
                marks.TryGetValue(day, out var rows);
                var isToday = day == today;
                cells.Add(new CalendarDay(day, n, $"{m} 月 {n} 日{(isToday ? " (今日)" : "")}{(rows > 0 ? $"・{rows} 件" : "・なし")}",
                    isToday, day == pinned, marks.ContainsKey(day)));
            }
            while (cells.Count % 7 != 0) cells.Add(null);
            for (var i = 0; i < cells.Count; i += 7) weeks.Add(cells.GetRange(i, 7));
        }
        return new CalendarView(month, label, prev is null, next is null, weeks);
    }

    /// <summary>曜日の見出し (src/web/parts/calendar.ts の WEEKDAYS)</summary>
    public static IReadOnlyList<string> CalendarWeekdays => Weekdays;
}

public static partial class Views
{
    /// <summary>画面の注意文 (docs/design.md の 5 章)</summary>
    public const string NoticeText = "このアプリは気象庁の公式のものではありません。情報は遅れたり欠けたりすることがあります。身の安全に関わる判断は、気象庁・自治体・テレビやラジオの公式の情報を優先してください。";

    /// <summary>短い出典</summary>
    public const string ShortCredit = "出典: 気象庁ホームページ・国土地理院 ほか";
}
