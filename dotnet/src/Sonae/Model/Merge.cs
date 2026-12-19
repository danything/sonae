using Sonae.Sources;

namespace Sonae.Model;

/// <summary>
/// 新旧の判定 (src/lib/server/merge.ts。docs/design.md の 2.2)。どれも「いまの姿」と「受けた 1 つの報」から次の姿を返す。
/// 何も変わらないなら null (重複・古い報・取消の後の報)。DB にも時計にも触らない
/// </summary>
public static class Merge
{
    static List<T> Union<T>(IEnumerable<T> a, IEnumerable<T> b)
    {
        var seen = new HashSet<T>();
        var out_ = new List<T>();
        foreach (var x in a.Concat(b))
            if (seen.Add(x)) out_.Add(x);
        return out_;
    }

    static double Ms(string? iso) => Time.Ms(iso);

    /// <summary>JS の Array.prototype.sort と同じく安定に並べる (比べた値が NaN なら同じとみなす)</summary>
    public static List<T> StableSort<T>(IEnumerable<T> items, Func<T, T, double> compare)
    {
        var list = items.Select((x, i) => (x, i)).ToList();
        list.Sort((p, q) =>
        {
            var c = compare(p.x, q.x);
            return c > 0 ? 1 : c < 0 ? -1 : p.i.CompareTo(q.i);
        });
        return [.. list.Select(p => p.x)];
    }

    static string AreaIntsKey(List<PredictedArea>? a) => a is null ? "" : Json.Write(a);

    /// <summary>同じ報数を別の情報源から受けたときなどの予測震度 (最大予測震度と地域の並び)。merge.ts の predictedFill</summary>
    static (string? MaxInt, bool? MaxIntOver, List<PredictedArea>? AreaInts) PredictedFill(Eew prev, EewReport r)
    {
        var hasNew = r.MaxInt is not null || (r.AreaInts?.Count ?? 0) > 0;
        var hasPrev = prev.MaxInt is not null || (prev.AreaInts?.Count ?? 0) > 0;
        var full = r.Source == "wolfx" || (r.Source == "axis" && r.WarningTelegram != true);
        // 最大予測震度の 2 つは同じ報から採る (無い値も上書きする)
        if (hasNew && (!hasPrev || full))
            return (r.MaxInt, r.MaxIntOver, (r.AreaInts?.Count ?? 0) > 0 ? r.AreaInts : prev.AreaInts);
        return (prev.MaxInt, prev.MaxIntOver, (prev.AreaInts?.Count ?? 0) > 0 ? prev.AreaInts : prev.AreaInts);
    }

    static Eew FromReport(EewReport r, List<string> sources, string now) => new()
    {
        EventId = r.EventId,
        Serial = r.Serial,
        IssuedAt = r.IssuedAt,
        Kind = r.Kind,
        Final = r.Final,
        Cancelled = r.Cancelled,
        Status = r.Status,
        Assumed = r.Assumed,
        OriginTime = r.OriginTime,
        Hypocenter = r.Hypocenter,
        Magnitude = r.Magnitude,
        MaxInt = r.MaxInt,
        MaxIntOver = r.MaxIntOver,
        AreaInts = r.AreaInts,
        WarnAreas = r.WarnAreas,
        Areas = r.Areas,
        Sources = sources,
        UpdatedAt = now,
    };

    /// <summary>
    /// 緊急地震速報。鍵は地震識別番号。報数が今より大きいものだけを採る。同じ報数が別の情報源から来たら sources に足す。
    /// 取消を受けたら終わり。AXIS の警報の電文は報数で比べず、警報になったことと地域・予測震度の欠けだけを足す
    /// </summary>
    public static Eew? Eew(Eew? prev, EewReport r, string now)
    {
        if (prev is null) return FromReport(r, [r.Source], now);
        if (prev.Cancelled) return null;
        if (r.WarningTelegram == true)
        {
            if (r.Cancelled)
                return prev with
                {
                    IssuedAt = Ms(r.IssuedAt) > Ms(prev.IssuedAt) ? r.IssuedAt : prev.IssuedAt,
                    Cancelled = true,
                    Sources = Union(prev.Sources, [r.Source]),
                    UpdatedAt = now,
                };
            var (maxInt, over, ints) = PredictedFill(prev, r);
            var next = prev with
            {
                Kind = "warning",
                Areas = Union(prev.Areas ?? [], r.Areas ?? []),
                MaxInt = maxInt,
                MaxIntOver = over,
                AreaInts = ints,
                Sources = Union(prev.Sources, [r.Source]),
            };
            var changed = prev.Kind != "warning" ||
                (next.Areas?.Count ?? 0) != (prev.Areas?.Count ?? 0) ||
                next.MaxInt != prev.MaxInt ||
                AreaIntsKey(next.AreaInts) != AreaIntsKey(prev.AreaInts) ||
                next.Sources.Count != prev.Sources.Count;
            return changed ? next with { UpdatedAt = now } : null;
        }
        if (r.Cancelled)
        {
            if (r.Serial < prev.Serial) return null;
            return prev with
            {
                Serial = r.Serial,
                IssuedAt = r.IssuedAt,
                Cancelled = true,
                Sources = Union(prev.Sources, [r.Source]),
                UpdatedAt = now,
            };
        }
        if (r.Serial > prev.Serial)
            return FromReport(r, Union(prev.Sources, [r.Source]), now) with
            {
                // 一度出た警報は、取消でしか消えない
                Kind = prev.Kind == "warning" ? "warning" : r.Kind,
                Final = r.Final || prev.Final,
                WarnAreas = Union(prev.WarnAreas, r.WarnAreas),
                Areas = Union(prev.Areas ?? [], r.Areas ?? []),
            };
        if (r.Serial == prev.Serial)
        {
            var (maxInt, over, ints) = PredictedFill(prev, r);
            var next = prev with
            {
                Kind = prev.Kind == "warning" || r.Kind == "warning" ? "warning" : "forecast",
                Final = prev.Final || r.Final,
                WarnAreas = Union(prev.WarnAreas, r.WarnAreas),
                Areas = Union(prev.Areas ?? [], r.Areas ?? []),
                MaxInt = maxInt,
                MaxIntOver = over,
                AreaInts = ints,
                Sources = Union(prev.Sources, [r.Source]),
            };
            var changed = next.Kind != prev.Kind ||
                next.Final != prev.Final ||
                next.WarnAreas.Count != prev.WarnAreas.Count ||
                (next.Areas?.Count ?? 0) != (prev.Areas?.Count ?? 0) ||
                next.MaxInt != prev.MaxInt ||
                next.MaxIntOver != prev.MaxIntOver ||
                AreaIntsKey(next.AreaInts) != AreaIntsKey(prev.AreaInts) ||
                next.Sources.Count != prev.Sources.Count;
            return changed ? next with { UpdatedAt = now } : null;
        }
        return null;
    }

    static bool SameReport(QuakeReport a, QuakeReport b) =>
        a.Source == b.Source && a.Kind == b.Kind && a.Code == b.Code && a.InfoType == b.InfoType && a.ReportedAt == b.ReportedAt;

    /// <summary>いまの姿を組む情報源の順 (気象庁の XML を正とし、無ければ P2P、それも無ければ Wolfx)</summary>
    static readonly string[] QuakeSourceOrder = ["jma", "p2p", "wolfx"];

    static Quake Summarize(string id, string? eventId, string status, string updatedAt, List<QuakeReport> reports)
    {
        var sorted = StableSort(reports, (a, b) => Ms(a.ReportedAt) - Ms(b.ReportedAt));
        var live = sorted.Where(r => r.Cancelled != true && r.InfoType != "取消").ToList();
        var jma = live.Where(r => r.Source == "jma").ToList();
        var pool = QuakeSourceOrder.Select(s => live.Where(r => r.Source == s).ToList()).FirstOrDefault(rs => rs.Count > 0) ?? [];
        var own = pool.LastOrDefault(r => r.Hypocenter is not null);
        // XML が無く、P2P が震度速報だけのときは、Wolfx の一覧の震源で補う
        var lent = own is not null || pool.FirstOrDefault()?.Source != "p2p"
            ? null
            : live.LastOrDefault(r => r.Source == "wolfx" && r.Hypocenter is not null);
        var withHypo = own ?? lent;
        var withInt = pool.LastOrDefault(r => r.Areas.Count > 0 || r.Stations.Count > 0 || r.MaxInt is not null);
        var withStations = pool.LastOrDefault(r => r.Stations.Count > 0);
        var maxInt = withInt?.MaxInt;
        // 震度の最大は、地域・観測点の最大と食い違わないように大きいほうを採る
        foreach (var a in withInt?.Areas ?? [])
            if (maxInt is null || Intensity.Rank(a.Int) > Intensity.Rank(maxInt)) maxInt = a.Int;
        return new Quake
        {
            Id = id,
            EventId = eventId,
            Status = status,
            OriginTime = pool.LastOrDefault(r => r.OriginTime is not null)?.OriginTime ?? sorted.FirstOrDefault(r => r.TargetTime is not null)?.TargetTime,
            Hypocenter = withHypo?.Hypocenter,
            Magnitude = withHypo?.Magnitude,
            MagnitudeText = withHypo?.MagnitudeText,
            MaxInt = maxInt,
            Areas = withInt?.Areas ?? [],
            Stations = withStations?.Stations ?? [],
            Comments = pool.LastOrDefault(r => r.Comments.Count > 0)?.Comments ?? [],
            Foreign = pool.Any(r => r.Kind == "foreign"),
            Cancelled = reports.Count > 0 && live.Count == 0,
            Provisional = jma.Count == 0,
            Sources = Union([], sorted.Select(r => r.Source)),
            HypocenterSource = lent is not null ? "wolfx" : null,
            Reports = sorted,
            UpdatedAt = updatedAt,
        };
    }

    /// <summary>地震情報。取消は一連の情報 (同じ種別) 全体を取り消す。同じ報の二度目は捨てる</summary>
    public static Quake? Quake(Quake? prev, QuakeReport r, string id, string? eventId, string status, string now)
    {
        var reports = prev?.Reports ?? [];
        if (reports.Any(x => SameReport(x, r))) return null;
        var next = reports.ToList();
        if (r.InfoType == "取消")
            next = [.. next.Select(x => x.Source == r.Source && x.Code == r.Code ? x with { Cancelled = true } : x)];
        next.Add(r);
        return Summarize(prev?.Id ?? id, prev?.EventId ?? eventId, prev?.Status ?? status, now, next);
    }

    /// <summary>番号が合わないときに同じ地震とみなす、発生の時刻の差の上限 (自前の値。90 秒)</summary>
    public const double LinkWindowMs = 90_000;

    /// <summary>報と地震が同じ地震か (地震識別番号が合わないとき。時刻が近く、震度の地域が 1 つでも重なる)</summary>
    public static bool SameQuakeByTime(Quake q, QuakeReport r)
    {
        var t = Ms(r.OriginTime ?? r.TargetTime);
        var qt = Ms(q.OriginTime);
        if (!double.IsFinite(t) || !double.IsFinite(qt)) return false;
        if (Math.Abs(t - qt) > LinkWindowMs) return false;
        if (r.Areas.Count == 0 || q.Areas.Count == 0) return true;
        var names = q.Areas.Select(a => a.Name).ToHashSet();
        return r.Areas.Any(a => names.Contains(a.Name));
    }

    /// <summary>
    /// 津波。予報区の並びは置き換え、観測は付け足す (同じ観測点は新しいほうで)。P2P・Wolfx は気象庁の XML が来るまでのつなぎ。
    /// 気象庁ホームページの JSON (jma-bosai-eqvol) は気象庁 XML と同じに扱う
    /// </summary>
    public static Tsunami? Tsunami(Tsunami? prev, TsunamiReport r, string id, string now)
    {
        var official = r.Source is "jma" or "jma-bosai-eqvol";
        if (prev is not null && !official && !prev.Provisional) return null;
        if (prev is not null && r.Source == "wolfx" && Ms(r.ReportedAt) <= Ms(prev.IssuedAt)) return null;
        var replacesP2p = prev?.Provisional == true && official;
        if (prev is not null && !replacesP2p && Ms(r.ReportedAt) < Ms(prev.IssuedAt) && r.Code != "VTSE52") return null;
        if (prev is not null && r.ReportedAt == prev.IssuedAt && r.Source == "p2p" && prev.Sources.Contains("p2p")) return null;
        // 気象庁 XML で受けた同じ報を予備で受け直しても採らない
        if (prev is not null && r.Source == "jma-bosai-eqvol" && r.InfoType == "発表" && prev.AreasSource == "jma" && Ms(r.ReportedAt) == Ms(prev.IssuedAt))
            return null;
        var b = prev ?? new Tsunami
        {
            Id = id,
            EventIds = [],
            Status = r.Status,
            IssuedAt = r.ReportedAt,
            Areas = [],
            Observations = [],
            Cancelled = false,
            Ended = false,
            Provisional = true,
            Sources = [],
            UpdatedAt = now,
        };
        if (r.InfoType == "取消")
        {
            if (r.Code is "VTSE52" or "VTSE51")
                return b with { Observations = [.. b.Observations.Where(o => r.Code == "VTSE52" ? !o.Offshore : o.Offshore)], UpdatedAt = now };
            return b with { Cancelled = true, Ended = true, UpdatedAt = now };
        }
        var observations = b.Observations.ToList();
        foreach (var o in r.Observations)
        {
            var i = observations.FindIndex(x => x.Station == o.Station && x.Offshore == o.Offshore);
            if (i >= 0) observations[i] = o;
            else observations.Add(o);
        }
        var areas = r.Areas ?? b.Areas;
        var jmaAreas = official && r.Areas is not null;
        return b with
        {
            EventIds = Union(b.EventIds, r.EventIds),
            IssuedAt = r.Code == "VTSE52" ? b.IssuedAt : r.ReportedAt,
            Headline = r.Headline ?? b.Headline,
            Areas = areas,
            Observations = observations,
            Ended = !areas.Any(a => a.Grade != "none"),
            Provisional = b.Provisional && !jmaAreas,
            Sources = Union(b.Sources, [r.Source]),
            AreasSource = r.Areas is not null ? r.Source : b.AreasSource,
            UpdatedAt = now,
        };
    }

    /// <summary>お知らせ。同じ番号の新しい報で置き換え、取消で無効にする。Wolfx の予備の後の気象庁 XML の同じ報は置き換える</summary>
    public static Advisory? Advisory(Advisory? prev, Advisory a, string now)
    {
        if (prev is not null && Ms(a.ReportedAt) < Ms(prev.ReportedAt)) return null;
        if (prev is not null && Ms(a.ReportedAt) == Ms(prev.ReportedAt) && a.InfoType == prev.InfoType && !(prev.Source == "wolfx" && a.Source is null))
            return null;
        if (a.InfoType == "取消")
        {
            if (prev is null) return a with { Cancelled = true, UpdatedAt = now };
            return prev with { InfoType = "取消", ReportedAt = a.ReportedAt, Cancelled = true, UpdatedAt = now };
        }
        return a with { Cancelled = false, UpdatedAt = now };
    }

    static LongPeriod FromReport(LongPeriodReport r, string id, bool cancelled, string now) => new()
    {
        Id = id,
        EventId = r.EventId,
        Status = r.Status,
        ReportedAt = r.ReportedAt,
        Serial = r.Serial,
        InfoType = r.InfoType,
        Cancelled = cancelled,
        Headline = r.Headline,
        OriginTime = r.OriginTime,
        Hypocenter = r.Hypocenter,
        Magnitude = r.Magnitude,
        MagnitudeText = r.MagnitudeText,
        MaxInt = r.MaxInt,
        MaxLg = r.MaxLg,
        Category = r.Category,
        Areas = r.Areas,
        Stations = r.Stations,
        Url = r.Url,
        UpdatedAt = now,
    };

    /// <summary>長周期地震動に関する観測情報。新しい報で置き換える。取消は前の報の中身を残して印を付ける</summary>
    public static LongPeriod? LongPeriod(LongPeriod? prev, LongPeriodReport r, string id, string now)
    {
        if (prev is not null && Ms(r.ReportedAt) < Ms(prev.ReportedAt)) return null;
        if (prev is not null && r.ReportedAt == prev.ReportedAt && r.InfoType == prev.InfoType) return null;
        if (r.InfoType == "取消")
        {
            var b = prev ?? FromReport(r, id, false, now);
            return b with { Id = id, InfoType = "取消", ReportedAt = r.ReportedAt, Cancelled = true, UpdatedAt = now };
        }
        return FromReport(r, id, false, now);
    }
}
