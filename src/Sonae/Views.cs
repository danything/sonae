using System.Text.Json;
using System.Text.Json.Serialization;
using Sonae.Model;
using static Sonae.Model.Format;

namespace Sonae;

// 画面の値 (view)。Razor の slice (Slices/) が HTML を描くのにも、`/api/page?view=1` で TS (src/web/bind.ts) が入れ物を埋めるのにも使う。
// 字はみな整形済み (TS は行の字を作らない)。形は src/web/boot.ts の PageView と同じ (golden の view で確かめる)。
// JS 無しでも同じ形になるよう、端末に覚えるもの (出す種類・住んでいる地域) と検索の言葉は既定 (全部・無し・空) で作る。
// 画面が開いた後は、TS がそれを /api/page?view=1 の query (only・find・home。ClientPrefs) で渡し、絞った値を受ける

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
    /// <summary>画面が開いた後 (`view=1`) の値か。いま出ている緊急地震速報は、そのときだけ一覧の先頭に貼る</summary>
    public bool Live { get; init; }
    /// <summary>選んだものの時刻 (一覧の材料に無いとき。PageRoutes が Store から引く)。カレンダーの選んだ日</summary>
    public string? PickedAt { get; init; }
    /// <summary>早期注意情報 (住んでいる地域の警報級の可能性の 1 行)</summary>
    public IReadOnlyList<WarningOutlook> Outlooks { get; init; } = [];
    /// <summary>端末に覚えるもの (出す種類・検索の言葉・住んでいる地域)。Query からは外してある (ClientPrefs.Split)</summary>
    public ClientPrefs Client { get; init; } = ClientPrefs.None;
    /// <summary>公開モード (<see cref="PublicMode"/>)</summary>
    public bool Public { get; init; }
}

/// <summary>
/// 端末に覚えるもの (出す種類・検索の言葉・住んでいる地域)。画面の URL には入れず、TS (src/web/page/client.ts) が /api/page?view=1 に
/// only (種類)・find (検索の言葉)・home (住んでいる地域の「市町村等,府県予報区,一次細分区域」のコード)・
/// place (ほかの地域とお出かけ先。同じ形で、地域の数だけ) で足す。
/// 地域に付けた名前 (「実家」など) は受け取らず、TS が画面で当てる (src/web/page/client.ts の nameOutlooks)。
/// now は端末の時計 (エポックのミリ秒)。view=1 は「いま出ている」と有効期限をこの時計で決める
/// </summary>
public sealed record ClientPrefs(string? Only, string Find, string? HomeCode, string? HomeOffice, string? HomeIchiji, double? Now = null)
{
    public static readonly ClientPrefs None = new(null, "", null, null, null);

    static readonly string[] Keys = ["only", "find", "home", "place", "now"];

    /// <summary>地域 1 つ (ClientPrefs の home・place)</summary>
    public sealed record PlaceRef(string? Office, string? Ichiji);

    /// <summary>ほかの地域とお出かけ先</summary>
    public IReadOnlyList<PlaceRef> Others { get; init; } = [];

    public bool HasHome => HomeCode is not null;

    /// <summary>登録した地域の全部 (住んでいる地域が先頭)</summary>
    public IEnumerable<PlaceRef> Places => HasHome ? Others.Prepend(new(HomeOffice, HomeIchiji)) : Others;

    /// <summary>この府県予報区にある、登録した地域の一次細分区域 (その並びを先に出す)</summary>
    public string? IchijiIn(string? office) => Places.FirstOrDefault(p => p.Office == office)?.Ichiji ?? HomeIchiji;

    /// <summary>種類 k を出しているか (only が無ければ全部)</summary>
    public bool Shown(string k) => Only is null || Only == k;

    /// <summary>query から端末に覚えるものを取り出し、残りの query (画面の URL のもの) と分ける</summary>
    public static (IReadOnlyList<KeyValuePair<string, string>> Query, ClientPrefs Client) Split(IReadOnlyList<KeyValuePair<string, string>> query)
    {
        string? Get(string key) => query.FirstOrDefault(p => p.Key == key) is { Key: not null } hit ? hit.Value : null;
        var only = Get("only") is { } o && Format.Kinds.Any(k => k.Kind == o) ? o : null;
        static string? At(string[] parts, int i) => i < parts.Length && parts[i].Length > 0 ? parts[i] : null;
        var home = Get("home")?.Split(',');
        string? Part(int i) => home is null ? null : At(home, i);
        var now = double.TryParse(Get("now"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n > 0 ? n : (double?)null;
        var client = new ClientPrefs(only, Get("find") ?? "", home is null ? null : Part(0) ?? "", Part(1), Part(2), now)
        {
            Others = [.. query.Where(p => p.Key == "place").Take(PushPrefsJson.PlacesMax + 1).Select(p => p.Value.Split(',')).Select(p => new PlaceRef(At(p, 1), At(p, 2)))],
        };
        return ([.. query.Where(p => !Keys.Contains(p.Key))], client);
    }
}

/// <summary>登録した地域の警報級の可能性の 1 行</summary>
public sealed record OutlookLine(string Key, string Label, string Text, string Href);

/// <summary>画面の値 (`/api/page?view=1` の view)。足すときは golden (tests/Sonae.Tests/Golden/view.json) も手で足す</summary>
public sealed record PageView
{
    /// <summary>一覧: 日ごとのまとまり (日の見出しとその日の行の並び)。data-list="timeline" に入れる</summary>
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
    /// <summary>登録した地域の警報級の可能性 (List.cshtml の data-list="outlooks"。「今日 大雨 中」など)。地域ごとに 1 行で、同じ区域は先の 1 つだけ</summary>
    public List<OutlookLine>? Outlooks { get; init; }
    /// <summary>スマホの形の地図のタブで、地震でないものを選んでいるときの dock の 1 行 (Dock.cshtml の data-if="dockSelected")</summary>
    public DockSelected? DockSelected { get; init; }
    /// <summary>スマホの形の地図のタブで、地震を選んでいるときの dock (Dock.cshtml の data-if="dockQuake")</summary>
    public DockQuake? DockQuake { get; init; }
    /// <summary>
    /// 有効期限 (ms) のいちばん近いもの。過ぎたら TS が読み直す (気象の報の「有効期限切れ」・いま出ている緊急地震速報・津波の予報)。
    /// 無ければ null
    /// </summary>
    public double? Expires { get; init; }
}

/// <summary>dock の、地震でないものを選んでいるときの 1 行。Class はいま出ている緊急地震速報の塗り。Eew は ⚠ を付けるか</summary>
public sealed record DockSelected(string Text, string Class, bool? Eew);

/// <summary>dock の、選んだ地震 (震度のラベル (sm) と「名前・時刻」)</summary>
public sealed record DockQuake(string Href, string Text, string? Int, string? IntTitle, string? IntStyle, bool? IntNone);

/// <summary>受信の状態の 1 行 (Slices/StatusList.cshtml)。Via が null ならつなぎ方を出さない。Title は最後の誤り</summary>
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

/// <summary>
/// 一覧の 1 日。見出し (Id・Label) とその日の行の並び (Rows)。見出しを日ごとの箱に入れるのは、貼り付く見出しを
/// その日の行の間だけに留めるため (箱が無いと、過ぎた日の見出しが一覧の上に貼り付いたまま重なる)
/// </summary>
public sealed record TimelineItem
{
    public required string Key { get; init; }
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required List<RowView> Rows { get; init; }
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

        // 一覧の材料 (検索の言葉で絞る。JS 無しと最初の HTML では言葉は空)
        var c = d.Client;
        bool Find(params IEnumerable<string?> texts) => Matches(c.Find, texts);
        var allEews = d.Training
            ? d.EewHistory.ToList()
            : [.. d.Eews.Where(e => !d.EewHistory.Any(h => h.EventId == e.EventId)), .. d.EewHistory.Select(h => d.Eews.FirstOrDefault(e => e.EventId == h.EventId) ?? h)];
        var eews = allEews.Where(e => Find([e.Hypocenter?.Name, .. e.WarnAreas])).ToList();
        var quakes = d.Quakes.Where(q => Find([q.Hypocenter?.Name, .. q.Areas.Select(a => a.Name)])).ToList();
        var tsunamis = d.Tsunamis.Where(t => Find([t.Headline, .. t.Areas.Select(a => a.Name)])).ToList();
        var volcanoes = d.Volcanoes.Where(x => Find([x.Title, x.Headline, .. x.Volcanoes.Select(a => a.Name), .. x.Cities])).ToList();
        var foreigns = d.ForeignQuakes.Where(x => Find([x.Place, .. x.Reports.Select(r => r.Place)])).ToList();
        var infos = d.Advisories.Where(a => Find(a.Title, a.Headline, a.SerialName, a.Text)).ToList();
        var offices = Weathers.ByOffice(d.Warnings)
            .Where(o => Find([o.Office.Name, .. o.Kinds.Select(k => k.Name), .. o.Kinds.SelectMany(k => k.Areas.Select(a => a.Name))])).ToList();
        var weathers = Weathers.CollapseNotes(d.WeatherInfos)
            .Where(x => Find([x.Title, x.Headline, x.KindName, .. x.Areas.Select(a => a.Name), .. (x.Stations ?? []).Select(s => s.Name)])).ToList();
        // 住んでいる地域が無ければ (JS 無し・最初の HTML)、ほかの府県の解説は全部隠す
        var places = c.Places.ToList();
        bool FarNote(WeatherInfo x) => places.Count == 0 ? Weathers.IsFarNote(x, null, null, false) : places.All(p => Weathers.IsFarNote(x, p.Office, p.Ichiji, true));
        LongPeriod? LongPeriodOf(Quake q) =>
            q.EventId is { Length: > 0 } ev ? d.LongPeriods.FirstOrDefault(lp => lp.EventId == ev && lp.Status == q.Status) : null;

        var items = new List<(string At, Func<RowView> Row)>();
        void Add<T>(string kind, IEnumerable<T> xs, Func<T, string?> at, Func<T, RowView> make)
        {
            if (!c.Shown(kind)) return;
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
                x.DepthKm is { } km ? $"深さ 約 {JsNumber.Text(Math.Floor(km + 0.5))} km" : "",
                string.Join("・", x.Reports.Select(r => ForeignSourceShort(r.Source)))));
        RowView InfoRow(Advisory a) => Row(a.Id, "info", a.Id, JstTime(a.ReportedAt),
            a.SerialName is { Length: > 0 } ? $"{a.Title} ({a.SerialName})" : a.Title, a.Headline, [.. If(a.Cancelled, "取消", "error")]);

        Add("quake", quakes, QuakeTime, QuakeRow);
        Add("tsunami", tsunamis, t => t.IssuedAt, TsunamiRow);
        Add("eew", eews, e => e.IssuedAt, EewRow);
        Add("volcano", volcanoes, x => x.EventTime ?? x.ReportedAt, VolcanoRow);
        Add("weather", offices, o => o.ReportedAt, OfficeRow);
        Add("weather", c.Only == "weather" ? weathers : weathers.Where(x => !FarNote(x)), x => x.ReportedAt, WeatherRow);
        Add("foreign", foreigns, x => x.OriginTime, ForeignRow);
        Add("info", infos, a => a.ReportedAt, InfoRow);

        var timeline = new List<TimelineItem>();
        var days = new List<(string Day, int Rows)>();
        foreach (var (day, group) in GroupByDay(NewestFirst(items, x => x.At), x => x.At))
        {
            days.Add((day, group.Count));
            timeline.Add(new TimelineItem { Key = $"day:{day}", Id = $"day-{day}", Label = DayLabel(day), Rows = [.. group.Select(x => x.Row())] });
        }

        var counts = new Dictionary<string, int>
        {
            ["quake"] = quakes.Count,
            ["tsunami"] = tsunamis.Count,
            ["eew"] = eews.Count,
            ["volcano"] = volcanoes.Count,
            ["weather"] = offices.Count + weathers.Count,
            ["foreign"] = foreigns.Count,
            ["info"] = infos.Count,
        };
        counts["all"] = counts.Values.Sum() - weathers.Count(FarNote);

        // 有効期限: 気象の報の「有効期限切れ」の替わる時刻
        double? expires = null;
        foreach (var x in weathers)
            if (x.ValidUntil is { } until && Sources.Time.Parse(until) is var ms && ms > d.Now && (expires is null || ms < expires)) expires = ms;
        var v = WithList(new PageView { Timeline = timeline, Counts = counts, Expires = expires }, d, selected, allEews, Weathers.ByOffice(d.Warnings), days);
        return WithHeader(v, d, selected is not null);
    }

    /// <summary>view.ts の matches (言葉を空白で分け、どれも texts のどれかに含む。大文字と小文字は区別しない)</summary>
    public static bool Matches(string query, IEnumerable<string?> texts)
    {
        var words = query.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        var hay = string.Join(" ", texts.Where(t => !string.IsNullOrEmpty(t))).ToLowerInvariant();
        return words.All(w => hay.Contains(w, StringComparison.Ordinal));
    }

    static RowView WithIntensity(RowView r, string? i) =>
        i is not null && IntensityColors.TryGetValue(i, out var c)
            ? r with { Int = Intensity.Label(i), IntTitle = $"震度{Intensity.Label(i)}", IntStyle = Style(c) }
            : r with { IntNone = true };

    static Paint? Get<TKey>(Dictionary<TKey, Paint> colors, TKey key) where TKey : notnull => colors.TryGetValue(key, out var c) ? c : null;

    static RowView WithLevel(RowView r, string label, Paint? c) => r with { Level = label, LevelStyle = Style(c) };

    static RowView WithVolcano(RowView r, int? level, string label) =>
        r with { Level = label, LevelStyle = Style(level is { } l && VolcanoColors.TryGetValue(l, out var c) ? c : new Paint("rgb(200 200 203)", "#000")) };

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
