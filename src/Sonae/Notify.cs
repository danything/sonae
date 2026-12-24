using System.Globalization;
using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Sources;
using static Sonae.Model.Format;

namespace Sonae;

// 受けたイベントから、通知の中身と「誰に・鳴らすか」を決める (src/lib/notify.ts のうちサーバーが使う所。docs/design.md の 2.4)。
// 画面だけが使うもの (hereNoticeFor・homeNote・scopeText など) は notify.ts にだけある。
// 送ることはしない (Push.cs・Webhook.cs)。時刻と前に送ったものを引数で受ける、副作用の無い関数だけ

/// <summary>通知のもとのイベント (型と、読んだ中身)</summary>
public sealed record NoticeEvent(string Type, object Data);

/// <summary>1 つのイベントから作る通知。送り先ごとに <see cref="Notify.Matches"/> で絞り、<see cref="Notify.DecideDaily"/> で鳴らすかを決める</summary>
public sealed record Notice
{
    /// <summary>事象の id。同じ事象の続報は、この tag で前の通知を置き換える</summary>
    public required string Tag { get; init; }
    /// <summary>重さ。前に送ったときより大きくなったら鳴らし直す</summary>
    public required long Level { get; init; }
    public required string Title { get; init; }
    public required string Body { get; init; }
    public required string Url { get; init; }
    /// <summary>high / normal</summary>
    public required string Urgency { get; init; }
    /// <summary>配信サービスが預かる秒数</summary>
    public required int Ttl { get; init; }
    public required bool Sticky { get; init; }
    /// <summary>取消・解除。前に知らせた購読にだけ、通知を置き換えに行く</summary>
    public required bool Closing { get; init; }
    /// <summary>事象の時刻 (ミリ秒)</summary>
    public required double At { get; init; }
    /// <summary>この時刻 (ミリ秒) を過ぎたら、順番を待っていても送らずに捨てる。無ければ捨てない</summary>
    public double? Expires { get; init; }
    /// <summary>続報を送り直すかを見る値。無ければ見出しと本文</summary>
    public string? ChangeKey { get; init; }
    /// <summary>住んでいる地域でなく、府県予報区ごとに知らせる気象の通知</summary>
    public bool? Special { get; init; }
    /// <summary>気象警報・注意報の通知で、住んでいる地域に当たる市町村等</summary>
    public WarningArea? Area { get; init; }
    /// <summary>現在地の通知 (開いている画面だけが作る。サーバーは作らない)</summary>
    public bool? Here { get; init; }
    /// <summary>気象の通知で、住んでいる地域のほかに登録した地域のもの (PlaceKey)。控えと注意報の数え方を分ける</summary>
    public string? Place { get; init; }
    /// <summary>緊急地震速報の予報を、登録した地域に震度 4 以上の予測が出たときだけ知らせる (公開モードの Web Push。小さい予報も選んだ人には範囲どおり)</summary>
    public bool StrongOnly { get; init; }
    public required NoticeEvent Event { get; init; }
}

/// <summary>同じ事象で前に鳴らしたもの (push_log・webhook_log の 1 行)</summary>
public sealed record Sent(long Level, string Digest);

/// <summary>鳴らすか。送るなら鳴らし直すか。注意報だけの通知を数えたら、その日 (Day)</summary>
public sealed record Plan(bool Send, bool Renotify = false, string? Day = null)
{
    public static readonly Plan No = new(false);
}

/// <summary>地域ごとの通知 1 つと、前の控え・送るか・注意報を数えた控え</summary>
public sealed record Judged(Notice Notice, Sent? Prev, Plan Plan, Sent? Quota = null);

/// <summary>出す 1 つにまとめた通知。Members は中身が入る (控えを付ける) 地域ごとの通知</summary>
public sealed record Merged(Notice Notice, bool Renotify, List<Judged> Members);

/// <summary>サーバーが送り、Service Worker が受けて出す中身 (src/lib/push.ts の PushPayload)</summary>
public sealed record PushPayload(string Title, string Body, string Tag, string Url, bool Renotify, bool Sticky, double Timestamp);

public static partial class Notify
{
    /// <summary>送るのをやめる古さ (ミリ秒)</summary>
    static readonly Dictionary<string, double> FreshMs = new()
    {
        ["eew"] = 3 * 60_000,
        ["quake"] = 60 * 60_000,
        ["tsunami"] = 6 * 60 * 60_000,
        ["advisory"] = 6 * 60 * 60_000,
        ["volcano"] = 6 * 60 * 60_000,
        ["warning"] = 6 * 60 * 60_000,
        ["weather"] = 60 * 60_000,
    };

    const int TtlEew = 120;
    const int TtlQuake = 60 * 60;
    const int TtlLong = 6 * 60 * 60;
    const int TtlWeather = 60 * 60;

    const int BodyMax = 300;
    internal static string Clip(string s) => s.Length > BodyMax ? $"{s[..(BodyMax - 1)]}…" : s;

    static readonly Dictionary<string, int> GradeRank = new()
    {
        ["none"] = 0,
        ["forecast"] = 1,
        ["watch"] = 2,
        ["warning"] = 3,
        ["major"] = 4,
    };
    static int Rank(string grade) => GradeRank.GetValueOrDefault(grade);

    /// <summary>地震の「全国」で、住んでいる地域と現在地はこの震度から知らせる</summary>
    const string QuakeLocalFloor = "3";
    /// <summary>気象の「全国」: どこに出ても府県予報区ごとに知らせる段 (危険警報)。ほかの範囲は特別警報 (5) だけ</summary>
    const int WeatherWideEverywhere = 4;
    /// <summary>噴火警報 (居住地域) の段</summary>
    const int VolcanoResidential = 4;

    // --- 画面と共用の書き方は Model/Format.cs。ここには通知だけが使うもの ---

    /// <summary>押したときに開く所 (その件を選んだ 1 つの画面の URL。view.ts の selectHref に空の条件を渡したもの)</summary>
    static string SelectHref(string kind, string id) => Format.SelectHref([], kind, id);

    [GeneratedRegex("\n" + ForeignJs.Space + "*\n")]
    private static partial Regex Paragraph();

    [GeneratedRegex("[＜＞]")]
    private static partial Regex AngleBrackets();

    // --- 範囲 ---

    /// <summary>登録した地域と、開いている画面の現在地 (どちらも無いことがある)</summary>
    static List<Home> PlacesOf(PushPrefs prefs, Home? here) => here is null ? prefs.Registered : [.. prefs.Registered, here];

    /// <summary>控えの tag に使う地域の印。お出かけ先は市町村のコードを残さない (期限が来たら消すため)</summary>
    static string PlaceKey(Home p) => p.Away ? "away" : p.Code;

    /// <summary>電文の地域 (コードが無ければ名前) と同じか</summary>
    static bool SameArea(string? code, string name, CodeName x) => code is { Length: > 0 } ? code == x.Code : name == x.Name;

    /// <summary>
    /// 地域を 2 つ以上登録しているとき、どの地域のことかを本文の先頭に足す (緊急地震速報・地震・津波・火山は
    /// 事象ごとに通知が 1 つなので)。どれにも当たらなければ、そのまま
    /// </summary>
    static Notice WithHits(Notice n, PushPrefs prefs)
    {
        var places = prefs.Registered;
        if (places.Count < 2 || n.Closing) return n;
        Func<Home, string?> text;
        switch (n.Event.Data)
        {
            case Eew e:
                List<string> listed = [.. e.WarnAreas, .. e.Areas ?? []];
                text = p => p.Quake is { } q && listed.Contains(q.Name) ? "" : null;
                break;
            case Quake q:
                text = p => q.Areas.Where(a => p.Quake is { } x && SameArea(a.Code, a.Name, x)).Select(a => a.Int)
                    .OrderByDescending(Intensity.Rank).FirstOrDefault() is { Length: > 0 } i ? $"震度{Intensity.Label(i)}" : null;
                break;
            case Tsunami t:
                text = p => t.Areas.Where(a => p.Tsunami?.Any(x => SameArea(a.Code, a.Name, x)) == true).Select(a => a.Grade)
                    .OrderByDescending(Rank).FirstOrDefault() is { } g && Rank(g) >= GradeRank["watch"] ? Tsunamis.GradeLabel(g) : null;
                break;
            case Volcano v:
                text = p => VolcanoNearby(v, [p]) || HeavyAshNearby(v, [p]) ? "" : null;
                break;
            default:
                return n;
        }
        var hits = places.Select(p => (p.Name, Text: text(p))).Where(x => x.Text is not null)
            .Select(x => x.Text!.Length > 0 ? $"{x.Name}: {x.Text}" : x.Name).ToList();
        if (hits.Count == 0) return n;
        var line = string.Join('、', hits);
        return n with { Body = Clip($"{line}\n{n.Body}"), ChangeKey = n.ChangeKey is { } k ? $"{k}\n{line}" : null };
    }

    /// <summary>
    /// 登録した地域ごとの気象の通知。控えと注意報の数え方は地域ごとで、出すときに <see cref="MergeNotices"/> で 1 つにする。
    /// どの地域も入らないときは、どこかの特別警報など (住んでいる地域が無いときと同じ)
    /// </summary>
    static List<Notice> WeatherNotices(Notice n, PushPrefs prefs)
    {
        var own = new List<Notice>();
        foreach (var (i, home) in prefs.Registered.Index())
        {
            if (NoticeFor(n, prefs with { Home = home, Places = [] }) is not { } m || m.Tag.StartsWith("warning:special:", StringComparison.Ordinal)) continue;
            if (i == 0 && prefs.Home is not null)
            {
                own.Add(m);
                continue;
            }
            var key = PlaceKey(home);
            own.Add(m with
            {
                Tag = n.Event.Data is WeatherWarning w ? $"warning:{key}:{w.Code}" : $"{m.Tag}:{key}",
                Place = key,
            });
        }
        if (own.Count > 0) return own;
        return NoticeFor(n, prefs with { Home = null, Places = [] }) is { } far ? [far] : [];
    }

    /// <summary>
    /// 1 つの電文から作った地域ごとの気象の通知を、出す 1 つにまとめる。1 つも送らないなら null。
    /// Members には、前に知らせた地域の続報と、注意報を今日はもう数えた地域のいまの状態も入る。
    /// 出す通知の tag は、登録した地域の並びで決まる (地域が増減しても、前の通知を置き換えられるように)
    /// </summary>
    public static Merged? MergeNotices(List<Judged> judged, PushPrefs prefs)
    {
        if (!judged.Any(j => j.Plan.Send)) return null;
        var members = judged.Where(j => j.Plan.Send || j.Prev is not null || Matches(j.Notice, prefs)).ToList();
        var renotify = members.Any(j => j.Plan is { Send: true, Renotify: true });
        var tag = MergedTag(members[0].Notice, prefs);
        var notice = members.Count == 1 ? members[0].Notice : MergedContent([.. members.Select(j => j.Notice)], prefs);
        return new Merged(notice with { Tag = tag }, renotify, members);
    }

    /// <summary>まとめた通知の tag。府県予報区 (気象の報は続きの報) ごとに 1 つ</summary>
    static string MergedTag(Notice n, PushPrefs prefs)
    {
        if (n.Event.Data is WeatherInfo i) return $"weather:{i.Series}";
        if (n.Event.Data is not WeatherWarning w || n.Tag.StartsWith("warning:special:", StringComparison.Ordinal)) return n.Tag;
        return prefs.Registered.FirstOrDefault(p => p.Office == w.Office.Code || w.Areas.Any(a => a.Code == p.Code) || w.Released.Any(a => a.Code == p.Code)) is { } first
            ? $"warning:{PlaceKey(first)}:{w.Code}" : n.Tag;
    }

    /// <summary>まとめた通知の中身。見出しはいちばん重い段の地域、本文は地域ごとのいまの状態</summary>
    static Notice MergedContent(List<Notice> ns, PushPrefs prefs)
    {
        var top = ns.OrderByDescending(n => n.Level).ThenBy(n => n.Special == true).First();
        var merged = top with { Place = null };
        var places = prefs.Registered;
        Home? PlaceOf(Notice n) => n.Place is null ? prefs.Home : places.FirstOrDefault(p => PlaceKey(p) == n.Place);
        string Names(List<Notice> of) => $"{string.Join('・', of.Take(3).Select(n => PlaceOf(n)?.Name))}{(of.Count > 3 ? $" ほか {of.Count - 3} か所" : "")}";
        if (top.Event.Data is WeatherInfo i)
            return i.Cancelled ? merged : merged with { Title = $"{InfoLabel(i)} {Names(ns)}" };
        if (top.Event.Data is not WeatherWarning w) return merged;
        var phenomenon = WarningPhenomenon(w.Code);
        List<string> KindsOf(Notice n) => [.. (w.Areas.FirstOrDefault(a => a.Code == PlaceOf(n)?.Code)?.Kinds ?? [])
            .OrderByDescending(k => k.Level).Select(k => KindText(k.Name))];
        var lines = ns.Select(n =>
        {
            var kinds = KindsOf(n);
            return $"{PlaceOf(n)?.Name}: {(kinds.Count > 0 ? string.Join('・', kinds) : $"{phenomenon}の警報・注意報は解除")}";
        }).ToList();
        if (top.Special == true)
            return merged with { Body = Clip(string.Join('\n', lines.Prepend(top.Body.Split('\n')[0]))) };
        if (top.Level == 0)
            return merged with { Title = $"{Names(ns)}の{phenomenon}の警報・注意報の解除", Body = Clip(string.Join('\n', lines)) };
        var kind = KindsOf(top).FirstOrDefault();
        var same = ns.Where(n => n.Level == top.Level && n.Special != true && KindsOf(n).FirstOrDefault() == kind).ToList();
        return merged with
        {
            Title = $"{Names(same)}に{kind ?? Weathers.LevelLabel((int)top.Level)}",
            Body = Clip(string.Join('\n', lines.Append(w.Headline).Where(s => s.Length > 0))),
        };
    }

    /// <summary>記録的短時間大雨情報などの名前。気象防災速報は種類 (情報タグ) を添える</summary>
    static string InfoLabel(WeatherInfo i) => i.Kind == "bosai" && i.KindName is { Length: > 0 }
        ? $"{Weathers.InfoLabel("bosai")} ({i.KindName})"
        : Weathers.InfoLabel(i.Kind);

    /// <summary>住んでいる地域と現在地の沿岸の予報区に出ている、いちばん高い区分の重さ。津波予報区を持たない前の形はどこでも当たる</summary>
    static int NearbyTsunamiRank(Tsunami t, List<Home> places)
    {
        var top = 0;
        foreach (var a in t.Areas)
        {
            var hit = places.Any(p => p.Tsunami is null || p.Tsunami.Any(x => a.Code is { Length: > 0 } code ? x.Code == code : x.Name == a.Name));
            if (hit) top = Math.Max(top, Rank(a.Grade));
        }
        return top;
    }

    /// <summary>緊急地震速報の「住んでいる地域と現在地」。地域の無い予報は全国と同じく知らせる (安全側)</summary>
    static bool EewNearby(Eew e, List<Home> places)
    {
        List<string> listed = [.. e.WarnAreas, .. e.Areas ?? []];
        if (e.Kind == "forecast" && listed.Count == 0) return true;
        return places.Any(p => p.Quake is not null && listed.Contains(p.Quake.Name));
    }

    static bool VolcanoNearby(Volcano v, List<Home> places) => (v.CityCodes ?? []).Any(c => places.Any(p => p.Code == c));

    static bool HeavyAshNearby(Volcano v, List<Home> places) =>
        (v.Ash ?? []).Where(Volcanoes.IsHeavyAsh).Any(a => a.CityCodes.Any(c => places.Any(p => p.Code == c)));

    static bool IsHeavyAshForecast(Volcano v) => v.Code is "VFVO54" or "VFVO55" && (v.Ash ?? []).Any(Volcanoes.IsHeavyAsh);

    // --- 種類ごとの通知 ---

    static Notice EewNotice(Eew e, NoticeEvent ev)
    {
        var place = e.Hypocenter?.Name;
        var tag = $"eew:{e.EventId}";
        var url = SelectHref("eew", e.EventId);
        var at = Time.Parse(e.IssuedAt);
        if (e.Cancelled)
            return new Notice
            {
                Tag = tag,
                Url = url,
                Urgency = "high",
                Ttl = TtlEew,
                At = at,
                Event = ev,
                Level = 0,
                Title = "緊急地震速報 (取消)",
                Body = "先ほどの緊急地震速報は取り消されました。",
                Sticky = false,
                Closing = true,
            };
        // 最大予測震度は気象庁の値をそのまま書く。値が変わっても鳴らし直さない (changeKey に入れない)
        var max = EewMaxIntLine(e);
        if (e.Kind == "warning")
        {
            var areas = e.WarnAreas.Count > 0 ? $"\n{string.Join('・', e.WarnAreas)}" : "";
            var sorted = e.WarnAreas.ToList();
            sorted.Sort(string.CompareOrdinal);
            return new Notice
            {
                Tag = tag,
                Url = url,
                Urgency = "high",
                Ttl = TtlEew,
                At = at,
                Event = ev,
                Level = 2,
                Title = "緊急地震速報 (警報) 強い揺れに警戒",
                ChangeKey = $"warning:{string.Join(',', sorted)}",
                Body = Clip($"{(place is { Length: > 0 } ? $"{place}で地震。" : "")}強い揺れに警戒してください。{(max.Length > 0 ? $"{max}。" : "")}{areas}"),
                Sticky = true,
                Closing = false,
            };
        }
        var m = e.Magnitude is { } mag ? $" {MagnitudeText(mag, null)}" : "";
        return new Notice
        {
            Tag = tag,
            Url = url,
            Urgency = "high",
            Ttl = TtlEew,
            At = at,
            Event = ev,
            Level = 1,
            Title = "緊急地震速報 (予報)",
            ChangeKey = "forecast",
            Body = $"{place ?? PlaceUnknown}{m}{(e.Assumed ? " (仮定震源)" : "")}{(max.Length > 0 ? $"・{max}" : "")}",
            Sticky = false,
            Closing = false,
        };
    }

    static Notice QuakeNotice(Quake q, NoticeEvent ev)
    {
        var latest = q.Reports.Count > 0 ? q.Reports[^1] : null;
        var at = Time.Parse(q.OriginTime ?? latest?.TargetTime ?? latest?.ReportedAt ?? q.UpdatedAt);
        var tag = $"quake:{q.Id}";
        var url = SelectHref("quake", q.Id);
        if (q.Cancelled)
            return new Notice
            {
                Tag = tag,
                Url = url,
                Urgency = "normal",
                Ttl = TtlQuake,
                At = at,
                Sticky = false,
                Event = ev,
                Level = 0,
                Title = "地震情報 (取消)",
                Body = "先ほどの地震情報は取り消されました。",
                Closing = true,
            };
        var hasMax = q.MaxInt is { Length: > 0 };
        var max = hasMax ? $"最大震度{Intensity.Label(q.MaxInt!)} " : "";
        var when = q.OriginTime is { Length: > 0 } ? $"{Jst(q.OriginTime)} 頃 " : "";
        var mag = MagnitudeText(q.Magnitude, q.MagnitudeText);
        var body = ForeignJs.Trim($"{when}{(mag == "—" ? "" : mag)}");
        return new Notice
        {
            Tag = tag,
            Url = url,
            Urgency = "normal",
            Ttl = TtlQuake,
            At = at,
            Sticky = false,
            Event = ev,
            Level = hasMax ? Intensity.Rank(q.MaxInt!) + 1 : 0,
            Title = $"{max}{QuakeName(q)}",
            Body = Clip(body.Length > 0 ? body : "震度速報"),
            Closing = false,
        };
    }

    static Notice TsunamiNotice(Tsunami t, NoticeEvent ev)
    {
        var top = Tsunamis.Top(t);
        var tag = $"tsunami:{t.Id}";
        var url = SelectHref("tsunami", t.Id);
        var at = Time.Parse(t.IssuedAt);
        if (t.Ended || t.Cancelled || top == "none")
            return new Notice
            {
                Tag = tag,
                Url = url,
                Urgency = "high",
                Ttl = TtlLong,
                At = at,
                Event = ev,
                Level = 0,
                Title = t.Cancelled ? "津波の情報 (取消)" : "津波の警報・注意報の解除",
                Body = t.Cancelled ? "先ほどの津波の情報は取り消されました。" : "津波の警報・注意報はすべて解除されました。",
                Sticky = false,
                Closing = true,
            };
        var names = t.Areas.Where(a => a.Grade == top).Select(a => a.Name).ToList();
        var shown = string.Join('・', names.Take(6));
        var more = names.Count > 6 ? $" ほか {names.Count - 6} 区域" : "";
        return new Notice
        {
            Tag = tag,
            Url = url,
            Urgency = "high",
            Ttl = TtlLong,
            At = at,
            Event = ev,
            Level = Rank(top),
            Title = Tsunamis.GradeLabel(top),
            Body = Clip($"{shown}{more}"),
            Sticky = top is "major" or "warning",
            Closing = false,
        };
    }

    static Notice AdvisoryNotice(Advisory a, NoticeEvent ev)
    {
        var reported = Time.Parse(a.ReportedAt);
        // Wolfx の予備 (見出しが無い) は、本文の最初の段落を電文の文のまま使う
        var body = a.Cancelled
            ? "先ほどの情報は取り消されました。"
            : a.Headline.Length > 0 ? a.Headline : ForeignJs.Trim(Paragraph().Split(ForeignJs.Trim(a.Text))[0]);
        return new Notice
        {
            Tag = $"advisory:{a.Id}",
            // 報が新しくなるたびに鳴らす (調査中 → 巨大地震注意 など)
            Level = double.IsFinite(reported) ? (long)reported : 0,
            Title = a.Cancelled ? $"{a.Title} (取消)" : a.SerialName is { Length: > 0 } s ? $"{a.Title} ({s})" : a.Title,
            Body = Clip(body),
            Url = SelectHref("info", a.Id),
            Urgency = "normal",
            Ttl = TtlLong,
            Sticky = false,
            Closing = a.Cancelled,
            At = reported,
            Event = ev,
        };
    }

    static string VolcanoKey(Volcano v)
    {
        var codes = string.Join(',', v.Volcanoes.Select(a => a.Code));
        return codes.Length > 0 ? codes : v.EventId;
    }

    /// <summary>火山。噴火速報は報ごとに、噴火警報・予報は火山ごとに tag を分ける。噴火速報はいちばん重い 9</summary>
    static Notice VolcanoNotice(Volcano v, NoticeEvent ev)
    {
        var flash = v.Code == "VFVO56";
        var names = string.Join('・', v.Volcanoes.Select(a => a.Name));
        var top = Volcanoes.Top(v);
        var ended = v.Warning?.Code == "04";
        return new Notice
        {
            Tag = flash ? $"volcano:flash:{v.EventId}" : $"volcano:{VolcanoKey(v)}",
            Level = v.Cancelled ? 0 : flash ? 9 : top,
            Title = v.Cancelled ? $"{v.Title} (取消)" : flash ? $"噴火速報 {names}" : v.Title,
            Body = Clip(v.Cancelled ? "先ほどの火山の情報は取り消されました。" : OneLine(AngleBrackets().Replace(v.Headline, " "))),
            Url = SelectHref("volcano", v.Id),
            Urgency = flash || top >= VolcanoResidential ? "high" : "normal",
            Ttl = TtlLong,
            Sticky = !v.Cancelled && (flash || top >= VolcanoResidential),
            Closing = v.Cancelled || ended,
            At = Time.Parse(v.EventTime ?? v.ReportedAt),
            Event = ev,
        };
    }

    /// <summary>降灰予報 (速報・詳細) の「多量の降灰」。噴火ごとに tag を分ける</summary>
    static Notice AshNotice(Volcano v, NoticeEvent ev) => new()
    {
        Tag = $"volcano:ash:{VolcanoKey(v)}:{v.EventTime ?? v.ReportedAt}",
        Level = v.Cancelled ? 0 : 1,
        Title = v.Cancelled ? $"{v.Title} (取消)" : v.Title,
        Body = Clip(v.Cancelled ? "先ほどの火山の情報は取り消されました。" : OneLine(v.Headline)),
        Url = SelectHref("volcano", v.Id),
        Urgency = "normal",
        Ttl = TtlLong,
        Sticky = false,
        Closing = v.Cancelled,
        At = Time.Parse(v.ReportedAt),
        Event = ev,
    };

    /// <summary>気象の通知の元。中身は購読ごとに <see cref="NoticeFor"/> で作る</summary>
    static Notice WeatherBase(NoticeEvent ev, double at, int ttl) => new()
    {
        Tag = "",
        Level = 0,
        Title = "",
        Body = "",
        Url = "/",
        Urgency = "normal",
        Ttl = ttl,
        Sticky = false,
        Closing = false,
        At = at,
        Event = ev,
    };

    /// <summary>どこに出ても府県予報区ごとに知らせる段。「全国」なら危険警報から、ほかは特別警報だけ</summary>
    static int WideLevelOf(PushPrefs prefs) => prefs.Weather == "everywhere" ? WeatherWideEverywhere : 5;

    static string WideTag(WeatherWarning w) => $"warning:special:{w.Office.Code}:{w.Code}";

    /// <summary>府県予報区ごとに知らせる段が、その府県予報区のどの市町村等からも無くなったことを伝える通知 (閉じる通知)。まだ出ていれば null</summary>
    static Notice? WideEndFor(Notice n, WeatherWarning w, PushPrefs prefs)
    {
        var wide = WideLevelOf(prefs);
        if (w.Areas.Any(a => Warnings.AreaLevel(a) >= wide)) return null;
        var what = wide >= 5 ? "特別警報" : "危険警報・特別警報";
        var below = wide >= 5 ? "危険警報" : "警報";
        return n with
        {
            Tag = WideTag(w),
            Level = 0,
            Title = $"{w.Office.Name}の{WarningPhenomenon(w.Code)}の{what}は終わりました",
            Body = $"どの市町村も{below}以下になりました。",
            Url = SelectHref("weather", $"{OfficePrefix}{w.Office.Code}"),
            Urgency = "normal",
            Sticky = false,
            Closing = true,
            Special = true,
        };
    }

    /// <summary>気象警報・注意報の通知。住んでいる地域の段か、どこかの特別警報か</summary>
    static Notice? WarningFor(Notice n, WeatherWarning w, PushPrefs prefs)
    {
        var url = SelectHref("weather", $"{OfficePrefix}{w.Office.Code}");
        var home = prefs.Home;
        var mine = home is null ? null : w.Areas.FirstOrDefault(a => a.Code == home.Code);
        var released = home is null ? null : w.Released.FirstOrDefault(a => a.Code == home.Code);
        var phenomenon = WarningPhenomenon(w.Code);
        Notice? homeNotice = null;
        if (home is not null && (mine is not null || released is not null))
        {
            long level = mine is null ? 0 : Warnings.AreaLevel(mine);
            var kinds = (mine?.Kinds ?? []).OrderByDescending(k => k.Level).Select(k => KindText(k.Name)).ToList();
            var body = level > 0
                ? string.Join('\n', new[] { string.Join('・', kinds), w.Headline }.Where(s => s.Length > 0))
                : string.Join('・', released?.Kinds.Select(k => $"{KindText(k.Name)}は解除") ?? []);
            homeNotice = n with
            {
                Tag = $"warning:{home.Code}:{w.Code}",
                Level = level,
                Title = level > 0 ? $"{home.Name}に{(kinds.Count > 0 ? kinds[0] : Weathers.LevelLabel((int)level))}" : $"{home.Name}の{phenomenon}の警報・注意報の解除",
                Body = Clip(body),
                Url = url,
                Urgency = level >= 4 ? "high" : "normal",
                Sticky = level >= 4,
                Closing = level == 0,
                Area = mine ?? n.Area,
            };
        }
        var wide = WideLevelOf(prefs);
        var special = w.Areas.Where(a => Warnings.AreaLevel(a) >= wide).ToList();
        var homeLevel = homeNotice?.Level ?? 0;
        // 同じ府県予報区のほかの市町村等にその段が出ているときは、そちらを先に言う
        if (special.Count == 0) return homeNotice;
        var top = special.Max(Warnings.AreaLevel);
        if (homeLevel >= top) return homeNotice;
        var names = special.SelectMany(a => a.Kinds.Where(k => k.Level >= wide).Select(k => KindText(k.Name))).Distinct().ToList();
        var cities = special.Select(a => a.Name).ToList();
        var where = $"{string.Join('・', cities.Take(8))}{(cities.Count > 8 ? $" ほか {cities.Count - 8} 市町村" : "")}";
        var sp = n with
        {
            Tag = WideTag(w),
            Level = top,
            Title = $"{w.Office.Name}に{string.Join('・', names)}",
            Body = Clip(where),
            Url = url,
            Urgency = "high",
            Sticky = true,
            Closing = false,
            Special = true,
        };
        if (homeNotice is null) return sp;
        // 住んでいる地域がこの府県予報区にあるときは、住んでいる地域の tag のまま特別警報を言い、住んでいる地域の状態も添える
        var state = homeLevel > 0 ? string.Join('・', mine?.Kinds.Select(k => KindText(k.Name)) ?? []) : $"{phenomenon}の警報・注意報は解除";
        return sp with
        {
            Area = homeNotice.Area ?? sp.Area,
            Tag = homeNotice.Tag,
            Body = Clip($"{where}\n{home?.Name}: {state}"),
        };
    }

    /// <summary>記録的短時間大雨情報・竜巻注意情報・府県気象防災速報。住んでいる地域が対象のときだけ</summary>
    static Notice? WeatherInfoFor(Notice n, WeatherInfo i, PushPrefs prefs)
    {
        var home = prefs.Home;
        if (home is null) return null;
        var keys = new[] { home.Code, home.Ichiji, home.Office }.Where(k => k is { Length: > 0 }).ToList();
        if (!i.Areas.Any(a => keys.Contains(a.Code))) return null;
        var label = InfoLabel(i);
        return n with
        {
            Tag = $"weather:{i.Series}",
            Level = i.Cancelled ? 0 : 3,
            Title = i.Cancelled ? $"{label} (取消)" : $"{label} {home.Name}",
            Body = Clip(i.Cancelled ? "先ほどの情報は取り消されました。" : OneLine(i.Headline)),
            Url = SelectHref("weather", i.Id),
            Urgency = "high",
            Closing = i.Cancelled,
        };
    }

    /// <summary>
    /// 購読の条件に合わせて通知の中身を決める。気象は住んでいる地域で中身が変わるので、ここで作る。
    /// 津波の「住んでいる地域と現在地」は、重さをそこの予報区の区分にする (大津波警報はどこに出ても、その重さ)
    /// </summary>
    public static Notice? NoticeFor(Notice n, PushPrefs prefs, Home? here = null)
    {
        var e = n.Event;
        if (e.Data is WeatherWarning w) return WarningFor(n, w, prefs);
        if (e.Data is WeatherInfo i) return WeatherInfoFor(n, i, prefs);
        n = WithHits(n, prefs);
        if (e.Data is Tsunami t && prefs.Tsunami == "nearby" && !n.Closing)
        {
            long near = NearbyTsunamiRank(t, PlacesOf(prefs, here));
            var level = n.Level == GradeRank["major"] ? n.Level : Math.Min(near, n.Level);
            // 重さも中身の値に入れる (住んでいる地域の区分だけが上がったときに鳴らし直すため)
            return n with { Level = level, ChangeKey = $"{ContentOf(n)}\nnearby:{JsNumber.Text(level)}" };
        }
        return n;
    }

    /// <summary>購読の条件で作る通知の全部。気象は登録した地域ごとに 1 つずつ。気象警報・注意報では、府県予報区ごとに知らせる段が終わったことを伝える通知を足す</summary>
    public static List<Notice> NoticesFor(Notice n, PushPrefs prefs, Home? here = null)
    {
        List<Notice> list = n.Event.Data is WeatherWarning or WeatherInfo ? WeatherNotices(n, prefs)
            : NoticeFor(n, prefs, here) is { } m ? [m] : [];
        if (n.Event.Data is WeatherWarning w && WideEndFor(n, w, prefs) is { } end) list.Add(end);
        return list;
    }

    /// <summary>イベントの中身を型に読む。知らない種類は null</summary>
    public static NoticeEvent? Read(SonaeEvent e)
    {
        object? data = e.Type switch
        {
            "eew" => Json.Read<Eew>(e.Data),
            "quake" => Json.Read<Quake>(e.Data),
            "tsunami" => Json.Read<Tsunami>(e.Data),
            "advisory" => Json.Read<Advisory>(e.Data),
            "volcano" => Json.Read<Volcano>(e.Data),
            "warning" => Json.Read<WeatherWarning>(e.Data),
            "weather" => Json.Read<WeatherInfo>(e.Data),
            _ => null,
        };
        return data is null ? null : new NoticeEvent(e.Type, data);
    }

    /// <summary>
    /// イベントから通知を作る。知らせないもの (訓練・試験・遠地地震・定例のお知らせ・古すぎるもの・海外の地震・
    /// 長周期地震動・早期注意情報) は null。気象の通知は、購読ごとに <see cref="NoticeFor"/> で中身を決める
    /// </summary>
    public static Notice? NoticeOf(SonaeEvent e, double now) => Read(e) is { } ev ? NoticeOf(ev, now) : null;

    public static Notice? NoticeOf(NoticeEvent ev, double now)
    {
        Notice n;
        bool cancelled;
        string? updatedAt;
        switch (ev.Data)
        {
            case Eew x when x.Status == "normal":
                n = EewNotice(x, ev);
                (cancelled, updatedAt) = (x.Cancelled, x.UpdatedAt);
                break;
            case Quake x when x.Status == "normal" && !x.Foreign:
                n = QuakeNotice(x, ev);
                (cancelled, updatedAt) = (x.Cancelled, x.UpdatedAt);
                break;
            case Tsunami x when x.Status == "normal":
                n = TsunamiNotice(x, ev);
                (cancelled, updatedAt) = (x.Cancelled, x.UpdatedAt);
                break;
            case Advisory x when x.Status == "normal" && Advisories.IsUrgent(x):
                n = AdvisoryNotice(x, ev);
                (cancelled, updatedAt) = (x.Cancelled, x.UpdatedAt);
                break;
            // 知らせるのは噴火警報・予報と噴火速報と、「多量の降灰」のある降灰予報 (速報・詳細) だけ
            case Volcano x when x.Status == "normal" && (x.Code is "VFVO50" or "VFVO56" || IsHeavyAshForecast(x)):
                n = x.Code is "VFVO50" or "VFVO56" ? VolcanoNotice(x, ev) : AshNotice(x, ev);
                (cancelled, updatedAt) = (x.Cancelled, x.UpdatedAt);
                break;
            case WeatherWarning x when x.Status == "normal":
                n = WeatherBase(ev, Time.Parse(x.ReportedAt), TtlLong);
                (cancelled, updatedAt) = (false, x.UpdatedAt);
                break;
            // 知らせるのは記録的短時間大雨情報・竜巻注意情報と、府県気象防災速報の線状降水帯・短時間大雪だけ。有効期限の過ぎたものは知らせない
            case WeatherInfo x when x.Status == "normal" && (x.Kind is "rain" or "tornado" || Warnings.IsNotifiedBosai(x)) && !Warnings.IsExpired(x, now):
                n = WeatherBase(ev, Time.Parse(x.ReportedAt), TtlWeather);
                (cancelled, updatedAt) = (x.Cancelled, x.UpdatedAt);
                break;
            default:
                return null;
        }
        // 取消は原報の時刻のままなので、古さは取消を受けた時刻で見る
        var freshAt = cancelled ? Time.Parse(updatedAt) : n.At;
        if (!double.IsFinite(n.At) || !double.IsFinite(freshAt) || now - freshAt > FreshMs[ev.Type]) return null;
        return n;
    }

    /// <summary>この購読の条件に合うか (取消・解除は合わない。前に送った購読にだけ送る)</summary>
    public static bool Matches(Notice n, PushPrefs prefs, Home? here = null)
    {
        if (n.Closing) return false;
        var places = PlacesOf(prefs, here);
        switch (n.Event.Data)
        {
            case Eew e:
                if (prefs.Eew == "off") return false;
                if (n.StrongOnly)
                {
                    if ((e.AreaInts ?? []).Any(a => Intensity.Rank(a.Upper) >= Intensity.Rank("4") && places.Any(p => p.Quake?.Name == a.Name))) return true;
                    if (!prefs.EewMinor) return false;
                }
                return prefs.Eew == "everywhere" || EewNearby(e, places);
            case Quake q:
                {
                    if (prefs.Quake == "off") return false;
                    var min = PushPrefsJson.QuakeMinOf(prefs.Quake, prefs.QuakeMin);
                    if (prefs.Quake == "everywhere" && q.MaxInt is { Length: > 0 } maxInt && Intensity.Rank(maxInt) >= Intensity.Rank(min)) return true;
                    // 住んでいる地域と現在地は選んだ震度から。「全国」なら、選んだ震度が高くても震度 3 から
                    var local = prefs.Quake == "everywhere" && Intensity.Rank(QuakeLocalFloor) < Intensity.Rank(min) ? QuakeLocalFloor : min;
                    // P2P の震度速報には地域のコードが無いので、名前でも見る
                    return places.Any(p => p.Quake is { } area && q.Areas.Any(a =>
                        (a.Code == area.Code || (a.Code is not { Length: > 0 } && a.Name == area.Name)) && Intensity.Rank(a.Int) >= Intensity.Rank(local)));
                }
            case Tsunami:
                // 大津波警報はどの範囲でも (「知らせない」でも) 知らせる。ほかは津波注意報以上
                if (n.Level >= GradeRank["major"]) return true;
                return prefs.Tsunami != "off" && n.Level >= GradeRank["watch"];
            case Advisory:
                // 南海トラフ地震臨時情報等はいつも知らせる
                return true;
            case Volcano v:
                {
                    // 降灰予報は、住んでいる地域か現在地に「多量の降灰」が予想されるときだけ
                    if (v.Code is "VFVO54" or "VFVO55") return prefs.Volcano != "off" && HeavyAshNearby(v, places);
                    // 噴火警報 (居住地域) は特別警報なので、どこに出ても、「知らせない」でも知らせる
                    if (v.Code != "VFVO56" && n.Level >= VolcanoResidential) return true;
                    if (prefs.Volcano == "off") return false;
                    var near = VolcanoNearby(v, places);
                    if (v.Code == "VFVO56") return prefs.Volcano == "everywhere" || near;
                    // 火口周辺警報 (レベル 2・3) は、住んでいる地域か現在地が対象のときだけ
                    return near && n.Level >= 2;
                }
            case WeatherWarning:
                // 特別警報はどこに出ても知らせる。府県予報区ごとの通知は「全国」なら危険警報から。ほかは住んでいる地域の注意報以上
                if (n.Level >= 5) return true;
                if (n.Special == true) return prefs.Weather == "everywhere";
                if (prefs.Weather == "off") return false;
                return n.Level >= 2;
            case WeatherInfo:
                return prefs.Weather != "off";
            default:
                return false;
        }
    }

    /// <summary>中身が変わったかを見るための元の字 (サーバーはこれの SHA-256 を digest として持つ)</summary>
    public static string ContentOf(Notice n) => n.ChangeKey ?? $"{n.Title}\n{n.Body}";

    /// <summary>
    /// 鳴らすかどうか。初めては条件に合えば鳴らす。前に送ったものは、中身が同じなら送らず、
    /// 重さが上がって条件に合えば鳴らし直し、それ以外は同じ tag で鳴らさずに置き換える
    /// </summary>
    public static Plan Decide(Notice n, PushPrefs prefs, Sent? prev, string digest, Home? here = null)
    {
        var ok = Matches(n, prefs, here);
        if (prev is null) return ok ? new Plan(true, true) : Plan.No;
        if (prev.Digest == digest) return Plan.No;
        return new Plan(true, ok && n.Level > prev.Level);
    }

    /// <summary>注意報だけの通知 (気象警報・注意報の通知で、いちばん高い段が注意報のもの)。1 日 1 回まで知らせる</summary>
    public static bool IsAdvisoryOnly(Notice n) => n.Event.Data is WeatherWarning && !n.Closing && n.Level == 2;

    /// <summary>注意報だけの通知を数える控えの tag (地域ごとに数える。実家の注意報で、住んでいる地域の注意報を鳴らさなくしない)</summary>
    public static string AdvisoryQuotaTag(Notice n) =>
        n.Here == true ? "quota:advisory:here" : n.Place is { } p ? $"quota:advisory:{p}" : "quota:advisory";

    /// <summary>
    /// <see cref="Decide"/> に、注意報だけの通知の 1 日 1 回の決まりを足したもの。新しく知らせるときだけ数え、
    /// 控えの日が今日なら送らない。送るなら日 (Day) を返すので、呼ぶ側が控えをその日に書き直す
    /// </summary>
    public static Plan DecideDaily(Notice n, PushPrefs prefs, Sent? prev, string digest, Home? here, Sent? quota, double now)
    {
        var p = Decide(n, prefs, prev, digest, here);
        if (!p.Send || !IsAdvisoryOnly(n) || (prev is not null && !p.Renotify)) return p;
        // 日本時間の暦日で区切る
        var day = JstDate(now);
        if (quota?.Digest == day) return Plan.No;
        return p with { Day = day };
    }

    /// <summary>通知に出す中身 (Web Push・Webhook・開いている画面で同じ)</summary>
    public static PushPayload PayloadOf(Notice n, bool renotify) => new(n.Title, n.Body, n.Tag, n.Url, renotify, n.Sticky, n.At);
}
