using System.Globalization;
using Sonae.Model;
using static Sonae.Model.Format;

namespace Sonae;

// 詳しい内容の値 (Slices/Detail.cshtml と Slices/Details/*.cshtml が描く)。形は Bun 版の +page.svelte の `{#if v.selected}` と
// src/lib/components/detail/*.svelte。字はみな整形済み。住んでいる地域で変わる所 (早期注意情報の並び・台風の確率) は、
// view=1 が受ける home で作る (最初の HTML は Bun 版の SSR と同じく住んでいる地域の無い形)。地図に置けなかった観測点は無し

/// <summary>選んだものの詳しい内容 (上の帯と、種類ごとの中身)</summary>
public sealed record DetailView(string BackHref, DetailBody Body);

/// <summary>種類ごとの中身 (Slices/Detail.cshtml が型で呼び分ける)</summary>
public abstract record DetailBody;

/// <summary>段のラベル (震度・長周期地震動階級・津波の区分・火山や気象の段)。Hidden は読み上げだけの頭の字</summary>
public sealed record LabelView(string Class, string? Style, string? Title, string? Hidden, string Text);

/// <summary>段のラベルと、その段の名前の並び</summary>
public sealed record LabelGroup(LabelView Label, string Names);

public sealed record QuakeReportView(string Text, string Source, bool Gone);

public sealed record QuakeDetail : DetailBody
{
    /// <summary>地震の id (観測点の節の data-unplaced。地図に置けなかった観測点の 1 行を TS が足す所)</summary>
    public required string Id { get; init; }
    public required LabelView Int { get; init; }
    public required string Title { get; init; }
    public required string Facts { get; init; }
    public string? HypocenterSource { get; init; }
    public required bool Cancelled { get; init; }
    public required bool Provisional { get; init; }
    public required List<string> Comments { get; init; }
    public required List<LabelGroup> Areas { get; init; }
    public LongPeriodView? LongPeriod { get; init; }
    public required string StationsTitle { get; init; }
    public required List<LabelGroup> Stations { get; init; }
    public required List<QuakeReportView> Reports { get; init; }
}

public sealed record LongPeriodView
{
    public required string Summary { get; init; }
    public required bool Cancelled { get; init; }
    public string? Headline { get; init; }
    public required List<LabelGroup> Areas { get; init; }
    public required string StationsTitle { get; init; }
    public required List<LabelGroup> Stations { get; init; }
    public string? Url { get; init; }
}

public sealed record TsunamiAreaRow(string Name, LabelView Grade, string First, string Height);

public sealed record TsunamiObservationRow(string Station, string First, string Max);

public sealed record TsunamiObservations(string Title, List<TsunamiObservationRow> Rows);

public sealed record TsunamiDetail : DetailBody
{
    public required string Title { get; init; }
    /// <summary>無ければ「この津波予報は終わりました。」</summary>
    public PinnedItem? Summary { get; init; }
    public required bool Bosai { get; init; }
    public string? Headline { get; init; }
    public required List<TsunamiAreaRow> Areas { get; init; }
    public required List<TsunamiObservations> Observations { get; init; }
}

public sealed record PredictedGroupView(string Text, string Names);

public sealed record EewDetail : DetailBody
{
    /// <summary>訓練・試験の印 (「訓練」と添える文)。通常は null</summary>
    public (string Label, string Note)? Drill { get; init; }
    public required bool Active { get; init; }
    /// <summary>箱の塗り (eew-now の後ろ)</summary>
    public required string Tone { get; init; }
    public required string NowTitle { get; init; }
    public required string Title { get; init; }
    public required string Facts { get; init; }
    public required bool Cancelled { get; init; }
    public required string MaxText { get; init; }
    /// <summary>箱の警報の地域 (警報で地域があるときだけ)</summary>
    public string? WarnAreasNow { get; init; }
    public required List<PredictedGroupView> Groups { get; init; }
    public required string SourceLine { get; init; }
    public required bool Assumed { get; init; }
    public required string Tiny { get; init; }
    public required string Place { get; init; }
    public required string Magnitude { get; init; }
    public required string Depth { get; init; }
    public required string MaxFact { get; init; }
    public required string WarnAreas { get; init; }
    public required bool Predicted { get; init; }
    public required bool Axis { get; init; }
}

public sealed record VolcanoRow(LabelView? Level, string Name, string? Kind, string? Sub);

public sealed record NameCities(string Name, string Cities);

public sealed record VolcanoDetail : DetailBody
{
    public required string Title { get; init; }
    public required string Facts { get; init; }
    public required bool Cancelled { get; init; }
    public required bool Bosai { get; init; }
    public string? Headline { get; init; }
    public required List<VolcanoRow> Volcanoes { get; init; }
    /// <summary>降灰の範囲 (あれば対象の市町村の節は出さない)</summary>
    public List<NameCities>? Ash { get; init; }
    /// <summary>対象の市町村の節を出すか</summary>
    public required bool Targets { get; init; }
    public string? WarningLine { get; init; }
    public string? Cities { get; init; }
    public string? Plume { get; init; }
    public string? Observation { get; init; }
    public string? Activity { get; init; }
    public string? Prevention { get; init; }
    public string? NextAdvisory { get; init; }
    public string? Appendix { get; init; }
}

public sealed record ForeignReportView(string Source, string Meta, string Place, string? Url);

public sealed record ForeignDetail : DetailBody
{
    public required string Title { get; init; }
    public required string Facts { get; init; }
    public required string LatLon { get; init; }
    public required bool Tsunami { get; init; }
    public required List<ForeignReportView> Reports { get; init; }
}

public sealed record CountRow(string Span, string Type, string Number, string Felt);

public sealed record AdvisoryDetail : DetailBody
{
    public required string Title { get; init; }
    public required string Facts { get; init; }
    public required bool Cancelled { get; init; }
    /// <summary>PTWC・国際津波関連情報に添える文</summary>
    public string? Note { get; init; }
    public required bool Wolfx { get; init; }
    public string? Headline { get; init; }
    public List<CountRow>? Counts { get; init; }
    public string? Text { get; init; }
    public string? Next { get; init; }
    public string? Url { get; init; }
}

public sealed record WarningHeadline(string Title, string At, string Text);

/// <summary>早期注意情報の節 (OutlookSection.svelte)。Areas は「高」「中」の日のある一次細分区域 (空なら「ありません」の文)</summary>
public sealed record OutlookView(string Lead, List<(string Name, List<string> Days)> Areas);

public sealed record WarningDetail : DetailBody
{
    public required string Title { get; init; }
    public required string Updated { get; init; }
    public required bool Bosai { get; init; }
    public required List<LabelGroup> Kinds { get; init; }
    public required List<WarningHeadline> Headlines { get; init; }
    public OutlookView? Outlook { get; init; }
}

public sealed record RiverLevelRow(string Time, string Label, string M);

public sealed record RiverStationView(string Name, string Sub, List<RiverLevelRow> Levels, string? Criteria);

public sealed record TyphoonForecastRow(string Time, string Pressure, string Wind, string Circle, string Storm);

public sealed record TyphoonView
{
    public string? Facts { get; init; }
    public string? Remark { get; init; }
    public string? Location { get; init; }
    public string? Move { get; init; }
    public string? Pressure { get; init; }
    public string? Wind { get; init; }
    public required List<TyphoonForecastRow> Forecasts { get; init; }
    /// <summary>住んでいる地域が暴風域に入る確率の節 (出さなければ null)</summary>
    public ProbabilityView? Probability { get; init; }
}

/// <summary>
/// 住んでいる地域が暴風域に入る確率 (TyphoonSection.svelte と typhoon-prob.ts の homeProbability)。Note があれば表の代わりの 1 文。
/// 名前があれば表 (Zero ならどの時刻も 0% の 1 文)。どちらも無ければ見出しだけ (地域が引けない)
/// </summary>
public sealed record ProbabilityView
{
    public string? Note { get; init; }
    public string? Name { get; init; }
    /// <summary>「10/1 15:00」(発表の時刻)</summary>
    public string? At { get; init; }
    public bool Zero { get; init; }
    /// <summary>積算 (「24 時間先まで」・終わりの時刻・確率)</summary>
    public List<(string Hours, string Until, string P)> Days { get; init; } = [];
    /// <summary>3 時間ごと (「10/1 15:00〜18:00」・確率)</summary>
    public List<(string Span, string P)> Steps { get; init; } = [];
}

public sealed record WeatherSectionView(string Title, string Text);

public sealed record WeatherDetail : DetailBody
{
    public required string Title { get; init; }
    public required string Facts { get; init; }
    public required bool Cancelled { get; init; }
    public required bool Expired { get; init; }
    public LabelView? Level { get; init; }
    public string? KindName { get; init; }
    public required bool Bosai { get; init; }
    public string? Headline { get; init; }
    public TyphoonView? Typhoon { get; init; }
    public required List<WeatherSectionView> Sections { get; init; }
    public string? Text { get; init; }
    public List<RiverStationView>? Stations { get; init; }
    public required string AreasTitle { get; init; }
    public string? Areas { get; init; }
}

/// <summary>警報・注意報の出ていない府県予報区の早期注意情報</summary>
public sealed record OutlookDetail(string Title, string Lead, OutlookView Outlook) : DetailBody;

/// <summary>警報・注意報が全部解除された府県予報区</summary>
public sealed record LiftedDetail(string Title, string Sub) : DetailBody;

/// <summary>選んだものが無い</summary>
public sealed record NoneDetail : DetailBody;

/// <summary>警報・注意報が全部解除された府県予報区 (model.ts の LiftedOffice)</summary>
public sealed record LiftedOffice(CodeName Office, string ReportedAt);

/// <summary>
/// 詳しい内容の材料のうち、一覧の材料 (ViewInput) に無いもの: Store から id で引くもの (一覧の外の古いものや訓練の緊急地震速報。
/// +page.server.ts の load と同じ)、早期注意情報、解除された府県予報区、いま出ている緊急地震速報か
/// </summary>
public sealed record DetailSources
{
    public required Func<string, Quake?> Quake { get; init; }
    public required Func<Quake, LongPeriod?> LongPeriod { get; init; }
    public required Func<string, Tsunami?> Tsunami { get; init; }
    public required Func<string, Eew?> Eew { get; init; }
    public required Func<string, Volcano?> Volcano { get; init; }
    public required Func<string, ForeignQuake?> Foreign { get; init; }
    public required Func<string, Advisory?> Advisory { get; init; }
    public required Func<string, WeatherInfo?> WeatherInfo { get; init; }
    /// <summary>府県予報区のコードから、解除されたと分かれば LiftedOffice</summary>
    public required Func<string, LiftedOffice?> Lifted { get; init; }
    public required IReadOnlyList<WarningOutlook> Outlooks { get; init; }
    /// <summary>いま出ている緊急地震速報として描くか (画面の最初の HTML は Bun 版の SSR と同じく偽)</summary>
    public required Func<Eew, bool> Active { get; init; }
    /// <summary>台風の一連の番号から、いちばん新しい暴風域に入る確率</summary>
    public Func<string, TyphoonProbability?> TyphoonProbability { get; init; } = _ => null;
    /// <summary>市町村等のコードから、確率の電文の地域のコード (cities.json の 5 列目)</summary>
    public Func<string, string?> ProbabilityArea { get; init; } = _ => null;
}

public static partial class Views
{
    /// <summary>選んだものの詳しい内容。選んでいなければ null (+page.svelte の selQuake などと同じ選び方)</summary>
    public static DetailView? Detail(ViewInput d, DetailSources s)
    {
        if (PageRoutes.Selected(d.Query) is not { } sel) return null;
        var (kind, id) = sel;
        var back = ViewHref(d.Query, [.. Kinds.Select(k => (k.Key, (string?)null))]);
        var office = kind == "weather" && id.StartsWith(OfficePrefix, StringComparison.Ordinal) ? id[OfficePrefix.Length..] : null;
        DetailBody body;
        if (kind == "quake" && (d.Quakes.FirstOrDefault(q => q.Id == id) ?? s.Quake(id)) is { } q)
        {
            var lp = q.EventId is { Length: > 0 } ev ? d.LongPeriods.FirstOrDefault(x => x.EventId == ev && x.Status == q.Status) ?? s.LongPeriod(q) : null;
            body = QuakeOf(q, lp);
        }
        else if (kind == "tsunami" && (d.Tsunamis.FirstOrDefault(t => t.Id == id) ?? s.Tsunami(id)) is { } t) body = TsunamiOf(t, d.Now);
        else if (kind == "eew" && (AllEews(d).FirstOrDefault(e => e.EventId == id) ?? s.Eew(id)) is { } e) body = EewOf(e, s.Active(e));
        else if (kind == "volcano" && (d.Volcanoes.FirstOrDefault(x => x.Id == id) ?? s.Volcano(id)) is { } v) body = VolcanoOf(v);
        else if (kind == "foreign" && (d.ForeignQuakes.FirstOrDefault(x => x.Id == id) ?? s.Foreign(id)) is { } f) body = ForeignOf(f);
        else if (kind == "info" && (d.Advisories.FirstOrDefault(x => x.Id == id) ?? s.Advisory(id)) is { } a) body = AdvisoryOf(a);
        else
        {
            var outlooks = office is null ? [] : s.Outlooks.Where(o => o.Office.Code == office).ToList();
            var o = office is null ? null : Weathers.ByOffice(d.Warnings).FirstOrDefault(x => x.Office.Code == office);
            var lifted = o is null && office is not null && s.Lifted(office) is { } l && l.Office.Code == office ? l : null;
            if (o is not null) body = WarningOf(o, outlooks, d.Now, d.Client.HomeIchiji);
            else if (kind == "weather" && office is null && (d.WeatherInfos.FirstOrDefault(x => x.Id == id) ?? s.WeatherInfo(id)) is { } w)
                body = WeatherOf(w, d.Now, ProbabilityOf(w, d.Client, s));
            else if (outlooks.Count > 0)
                body = new OutlookDetail(
                    $"{outlooks[0].Office.Name}の警報級の可能性",
                    lifted is not null ? $"警報・注意報は {JstFull(lifted.ReportedAt)} に解除されました" : "いま出ている警報・注意報はありません",
                    OutlookOf(outlooks, d.Now, d.Client.HomeIchiji));
            else if (lifted is not null)
                body = new LiftedDetail(
                    $"{lifted.Office.Name}の警報・注意報は解除されました",
                    $"{JstFull(lifted.ReportedAt)} 発表。いま出ている警報・注意報はありません。一覧から選んでください。");
            else body = new NoneDetail();
        }
        return new DetailView(back, body);
    }

    /// <summary>
    /// スマホの形の地図のタブで、選んでいるものを出す dock (+page.svelte の dock の selected と quake)。選んでいなければ両方 null。
    /// 地震は震度のラベルと「名前・時刻」、ほかは題の 1 行 (緊急地震速報は警報か予報か。いま出ていれば塗る)
    /// </summary>
    public static (DockSelected? Selected, DockQuake? Quake) Dock(ViewInput d, DetailSources s)
    {
        if (PageRoutes.Selected(d.Query) is not { } sel) return (null, null);
        var (kind, id) = sel;
        if (kind == "quake")
        {
            if ((d.Quakes.FirstOrDefault(q => q.Id == id) ?? s.Quake(id)) is not { } q) return (new DockSelected("この情報はありません", "dock-quake dock-selected", null), null);
            var i = IntLabel(q.MaxInt, "sm");
            return (null, new DockQuake(SelectHref(d.Query, "quake", q.Id), $"{QuakeName(q)}・{Jst(QuakeTime(q))}",
                i.Hidden is null ? null : i.Text, i.Title, i.Style, i.Hidden is null ? true : null));
        }
        if (kind == "eew" && (AllEews(d).FirstOrDefault(e => e.EventId == id) ?? s.Eew(id)) is { } e)
        {
            var text = string.Join("・", new[]
            {
                e.Cancelled ? "緊急地震速報 (取消)" : e.Kind == "warning" ? "緊急地震速報 (警報) 強い揺れに警戒" : "緊急地震速報 (予報)",
                e.Cancelled ? "" : PlaceName(e.Hypocenter),
            }.Where(x => x.Length > 0));
            var tone = s.Active(e) ? (!e.Cancelled && e.Kind == "warning" ? " eew-warning" : " eew-forecast") : "";
            return (new DockSelected(text, $"dock-quake dock-selected{tone}", true), null);
        }
        var office = kind == "weather" && id.StartsWith(OfficePrefix, StringComparison.Ordinal) ? id[OfficePrefix.Length..] : null;
        string? title = null;
        if (kind == "tsunami" && (d.Tsunamis.FirstOrDefault(t => t.Id == id) ?? s.Tsunami(id)) is { } t) title = $"津波 {Jst(t.IssuedAt)}";
        else if (kind == "volcano" && (d.Volcanoes.FirstOrDefault(x => x.Id == id) ?? s.Volcano(id)) is { } v) title = $"{v.Title} {Jst(v.ReportedAt)}";
        else if (office is not null && Weathers.ByOffice(d.Warnings).FirstOrDefault(x => x.Office.Code == office) is { } o) title = $"{o.Office.Name}の警報・注意報";
        else if (kind == "weather" && office is null && (d.WeatherInfos.FirstOrDefault(x => x.Id == id) ?? s.WeatherInfo(id)) is { } w) title = $"{WeatherTitle(w)} {Jst(w.ReportedAt)}";
        else if (kind == "info" && (d.Advisories.FirstOrDefault(x => x.Id == id) ?? s.Advisory(id)) is { } a) title = $"{a.Title} {Jst(a.ReportedAt)}";
        else if (kind == "foreign" && (d.ForeignQuakes.FirstOrDefault(x => x.Id == id) ?? s.Foreign(id)) is { } f) title = $"{f.Place} {Jst(f.OriginTime)}";
        else if (office is not null && s.Outlooks.FirstOrDefault(x => x.Office.Code == office) is { } ol) title = $"{ol.Office.Name}の警報級の可能性";
        return (new DockSelected(title ?? "この情報はありません", "dock-quake dock-selected", null), null);
    }

    /// <summary>一覧と同じ緊急地震速報の並び (+page.svelte の allEews)</summary>
    static List<Eew> AllEews(ViewInput d) => d.Training
        ? [.. d.EewHistory]
        : [.. d.Eews.Where(e => !d.EewHistory.Any(h => h.EventId == e.EventId)), .. d.EewHistory.Select(h => d.Eews.FirstOrDefault(e => e.EventId == h.EventId) ?? h)];

    static string Facts(params string?[] parts) => string.Join("・", parts.Where(p => !string.IsNullOrEmpty(p)));

    static string? NonEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    // ---- ラベル (Intensity・LgClass・Grade・VolcanoLevel・WarningLevel) ----

    static LabelView IntLabel(string? i, string size) =>
        i is not null && IntensityColors.TryGetValue(i, out var c)
            ? new LabelView($"int {size} c-intensity", Style(c), $"震度{Intensity.Label(i)}", "震度", Intensity.Label(i))
            : new LabelView($"int none {size} c-intensity", null, "震度の情報なし", null, "—");

    static LabelView LgLabel(string lg) =>
        LgColors.TryGetValue(lg, out var c)
            ? new LabelView("lg c-lg", Style(c), $"長周期地震動階級{lg} ({LgWords(lg)})", "長周期地震動", $"階級{lg}")
            : new LabelView("lg none c-lg", null, LgWords(lg), null, "階級1未満");

    static LabelView Level(string? style, string text) => new("level-label", style, null, null, text);

    static LabelView GradeLabel(string grade, string? label = null) =>
        Level(Style(TsunamiColors.GetValueOrDefault(grade)), label ?? Tsunamis.GradeLabel(grade));

    static LabelView VolcanoLevel(int? level, string label) =>
        Level(Style(level is { } l && l != 0 && VolcanoColors.TryGetValue(l, out var c) ? c : new Paint("rgb(200 200 203)", "#000")), label);

    static LabelView WarningLevel(int level, string? label = null) =>
        Level(Style(WarningColors.TryGetValue(level, out var c) ? c : null), label ?? Weathers.LevelLabel(level));

    // ---- 地震 ----

    static readonly string[] IntensityOrder = [.. Enumerable.Reverse(Intensity.All).SelectMany(i => i == "5-" ? new[] { Intensity.Unreceived, i } : [i])];

    static List<LabelGroup> ByIntensity(IEnumerable<(string Int, string Name)> items) =>
        [.. IntensityOrder.Select(i => (i, names: items.Where(x => x.Int == i).Select(x => x.Name).ToList()))
            .Where(g => g.names.Count > 0)
            .Select(g => new LabelGroup(IntLabel(g.i, "sm"), string.Join("、", g.names)))];

    static List<LabelGroup> ByLg(IEnumerable<(string Lg, string Name)> items) =>
        [.. Enumerable.Reverse(LgClass.All).Where(c => c != "0")
            .Select(c => (c, names: items.Where(x => x.Lg == c).Select(x => x.Name).ToList()))
            .Where(g => g.names.Count > 0)
            .Select(g => new LabelGroup(LgLabel(g.c), string.Join("、", g.names)))];

    static string ReportKind(string kind) => kind switch
    {
        "scale" => "震度速報",
        "hypocenter" => "震源に関する情報",
        "detail" => "震源・震度に関する情報",
        "update" => "震源要素更新のお知らせ",
        "foreign" => "遠地地震に関する情報",
        "other" => "その他の情報",
        _ => kind,
    };

    static QuakeDetail QuakeOf(Quake q, LongPeriod? lp) => new()
    {
        Id = q.Id,
        Int = IntLabel(q.MaxInt, "lg"),
        Title = QuakeName(q),
        Facts = Facts($"{JstFull(q.OriginTime)} 頃 発生", MagnitudeText(q.Magnitude, q.MagnitudeText), $"深さ {DepthText(q.Hypocenter)}",
            q.Foreign ? "遠地地震" : "", StatusLabel(q.Status)),
        HypocenterSource = q.HypocenterSource is { Length: > 0 } hs ? $"震源・M・深さは {SourceName(hs)}、震度は {SourceName("p2p")}の速報です" : null,
        Cancelled = q.Cancelled,
        Provisional = q.Provisional,
        Comments = q.Comments,
        Areas = ByIntensity(q.Areas.Select(a => (a.Int, a.Name))),
        LongPeriod = lp is null ? null : LongPeriodOf(lp),
        StationsTitle = $"観測点の震度 ({q.Stations.Count} 点)",
        Stations = ByIntensity(q.Stations.Select(x => (x.Int, x.Name))),
        Reports = [.. Enumerable.Reverse(q.Reports).Select(r => new QuakeReportView(
            $"{Jst(r.ReportedAt)}・{ReportKind(r.Kind)}{(r.InfoType == "発表" ? "" : $" ({r.InfoType})")}",
            $"・{SourceName(r.Source)}", r.Cancelled == true))],
    };

    static LongPeriodView LongPeriodOf(LongPeriod lp) => new()
    {
        Summary = $"{(lp.MaxLg == "0" ? "階級 1 以上の観測はありません" : $"最大 長周期地震動階級{lp.MaxLg} ({LgWords(lp.MaxLg)})")}・{Jst(lp.ReportedAt)} 発表{(lp.Serial is { } n and not 0 ? $"・第 {n} 報" : "")}",
        Cancelled = lp.Cancelled,
        Headline = NonEmpty(lp.Headline),
        Areas = ByLg(lp.Areas.Select(a => (a.Lg, a.Name))),
        StationsTitle = $"観測点の長周期地震動階級 ({lp.Stations.Count} 点)",
        Stations = ByLg(lp.Stations.Select(x => (x.Lg, x.Sva is { } v ? $"{x.Name} ({Num(v)} cm/s)" : x.Name))),
        Url = NonEmpty(lp.Url),
    };

    // ---- 津波 ----

    static TsunamiDetail TsunamiOf(Tsunami t, double now)
    {
        TsunamiObservations Obs(string title, bool offshore) => new(title, [.. t.Observations.Where(o => o.Offshore == offshore).Select(o =>
            new TsunamiObservationRow($"{o.Station}{(o.Area is { Length: > 0 } a ? $" ({a})" : "")}",
                $"{(o.ArrivalTime is { Length: > 0 } at ? Jst(at) : "—")} {o.Initial ?? ""}", o.MaxHeightText ?? o.Condition ?? "—"))]);
        return new()
        {
            Title = $"津波 {Jst(t.IssuedAt)} 発表",
            Summary = Tsunamis.IsActive(t, now) || t.Cancelled || t.Ended ? TsunamiSummary(t, null) : null,
            Bosai = TsunamiAreasSource(t) == "jma-bosai-eqvol",
            Headline = NonEmpty(t.Headline),
            Areas = [.. Model.Merge.StableSort(t.Areas, (a, b) => Array.IndexOf(Tsunamis.Order, a.Grade) - Array.IndexOf(Tsunamis.Order, b.Grade))
                .Select(a => new TsunamiAreaRow(a.Name, GradeLabel(a.Grade, a.Grade == "none" ? a.KindName : null),
                    a.Condition ?? (a.ArrivalTime is { Length: > 0 } at ? $"{Jst(at)} 頃" : "—"), a.MaxHeightText ?? "—"))],
            Observations = [Obs("沿岸の観測", false), Obs("沖合の観測", true)],
        };
    }

    // ---- 緊急地震速報 ----

    static EewDetail EewOf(Eew e, bool active)
    {
        var sources = string.Join("、", e.Sources.Select(SourceName));
        var maxText = EewMaxIntText(e);
        var groups = PredictedGroups(e.AreaInts ?? []);
        var serial = $"第 {e.Serial} 報{(e.Final ? " (最終報)" : "")}";
        return new()
        {
            Drill = e.Status != "normal" ? (StatusLabel(e.Status), EewDrillNote(e.Status)) : null,
            Active = active,
            Tone = e.Cancelled ? "cancelled" : e.Kind == "warning" ? "warning" : "forecast",
            NowTitle = e.Cancelled ? "緊急地震速報は取り消されました" : e.Kind == "warning" ? "緊急地震速報 (警報) 強い揺れに警戒" : "緊急地震速報 (予報)",
            Title = e.Cancelled ? "緊急地震速報 (取消)" : e.Kind == "warning" ? "緊急地震速報 (警報)" : "緊急地震速報 (予報)",
            Facts = Facts($"{JstFull(e.IssuedAt)} 発表", serial, sources),
            Cancelled = e.Cancelled,
            MaxText = maxText,
            WarnAreasNow = e.Kind == "warning" && e.WarnAreas.Count > 0 ? string.Join("、", e.WarnAreas) : null,
            Groups = [.. groups.Select(g => new PredictedGroupView(g.Text, string.Join("、", g.Names)))],
            SourceLine = EewSourceLine(e),
            Assumed = e.Assumed,
            Tiny = $"{serial}・{JstClock(e.IssuedAt)} 発表・{sources}",
            Place = $"{PlaceName(e.Hypocenter)}{(e.Assumed ? " (仮定震源。震源は目安)" : "")}",
            Magnitude = MagnitudeText(e.Magnitude),
            Depth = DepthText(e.Hypocenter),
            MaxFact = maxText.Length > 0 ? maxText : "—",
            WarnAreas = e.WarnAreas.Count > 0 ? string.Join("、", e.WarnAreas) : "—",
            Predicted = maxText.Length > 0 || groups.Count > 0,
            Axis = e.Sources.Contains("axis"),
        };
    }

    // ---- 火山 ----

    static VolcanoDetail VolcanoOf(Volcano v)
    {
        var flash = v.Code == "VFVO56";
        var leveled = v.Code is "VFVO50" or "VFVO51" || flash;
        var plume = Facts(
            string.Join(" ", new[] { v.Plume?.Height, v.Plume?.SeaLevel is { Length: > 0 } sl ? $"({sl})" : "" }.Where(x => !string.IsNullOrEmpty(x))),
            v.Plume?.Direction is { Length: > 0 } dir ? $"流向 {dir}" : "");
        var ash = v.Ash is { Count: > 0 } xs ? xs.Select(a => new NameCities(a.Name, a.Cities.Count > 0 ? string.Join("、", a.Cities) : "なし")).ToList() : null;
        return new()
        {
            Title = flash ? "噴火速報" : v.Title,
            Facts = Facts(
                flash || v.Code == "VFVO50" ? "" : VolcanoLabel(v.Code),
                $"{JstFull(v.ReportedAt)} 発表",
                v.EventTime is { Length: > 0 } et ? $"{(flash || v.Code == "VFVO52" ? "噴火" : "発生")} {Jst(et)} 頃" : "",
                v.ValidUntil is { Length: > 0 } vu ? $"{Jst(vu)} まで有効" : "",
                StatusLabel(v.Status)),
            Cancelled = v.Cancelled,
            Bosai = v.Source == "jma-bosai",
            Headline = NonEmpty(v.Headline),
            Volcanoes = [.. v.Volcanoes.Select(a => new VolcanoRow(
                leveled ? VolcanoLevel(flash ? 5 : a.Level, VolcanoKindText(a.Kind)) : null,
                a.Name,
                !leveled && a.Kind.Length > 0 ? VolcanoKindText(a.Kind) : null,
                leveled && (!string.IsNullOrEmpty(a.Condition) || !string.IsNullOrEmpty(a.LastKind))
                    ? Facts(a.Condition, a.LastKind is { Length: > 0 } lk ? $"前は {VolcanoKindText(lk)}" : "")
                    : null))],
            Ash = ash,
            Targets = ash is null && (v.Warning is not null || v.Cities.Count > 0),
            WarningLine = v.Warning is { } w ? $"{w.Name}{(w.Condition is { Length: > 0 } c ? $" ({c})" : "")}" : null,
            Cities = v.Cities.Count > 0 ? string.Join("、", v.Cities) : null,
            Plume = NonEmpty(plume),
            Observation = NonEmpty(v.Observation),
            Activity = NonEmpty(v.Activity),
            Prevention = NonEmpty(v.Prevention),
            NextAdvisory = NonEmpty(v.NextAdvisory) is { } n ? Sources.ForeignJs.Trim(n) : null,
            Appendix = NonEmpty(v.Appendix),
        };
    }

    // ---- 海外の地震 ----

    static string ForeignMag(double? m, string? type) =>
        m is not { } v ? "M 不明" : $"M{Fixed(v, 1)}{(type is { Length: > 0 } t ? $" ({t})" : "")}";

    static string ForeignDepth(double? km) => km is not { } v ? "深さ 不明" : $"深さ 約 {Num(Math.Floor(v + 0.5))} km";

    static ForeignDetail ForeignOf(ForeignQuake q) => new()
    {
        Title = q.Place.Length > 0 ? q.Place : "場所は不明",
        Facts = string.Join("・", $"{JstFull(q.OriginTime)} 頃 発生", ForeignMag(q.Magnitude, q.MagType), ForeignDepth(q.DepthKm)),
        LatLon = $"緯度 {Fixed(q.Lat, 2)}・経度 {Fixed(q.Lon, 2)} (日本時間で表示)",
        Tsunami = q.Tsunami,
        Reports = [.. q.Reports.Select(r => new ForeignReportView(SourceName(r.Source),
            Facts(ForeignMag(r.Magnitude, r.MagType), ForeignDepth(r.DepthKm), r.UpdatedAt is { Length: > 0 } u ? $"{Jst(u)} 更新" : ""),
            r.Place, NonEmpty(r.Url)))],
    };

    // ---- お知らせ ----

    static AdvisoryDetail AdvisoryOf(Advisory a) => new()
    {
        Title = $"{a.Title}{(a.SerialName is { Length: > 0 } sn ? $" ({sn})" : "")}",
        Facts = Facts($"{JstFull(a.ReportedAt)} 発表", StatusLabel(a.Status)),
        Cancelled = a.Cancelled,
        Note = a.Code switch
        {
            "PTWC" => "米国の太平洋津波警報センター (PTWC) が出した参考の情報で、気象庁の発表ではありません。日本の沿岸の津波の警報・注意報・予報は、気象庁の津波の情報を確かめてください。",
            "WEPA40" => "気象庁が各国の機関に向けて出す国際津波関連情報 (北西太平洋) で、日本の沿岸の津波予報ではありません。日本の沿岸の津波の警報・注意報・予報は、気象庁の津波の情報を確かめてください。",
            _ => null,
        },
        Wolfx = a.Source == "wolfx",
        Headline = NonEmpty(a.Headline),
        Counts = a.Counts is { Count: > 0 } cs
            ? [.. cs.Select(c => new CountRow(
                !string.IsNullOrEmpty(c.Start) || !string.IsNullOrEmpty(c.End) ? $"{Jst(c.Start)} から {Jst(c.End)}" : "—",
                c.Type, c.Number is { } n ? Num(n) : "—", c.Felt is { } f ? Num(f) : "—"))]
            : null,
        Text = NonEmpty(a.Text),
        Next = NonEmpty(a.Next),
        Url = NonEmpty(a.Url),
    };

    // ---- 気象警報・注意報と早期注意情報 ----

    /// <summary>home は住んでいる地域の一次細分区域 (先に並べる)</summary>
    static OutlookView OutlookOf(List<WarningOutlook> outlooks, double now, string? home)
    {
        var today = JstDate(now);
        var office = outlooks.FirstOrDefault()?.Office.Code;
        var seen = new List<(string Code, string Name)>();
        foreach (var o in outlooks)
            foreach (var a in o.Areas)
                if (!seen.Any(x => x.Code == a.Code)) seen.Add((a.Code, a.Name));
        var latest = outlooks.Aggregate(outlooks.FirstOrDefault()?.ReportedAt ?? "",
            (t, o) => Sources.Time.Parse(o.ReportedAt) > Sources.Time.Parse(t) ? o.ReportedAt : t);
        // 住んでいる地域を先に (ほかは電文の並びのまま。OrderBy は崩さない)
        var areas = seen.OrderBy(a => a.Code == home ? 0 : 1)
            .Select(a => (a.Name, Days: Weathers.OutlookFor(outlooks, office, a.Code).Where(d => string.CompareOrdinal(d.Date, today) >= 0)
                .Select(d => $"{OutlookDay(d.Date, now)} {string.Join("・", d.Kinds.Select(k => $"{k.Name} {k.Rank}"))}").ToList()))
            .Where(a => a.Days.Count > 0).ToList();
        return new OutlookView($"{(latest.Length > 0 ? $"{JstFull(latest)} 発表・" : "")}警報を出す可能性が「高」「中」の日だけを並べます", areas);
    }

    static WarningDetail WarningOf(OfficeWarnings o, List<WarningOutlook> outlooks, double now, string? home) => new()
    {
        Title = $"{o.Office.Name}の警報・注意報",
        Updated = $"{JstFull(o.ReportedAt)} 更新",
        Bosai = o.Bosai == true,
        Kinds = [.. o.Kinds.Select(k => new LabelGroup(WarningLevel(k.Level, KindText(k.Name)), string.Join("、", k.Areas.Select(a => a.Name))))],
        Headlines = [.. o.Headlines.Select(h => new WarningHeadline(WarningPhenomenon(h.Code), $"{JstFull(h.ReportedAt)} 発表", h.Text))],
        Outlook = outlooks.Count > 0 ? OutlookOf(outlooks, now, home) : null,
    };

    // ---- 気象の報 ----

    static WeatherDetail WeatherOf(WeatherInfo w, double now, ProbabilityView? probability)
    {
        var t = w.Typhoon;
        var fcs = w.TyphoonForecasts ?? [];
        TyphoonView? typhoon = null;
        if (t is not null)
        {
            var cls = string.Join("で", new[] { t.AreaClass, t.IntensityClass }.Where(x => !string.IsNullOrEmpty(x)));
            var facts = Facts(t.NameKana, cls.Length > 0 ? cls : t.ClassName);
            typhoon = new TyphoonView
            {
                Facts = NonEmpty(facts),
                Remark = NonEmpty(t.Remark),
                Location = t.Location is { Length: > 0 } loc
                    ? $"{loc}{(t.Lat is { } lat && t.Lon is { } lon ? $" (北緯 {Num(lat)} 度・東経 {Num(lon)} 度)" : "")}"
                    : null,
                Move = !string.IsNullOrEmpty(t.Direction) || !string.IsNullOrEmpty(t.Speed) ? Facts(t.Direction, t.Speed) : null,
                Pressure = t.PressureHpa is { } p ? $"{Num(p)} hPa" : null,
                Wind = t.MaxWindMs is { } ws ? $"{Num(ws)} m/s{(t.MaxGustMs is { } g ? $" (最大瞬間風速 {Num(g)} m/s)" : "")}" : null,
                Forecasts = [.. fcs.Select(f => new TyphoonForecastRow(Jst(f.Time),
                    f.PressureHpa is { } fp ? Num(fp) : "—", f.MaxWindMs is { } fw ? Num(fw) : "—",
                    Num(CircleKm(f.Circle.Axes)), f.StormWarning is { } sw ? Num(CircleKm(sw)) : "なし"))],
                Probability = probability,
            };
        }
        var areas = w.Areas.Select(a => a.Name).Distinct().ToList();
        return new()
        {
            Title = WeatherTitle(w),
            Facts = $"{Weathers.InfoLabel(w.Kind)}・{Facts($"{JstFull(w.ReportedAt)} 発表", w.ValidUntil is { Length: > 0 } vu ? $"{Jst(vu)} まで有効" : "", StatusLabel(w.Status))}",
            Cancelled = w.Cancelled,
            Expired = Warnings.IsExpired(w, now),
            Level = w.Level is { } l && !string.IsNullOrEmpty(w.KindName) ? WarningLevel(l, KindText(w.KindName)) : null,
            KindName = w.Level is null && !string.IsNullOrEmpty(w.KindName) && (w.Kind == "bosai" || Warnings.NoteKinds.Contains(w.Kind)) ? w.KindName : null,
            Bosai = w.Source == "jma-bosai",
            Headline = NonEmpty(w.Headline),
            Typhoon = typhoon,
            Sections = [.. (w.Sections ?? []).Select(s => new WeatherSectionView(s.Title, string.Join("\n", s.Lines)))],
            Text = NonEmpty(w.Text),
            Stations = w.Stations is { Count: > 0 } st
                ? [.. st.Select(s => new RiverStationView(s.Name, Facts(s.Location, s.Base ? "基準観測所" : ""),
                    [.. s.Levels.Select(l => new RiverLevelRow(Jst(l.Time), KindText(l.Label), WaterLevelText(l.M)))],
                    s.Criteria.Count > 0 ? $"基準の水位: {string.Join("・", s.Criteria.Select(c => $"{KindText(c.Name)} {WaterLevelText(c.M)}"))}" : null))]
                : null,
            AreasTitle = w.Kind == "flood" ? "河川と府県" : "対象の地域",
            Areas = areas.Count > 0 ? string.Join("、", areas) : null,
        };
    }

    /// <summary>
    /// 住んでいる地域が暴風域に入る確率の節 (TyphoonSection.svelte)。通常の報で取消でなく予報があるときだけ出す。
    /// 住んでいる地域が無ければ選ぶよう促す文、確率をまだ受けていなければその文、受けていれば地域の分 (typhoon-prob.ts の homeProbability)
    /// </summary>
    public static ProbabilityView? ProbabilityOf(WeatherInfo w, ClientPrefs c, DetailSources s)
    {
        if (w.Typhoon is null || w.Status != "normal" || w.Cancelled || (w.TyphoonForecasts ?? []).Count == 0) return null;
        if (!c.HasHome || c.HomeCode is not { Length: > 0 } code) return new() { Note = "「通知」で住んでいる地域を選ぶと、その地域が暴風域に入る確率を出します。" };
        if (s.TyphoonProbability(w.Series) is not { } prob) return new() { Note = "この台風の暴風域に入る確率は、まだ受けていません。" };
        if (s.ProbabilityArea(code) is not { } area || c.HomeName is not { } name) return new();
        var a = prob.Areas.GetValueOrDefault(area);
        static string Plus(string iso, double hours) =>
            DateTimeOffset.FromUnixTimeMilliseconds((long)(Sources.Time.Parse(iso) + hours * 3_600_000)).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        static string Tail(string t) => t.Length > 5 ? t[^5..] : t;
        static double At(List<double>? xs, int i) => xs is not null && i < xs.Count ? xs[i] : 0;
        var all = prob.StepTimes.Select((from, i) => (From: from, To: i + 1 < prob.StepTimes.Count ? prob.StepTimes[i + 1] : Plus(from, 3), P: At(a?.Steps, i))).ToList();
        var first = all.FindIndex(x => x.P > 0);
        var last = all.FindLastIndex(x => x.P > 0);
        return new()
        {
            Name = a?.Name ?? name,
            At = Jst(prob.ReportedAt),
            Zero = a is null,
            Days = [.. prob.DayHours.Select((h, i) => (Num(h), Jst(Plus(prob.BaseTime, h)), Num(At(a?.Days, i))))],
            Steps = first < 0 ? [] : [.. all[first..(last + 1)].Select(x => ($"{Jst(x.From)}〜{Tail(Jst(x.To))}", Num(x.P)))],
        };
    }
}
