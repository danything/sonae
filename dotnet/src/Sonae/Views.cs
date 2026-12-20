using System.Text.Json;
using System.Text.Json.Serialization;
using Sonae.Model;
using static Sonae.Model.Format;

namespace Sonae;

// 画面の値 (view)。Razor の slice (Slices/) が HTML を描くのにも、`/api/page?view=1` で TS (src/web/bind.ts) が入れ物を埋めるのにも使う。
// 字はみな整形済み (TS は行の字を作らない)。形は src/web/page/timeline.ts・state.ts と同じ (golden の view で確かめる)。
// JS 無しでも同じ形になるよう、端末に覚えるもの (出す種類・住んでいる地域) と検索の言葉は既定 (全部・無し・空) で作る

/// <summary>画面の値の材料 (Store から読んだもの・今の query・時刻)</summary>
public sealed record ViewInput
{
    public required IReadOnlyList<Quake> Quakes { get; init; }
    public required IReadOnlyList<Tsunami> Tsunamis { get; init; }
    public required IReadOnlyList<Eew> Eews { get; init; }
    /// <summary>緊急地震速報の履歴 (PageRoutes の eewHistory)</summary>
    public required IReadOnlyList<Eew> EewHistory { get; init; }
    public required bool Training { get; init; }
    public required IReadOnlyList<Volcano> Volcanoes { get; init; }
    public required IReadOnlyList<Advisory> Advisories { get; init; }
    public required IReadOnlyList<ForeignQuake> ForeignQuakes { get; init; }
    public required IReadOnlyList<LongPeriod> LongPeriods { get; init; }
    /// <summary>いま出ている警報・注意報 (出ている市町村等のあるもの)</summary>
    public required IReadOnlyList<WeatherWarning> Warnings { get; init; }
    public required IReadOnlyList<WeatherInfo> WeatherInfos { get; init; }
    public required IReadOnlyList<KeyValuePair<string, string>> Query { get; init; }
    public required double Now { get; init; }
    /// <summary>情報源ごとの受信 (受信の状態・注意の印・一覧の先頭の受けられていない源)</summary>
    public IReadOnlyList<SourceStatus> Statuses { get; init; } = [];
    /// <summary>中継の源の様子</summary>
    public IReadOnlyList<RelayStatus> Relay { get; init; } = [];
    /// <summary>警戒レベルの出ている火山 (Store の VolcanoLevels。一覧の先頭に噴火警報を貼る)</summary>
    public IReadOnlyList<Volcano> VolcanoLevels { get; init; } = [];
    /// <summary>画面が開いた後 (`view=1`) の値か。いま出ている緊急地震速報は、そのときだけ一覧の先頭に貼る (Bun 版は browser のときだけ)</summary>
    public bool Live { get; init; }
    /// <summary>選んだものの時刻 (一覧の材料に無いとき。PageRoutes が Store から引く)。カレンダーの選んだ日</summary>
    public string? PickedAt { get; init; }
}

/// <summary>画面の値 (`/api/page?view=1` の view)。足すときは TS の golden (dotnet/compare/golden/view.ts) も同じに足す</summary>
public sealed record PageView
{
    /// <summary>一覧: 日の見出し (tpl = day) と、その日の行の並び (rows) を交互に。data-list="timeline" に入れる</summary>
    public required List<TimelineItem> Timeline { get; init; }
    /// <summary>種類ごとの数 (チップ)。all は「すべて」</summary>
    public required Dictionary<string, int> Counts { get; init; }

    // ---- 一覧の列 (Views.List.cs・Slices/List.cshtml) ----
    /// <summary>一覧の箱の aria-label (選んでいれば「詳しい内容」)</summary>
    public string PaneLabel { get; init; } = "一覧";
    /// <summary>何も選んでいない (一覧を出す) なら true。選んでいれば null</summary>
    public bool? Listing { get; init; }
    /// <summary>「出典と注意」を開くリンク (いまの query に about=1)</summary>
    public string AboutHref { get; init; } = "/?about=1";
    /// <summary>種類で絞るチップ (「すべて」と各種類)</summary>
    public List<ChipView> Chips { get; init; } = [];
    /// <summary>一覧の先頭に貼るもの。無ければ null (入れ物ごと置かない)</summary>
    public List<PinnedItem>? Pinned { get; init; }
    /// <summary>スマホの形の dock に、何も選んでいないときに貼るもの (pinFirst)</summary>
    public DockPin? DockPin { get; init; }
    /// <summary>一覧が空なら true と、そのときの文</summary>
    public bool? Empty { get; init; }
    public string? EmptyTitle { get; init; }
    public string? EmptyNote { get; init; }
    /// <summary>カレンダーの初めの姿 (TS が描き直すので JSON には出さない)</summary>
    [JsonIgnore]
    public CalendarView? Calendar { get; init; }

    // ---- ヘッダー・dock・下のタブ・「出典と注意」(Views.Header.cs) ----
    /// <summary>初めのタブ (スマホの形)。選んだもので開いたら "list"、ほかは "map"</summary>
    public string? Tab { get; init; }
    /// <summary>受信の問題 (情報源か中継が取れていない)。無ければ null。画面への配信 (SSE) が切れているかは TS が足す</summary>
    public bool? Trouble { get; init; }
    /// <summary>一覧の先頭の、受けられていない情報源の 1 行 (List.cshtml の data-if="receiveGapLine"。文全体)。無ければ null</summary>
    public string? ReceiveGapLine { get; init; }
    /// <summary>
    /// 受信の状態の行 (data-list="statusRows")。情報源 (無ければ「受信を開始していません」の tpl = "none" の 1 行) の後に、
    /// まだ誰も読んでいないものを除いた中継の源 (tpl = "relay")
    /// </summary>
    public List<StatusRow>? StatusRows { get; init; }
    /// <summary>AXIS を受ける設定か (注意文と出典を足す)。でなければ null</summary>
    public bool? AxisOn { get; init; }
}

/// <summary>受信の状態の 1 行 (StatusList.svelte)。Via が null ならつなぎ方を出さない。Title は最後の誤り</summary>
public sealed record StatusRow
{
    public required string Key { get; init; }
    /// <summary>null は情報源、"relay" は中継の源、"none" は「受信を開始していません」(字は持たない)</summary>
    public string? Tpl { get; init; }
    public string? Label { get; init; }
    public string? Via { get; init; }
    public string? Text { get; init; }
    /// <summary>`side-sub num` か、注意の色の `side-sub num bad`</summary>
    public string? Class { get; init; }
    public string? Title { get; init; }
}

/// <summary>一覧の 1 つ。日の見出し (Tpl = "day"・Id・Label) か、その日の行の並び (Rows)</summary>
public sealed record TimelineItem
{
    public required string Key { get; init; }
    public string? Tpl { get; init; }
    public string? Id { get; init; }
    public string? Label { get; init; }
    public List<RowView>? Rows { get; init; }
}

/// <summary>一覧の 1 行 (Slices/Row.cshtml)。左のラベルは Int (震度)・IntNone (震度なし)・Level (段のラベル) のどれか 1 つか無し</summary>
public sealed record RowView
{
    public required string Key { get; init; }
    public required string Href { get; init; }
    /// <summary>選んでいる行は "true" (aria-current)。ほかは null</summary>
    public string? Current { get; init; }
    public required string Time { get; init; }
    public required string Title { get; init; }
    public required string Meta { get; init; }
    /// <summary>震度のラベルの字 (「5弱」)</summary>
    public string? Int { get; init; }
    public string? IntTitle { get; init; }
    public string? IntStyle { get; init; }
    /// <summary>震度の情報の無い地震 (「—」)</summary>
    public bool? IntNone { get; init; }
    /// <summary>津波の区分・火山や気象の段のラベルの字</summary>
    public string? Level { get; init; }
    public string? LevelStyle { get; init; }
    /// <summary>状態のバッジ (取消・速報など)。無ければ null (入れ物ごと置かない)</summary>
    public List<TagView>? Tags { get; init; }
}

public sealed record TagView(string Key, string Label, string Class);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PageView))]
public sealed partial class ViewJson : JsonSerializerContext;

public static partial class Views
{
    static readonly JsonSerializerOptions Options = new(Json.Options) { TypeInfoResolver = ViewJson.Default };

    public static string Write(PageView v) =>
        JsonSerializer.Serialize(v, (System.Text.Json.Serialization.Metadata.JsonTypeInfo<PageView>)Options.GetTypeInfo(typeof(PageView)));

    public static string QuakeTime(Quake q) => q.OriginTime ?? q.UpdatedAt;

    /// <summary>画面の値を作る</summary>
    public static PageView Of(ViewInput d)
    {
        var selected = PageRoutes.Selected(d.Query);
        bool IsSel(string kind, string id) => selected is { } s && s.Kind == kind && s.Id == id;
        string HrefOf(string kind, string id) => SelectHref(d.Query, kind, id);

        // state.ts の一覧の材料 (検索の言葉は空なので絞らない)
        var eews = d.Training
            ? d.EewHistory.ToList()
            : [.. d.Eews.Where(e => !d.EewHistory.Any(h => h.EventId == e.EventId)), .. d.EewHistory.Select(h => d.Eews.FirstOrDefault(e => e.EventId == h.EventId) ?? h)];
        var offices = Weathers.ByOffice(d.Warnings);
        var weathers = Weathers.CollapseNotes(d.WeatherInfos);
        // 住んでいる地域は端末に覚えるので、サーバーでは「無し」(ほかの府県の解説は全部隠す)
        bool FarNote(WeatherInfo x) => Weathers.IsFarNote(x, null, null, false);
        LongPeriod? LongPeriodOf(Quake q) =>
            q.EventId is { Length: > 0 } ev ? d.LongPeriods.FirstOrDefault(lp => lp.EventId == ev && lp.Status == q.Status) : null;

        var items = new List<(string At, Func<RowView> Row)>();
        void Add<T>(string kind, IEnumerable<T> xs, Func<T, string?> at, Func<T, RowView> make)
        {
            // 行の鍵には種類を付ける (地震と、その地震の津波は、どちらも id が地震識別番号)
            foreach (var x in xs) items.Add((at(x) ?? "", () => { var r = make(x); return r with { Key = $"{kind}:{r.Key}" }; }));
        }

        RowView Row(string key, string kind, string id, string time, string title, string meta, List<TagView>? tags = null) => new()
        {
            Key = key,
            Href = HrefOf(kind, id),
            Current = IsSel(kind, id) ? "true" : null,
            Time = time,
            Title = title,
            Meta = meta,
            Tags = tags is { Count: > 0 } ? tags : null,
        };
        static string Join(params string?[] parts) => string.Join("・", parts.Where(p => !string.IsNullOrEmpty(p)));
        static IEnumerable<TagView> If(bool on, string label, string tone) =>
            on ? [new TagView(label, label, tone.Length > 0 ? $"tag {tone}" : "tag")] : [];

        RowView QuakeRow(Quake q)
        {
            var lp = LongPeriodOf(q);
            var r = Row(q.Id, "quake", q.Id, JstTime(QuakeTime(q)), QuakeName(q),
                Join(MagnitudeText(q.Magnitude, q.MagnitudeText), $"深さ {DepthText(q.Hypocenter)}", q.Foreign ? "遠地地震" : "",
                    lp is { Cancelled: false } && lp.MaxLg != "0" ? $"長周期地震動階級{lp.MaxLg}" : ""),
                [.. If(q.Cancelled, "取消", "error"), .. If(q.Provisional, "速報", "info")]);
            return WithIntensity(r, q.MaxInt);
        }
        RowView TsunamiRow(Tsunami t)
        {
            var top = Tsunamis.Top(t);
            var active = Tsunamis.IsActive(t, d.Now);
            var r = Row(t.Id, "tsunami", t.Id, JstTime(t.IssuedAt),
                t.Cancelled ? "津波の情報 (取消)" : t.Ended ? "津波の警報・注意報・予報の解除" : active ? Tsunamis.GradeLabel(top) : "終わった津波予報",
                string.Join("、", t.Areas.Where(a => a.Grade != "none").Select(a => a.Name)),
                [.. If(t.Provisional, "速報", "info")]);
            return active ? WithLevel(r, Tsunamis.GradeLabel(top), Get(TsunamiColors, top)) : r;
        }
        RowView EewRow(Eew e) => Row($"{e.EventId}-{e.Status}", "eew", e.EventId, JstClock(e.IssuedAt), PlaceName(e.Hypocenter),
            Join(e.Kind == "warning" ? "緊急地震速報 (警報)" : "緊急地震速報 (予報)", $"第 {e.Serial} 報{(e.Final ? " (最終報)" : "")}",
                e.Magnitude is not null ? MagnitudeText(e.Magnitude) : "", EewMaxIntLine(e), e.WarnAreas.Count > 0 ? string.Join("、", e.WarnAreas) : ""),
            [.. If(e.Cancelled, "取消", "error"), .. If(e.Status != "normal", StatusLabel(e.Status), "")]);
        RowView VolcanoRow(Volcano x)
        {
            var flash = x.Code == "VFVO56";
            var warning = x.Code == "VFVO50";
            var first = x.Volcanoes.FirstOrDefault();
            var top = Model.Volcanoes.Top(x);
            var meta = flash
                ? Sources.ForeignJs.Trim(Angle(x.Headline))
                : warning
                    ? Join(first?.Condition, string.Join("、", x.Cities.Take(4)))
                    : Join(VolcanoLabel(x.Code), VolcanoMeta(x));
            var r = Row(x.Id, "volcano", x.Id, JstTime(x.EventTime ?? x.ReportedAt),
                flash ? $"{string.Join("・", x.Volcanoes.Select(a => a.Name))} 噴火速報" : x.Title, meta,
                [.. If(x.Cancelled, "取消", "error")]);
            if (flash) return WithVolcano(r, 5, "噴火速報");
            if (warning || top > 0) return WithVolcano(r, top > 0 ? top : null, first is not null ? VolcanoKindText(first.Kind) : "火山");
            return r;
        }
        RowView OfficeRow(OfficeWarnings o)
        {
            var id = $"{OfficePrefix}{o.Office.Code}";
            var r = Row(id, "weather", id, JstTime(o.ReportedAt), $"{o.Office.Name}の警報・注意報", string.Join("・", o.Kinds.Select(k => KindText(k.Name))));
            return WithLevel(r, Weathers.LevelLabel(o.Top), Get(WarningColors, o.Top));
        }
        RowView WeatherRow(WeatherInfo x)
        {
            var expired = Warnings.IsExpired(x, d.Now);
            var r = Row(x.Id, "weather", x.Id, JstTime(x.ReportedAt), WeatherTitle(x),
                Join(Weathers.InfoLabel(x.Kind), x.Typhoon?.Remark ?? "", x.Kind == "bosai" ? x.KindName : "", FloodStationsText(x), OneLine(x.Headline)),
                [.. If(x.Cancelled, "取消", "error"), .. If(expired, "有効期限切れ", "")]);
            if (x.Level is { } level && level > 0)
            {
                var label = KindText(x.KindName ?? "");
                return WithLevel(r, label.Length > 0 ? label : Weathers.LevelLabel(level), Get(WarningColors, level));
            }
            return r;
        }
        RowView ForeignRow(ForeignQuake x) => Row(x.Id, "foreign", x.Id, JstTime(x.OriginTime), x.Place.Length > 0 ? x.Place : "場所は不明",
            Join("海外の地震", x.Magnitude is { } m ? $"M{Sources.ForeignJs.ToFixed(m, 1)}" : "",
                x.DepthKm is { } km ? $"深さ 約 {Json.NumberText(Math.Floor(km + 0.5))} km" : "",
                string.Join("・", x.Reports.Select(r => ForeignSourceShort(r.Source)))));
        RowView InfoRow(Advisory a) => Row(a.Id, "info", a.Id, JstTime(a.ReportedAt),
            a.SerialName is { Length: > 0 } ? $"{a.Title} ({a.SerialName})" : a.Title, a.Headline, [.. If(a.Cancelled, "取消", "error")]);

        Add("quake", d.Quakes, QuakeTime, QuakeRow);
        Add("tsunami", d.Tsunamis, t => t.IssuedAt, TsunamiRow);
        Add("eew", eews, e => e.IssuedAt, EewRow);
        Add("volcano", d.Volcanoes, x => x.EventTime ?? x.ReportedAt, VolcanoRow);
        Add("weather", offices, o => o.ReportedAt, OfficeRow);
        Add("weather", weathers.Where(x => !FarNote(x)), x => x.ReportedAt, WeatherRow);
        Add("foreign", d.ForeignQuakes, x => x.OriginTime, ForeignRow);
        Add("info", d.Advisories, a => a.ReportedAt, InfoRow);

        var timeline = new List<TimelineItem>();
        var days = new List<(string Day, int Rows)>();
        foreach (var (day, group) in GroupByDay(NewestFirst(items, x => x.At), x => x.At))
        {
            days.Add((day, group.Count));
            timeline.Add(new TimelineItem { Key = $"day:{day}", Tpl = "day", Id = $"day-{day}", Label = DayLabel(day) });
            timeline.Add(new TimelineItem { Key = $"rows:{day}", Rows = [.. group.Select(x => x.Row())] });
        }

        var counts = new Dictionary<string, int>
        {
            ["quake"] = d.Quakes.Count,
            ["tsunami"] = d.Tsunamis.Count,
            ["eew"] = eews.Count,
            ["volcano"] = d.Volcanoes.Count,
            ["weather"] = offices.Count + weathers.Count,
            ["foreign"] = d.ForeignQuakes.Count,
            ["info"] = d.Advisories.Count,
        };
        counts["all"] = counts.Values.Sum() - weathers.Count(FarNote);

        return WithHeader(WithList(new PageView { Timeline = timeline, Counts = counts }, d, selected, eews, offices, days), d, selected is not null);
    }

    static RowView WithIntensity(RowView r, string? i) =>
        i is not null && IntensityColors.TryGetValue(i, out var c)
            ? r with { Int = Intensity.Label(i), IntTitle = $"震度{Intensity.Label(i)}", IntStyle = Style(c) }
            : r with { IntNone = true };

    static Paint? Get<TKey>(Dictionary<TKey, Paint> colors, TKey key) where TKey : notnull => colors.TryGetValue(key, out var c) ? c : null;

    static RowView WithLevel(RowView r, string label, Paint? c) => r with { Level = label, LevelStyle = Style(c) };

    static RowView WithVolcano(RowView r, int? level, string label) =>
        r with { Level = label, LevelStyle = Style(level is { } l && VolcanoColors.TryGetValue(l, out var c) ? c : new Paint("rgb(200 200 203)", "#000")) };

    static string VolcanoLabel(string code) => code switch
    {
        "VFVO50" => "噴火警報・予報",
        "VFVO51" => "火山の状況に関する解説情報",
        "VFVO52" => "噴火に関する火山観測報",
        "VFVO53" => "降灰予報 (定時)",
        "VFVO54" => "降灰予報 (速報)",
        "VFVO55" => "降灰予報 (詳細)",
        "VFVO56" => "噴火速報",
        "VFVO60" => "推定噴煙流向報",
        _ => "",
    };

    static string Angle(string s) => s.Replace('＜', ' ').Replace('＞', ' ');

    static string OneLine(string s) => Sources.ForeignJs.Trim(Spaces().Replace(s, " "));

    [System.Text.RegularExpressions.GeneratedRegex(Sources.ForeignJs.Space + "+")]
    private static partial System.Text.RegularExpressions.Regex Spaces();

    /// <summary>噴火警報・予報と噴火速報でない火山の行の補足 (見出しの 1 行目か、噴煙)</summary>
    static string VolcanoMeta(Volcano x)
    {
        var head = OneLine(Angle(x.Headline));
        if (head.Length > 0 && x.Code != "VFVO52") return head;
        return string.Join("・", new[] { x.Plume?.Height, x.Plume?.Direction }.Where(p => !string.IsNullOrEmpty(p)));
    }
}

/// <summary>Slices/Row.cshtml に渡すもの。Row が null なら `&lt;template&gt;` に入れる型 (値の無い、印だけの形)</summary>
public sealed record RowSlot(RowView? Row);
