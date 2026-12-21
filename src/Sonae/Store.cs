using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>台風のこれまでの経路の点 (src/lib/map/typhoon.ts の TrackPoint)</summary>
public sealed record TrackPoint(string Time, double Lat, double Lon);

/// <summary>
/// 受けたものを DB に入れ、変わった姿を events に足す (src/lib/server/store.ts)。情報源の中の重複は raw_messages の鍵で、
/// 情報源をまたいだ重複は Merge の新旧の判定で除く
/// </summary>
public sealed partial class Store(Database db, Func<string>? now = null)
{
    const double Day = 24 * 60 * 60 * 1000;
    /// <summary>原文を残す期間 (docs/design.md の 2.1)</summary>
    const int RawRetentionDays = 30;

    readonly Func<string> now = now ?? (() => Time.NowIso());

    public Database Db => db;

    /// <summary>eews の鍵。通常は地震識別番号のまま、訓練・試験は後ろに付けて分ける</summary>
    static string EewKey(string eventId, string status) => status == "normal" ? eventId : $"{eventId}-{status}";

    static string Iso(double ms) => Time.Iso((long)ms);

    static T Parse<T>(string data) => Json.Read<T>(data) ?? throw new InvalidDataException("DB の JSON が読めません");

    /// <summary>DB の津波を読む。前は予備の源を jma-bosai と書いていたので jma-bosai-eqvol に読み替える</summary>
    public static Tsunami ReadTsunami(string data)
    {
        var t = Parse<Tsunami>(data);
        static string Old(string s) => s == "jma-bosai" ? "jma-bosai-eqvol" : s;
        return t with { Sources = [.. t.Sources.Select(Old)], AreasSource = t.AreasSource is { } a ? Old(a) : null };
    }

    public bool Seen(string source, string key) =>
        db.Use(c => Sql.Exists(c, "SELECT 1 FROM raw_messages WHERE source = ? AND key = ?", source, key));

    static byte[] Gzip(string s)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            gz.Write(Encoding.UTF8.GetBytes(s));
        return ms.ToArray();
    }

    /// <summary>
    /// 1 通を入れる。もう受けた鍵なら何もしない。変わった姿を、足した順に返す。
    /// 読み取りに失敗した電文も原文は残す (正規化を直したら流し直せるように)
    /// </summary>
    public List<SonaeEvent> Ingest(Incoming m) => db.Use(c =>
    {
        using var tx = c.BeginTransaction();
        var inserted = Sql.Run(c,
            "INSERT OR IGNORE INTO raw_messages (source, key, code, received_at, body, error) VALUES (?, ?, ?, ?, ?, ?)",
            m.Source, m.Key, m.Code, now(), m.Body is null ? null : Gzip(m.Body), m.Error);
        if (inserted == 0)
        {
            tx.Commit();
            return new List<SonaeEvent>();
        }
        var events = m.Items.SelectMany(item => Apply(c, item)).ToList();
        tx.Commit();
        return events;
    });

    List<SonaeEvent> Apply(SqliteConnection c, Normalized item)
    {
        var at = now();
        switch (item)
        {
            case EewItem { Report: var r }:
                {
                    // 訓練・試験が本番と同じ地震識別番号で来ても混ぜない
                    var next = Merge.Eew(Eew(c, r.EventId, r.Status), r, at);
                    if (next is null) return [];
                    var key = EewKey(next.EventId, next.Status);
                    Sql.Run(c, """
                        INSERT INTO eews (event_id, status, issued_at, data) VALUES (?, ?, ?, ?)
                                     ON CONFLICT (event_id) DO UPDATE SET status = excluded.status,
                                       issued_at = excluded.issued_at, data = excluded.data
                        """, key, next.Status, next.IssuedAt, Json.Write(next));
                    return [Event(c, "eew", key, Json.Write(next))];
                }
            case QuakeItem q:
                {
                    var prev = FindQuake(c, q);
                    var suffix = q.Status == "normal" ? "" : $"-{q.Status}";
                    var digits = NotDigits().Replace(q.Report.OriginTime ?? q.Report.ReportedAt, "");
                    var id = !string.IsNullOrEmpty(q.EventId) ? $"{q.EventId}{suffix}" : $"{q.Report.Source}-{digits[..Math.Min(14, digits.Length)]}{suffix}";
                    var next = Merge.Quake(prev, q.Report, id, q.EventId, q.Status, at);
                    if (next is null) return [];
                    Sql.Run(c, """
                        INSERT INTO quakes (id, event_id, status, origin_time, updated_at, data)
                                     VALUES (?, ?, ?, ?, ?, ?)
                                     ON CONFLICT (id) DO UPDATE SET event_id = excluded.event_id,
                                       origin_time = excluded.origin_time, updated_at = excluded.updated_at,
                                       data = excluded.data
                        """, next.Id, next.EventId, next.Status, next.OriginTime, next.UpdatedAt, Json.Write(next));
                    return [Event(c, "quake", next.Id, Json.Write(next))];
                }
            case TsunamiItem { Report: var r }:
                {
                    var prev = FindTsunami(c, r);
                    // 訓練・試験は後ろに付けて分ける。地震の番号が無い津波は p2p-<報告の時刻> (受けた所を表さない。前からの id のまま)
                    var suffix = r.Status == "normal" ? "" : $"-{r.Status}";
                    var digits = NotDigits().Replace(r.ReportedAt, "");
                    var id = prev?.Id ?? (r.EventIds.FirstOrDefault() is { Length: > 0 } e ? $"{e}{suffix}" : $"p2p-{digits[..Math.Min(14, digits.Length)]}{suffix}");
                    var next = Merge.Tsunami(prev, r, id, at);
                    if (next is null) return [];
                    Sql.Run(c, """
                        INSERT INTO tsunamis (id, status, ended, issued_at, data) VALUES (?, ?, ?, ?, ?)
                                     ON CONFLICT (id) DO UPDATE SET ended = excluded.ended,
                                       issued_at = excluded.issued_at, data = excluded.data
                        """, next.Id, next.Status, next.Ended ? 1 : 0, next.IssuedAt, Json.Write(next));
                    return [Event(c, "tsunami", next.Id, Json.Write(next))];
                }
            case AdvisoryItem { Advisory: var a }:
                {
                    var next = Merge.Advisory(Advisory(c, a.Id), a, at);
                    if (next is null) return [];
                    Sql.Run(c, """
                        INSERT INTO advisories (id, status, reported_at, data) VALUES (?, ?, ?, ?)
                                     ON CONFLICT (id) DO UPDATE SET reported_at = excluded.reported_at,
                                       data = excluded.data
                        """, next.Id, next.Status, next.ReportedAt, Json.Write(next));
                    return [Event(c, "advisory", next.Id, Json.Write(next))];
                }
            case ForeignItem { Report: var r }:
                return ApplyForeign(c, r, at);
            case VolcanoItem v:
                return ApplyVolcano(c, v.Volcano, at, v.Ash);
            case LongPeriodItem { Report: var r }:
                {
                    var id = EewKey(r.EventId, r.Status);
                    var next = Merge.LongPeriod(LongPeriod(c, id), r, id, at);
                    if (next is null) return [];
                    Sql.Run(c, """
                        INSERT INTO long_periods (id, event_id, status, reported_at, data) VALUES (?, ?, ?, ?, ?)
                                     ON CONFLICT (id) DO UPDATE SET reported_at = excluded.reported_at, data = excluded.data
                        """, next.Id, next.EventId, next.Status, next.ReportedAt, Json.Write(next));
                    return [Event(c, "longperiod", next.Id, Json.Write(next))];
                }
            case WarningItem { Warning: var w }:
                return ApplyWarning(c, w, at);
            case WeatherItem { Info: var w }:
                return ApplyWeatherInfo(c, w, at);
            case OutlookItem { Outlook: var o }:
                return ApplyOutlook(c, o, at);
            case TyphoonProbItem p:
                ApplyTyphoonProbability(c, p.Probability, p.InfoType);
                return [];
            default:
                return [];
        }
    }

    [GeneratedRegex("[^0-9]")]
    private static partial Regex NotDigits();

    /// <summary>警報・注意報の、通知と画面に効く中身 (訂正の訂正を見分ける。種類・受けた所・時刻の印は除く)</summary>
    static string WarningContent(WeatherWarning w) => Json.Write(w with { InfoType = "", Source = null, UpdatedAt = "" });

    /// <summary>気象の報の、通知と画面に効く中身</summary>
    static string InfoContent(WeatherInfo w) => Json.Write(w with { Id = "", InfoType = "", Source = null, UpdatedAt = "", Cancelled = false });

    /// <summary>
    /// 気象警報・注意報。府県予報区と種別ごとの状態を、新しい報で置き換える。前の報より古い報は捨てる。同じ時刻の報は訂正なら置き換える。
    /// 予備 (source: jma-bosai) の報は同じ時刻の気象庁 XML の報で置き換え、気象庁 XML の報を同じ時刻の予備の報では置き換えない
    /// </summary>
    List<SonaeEvent> ApplyWarning(SqliteConnection c, WeatherWarning w, string at)
    {
        if (Warning(c, w.Id) is { } prev)
        {
            var d = Time.Ms(w.ReportedAt) - Time.Ms(prev.ReportedAt);
            if (d < 0) return [];
            if (d == 0)
            {
                var fix = w.InfoType == "訂正";
                var prevFix = prev.InfoType == "訂正";
                var take = w.Source is null
                    // 気象庁 XML: 予備の報は置き換える (予備の訂正を訂正でない報で戻さない)。XML どうしは訂正だけ置き換える
                    ? prev.Source == "jma-bosai" ? !(prevFix && !fix) : fix
                    // 予備: 訂正だけを採る。手元も予備の訂正なら中身が違うときだけ。手元が気象庁 XML の訂正なら採らない
                    : fix && (!prevFix || (prev.Source == "jma-bosai" && WarningContent(prev) != WarningContent(w)));
                if (!take) return [];
            }
        }
        var next = w with { UpdatedAt = at };
        Sql.Run(c, """
            INSERT INTO weather_warnings (id, code, office, status, reported_at, data)
                     VALUES (?, ?, ?, ?, ?, ?)
                     ON CONFLICT (id) DO UPDATE SET reported_at = excluded.reported_at, data = excluded.data
            """, next.Id, next.Code, next.Office.Code, next.Status, next.ReportedAt, Json.Write(next));
        return [Event(c, "warning", next.Id, Json.Write(next))];
    }

    /// <summary>気象の、報ごとの情報。取消は同じ一連の情報のいちばん新しい報に印を付け、訂正はその報を置き換える</summary>
    List<SonaeEvent> ApplyWeatherInfo(SqliteConnection c, WeatherInfo w, string at)
    {
        // 予備から受けた発表は、同じ報 (同じ id) を受けていれば採らない
        if (w.Source == "jma-bosai" && w.InfoType == "発表" && Sql.Exists(c, "SELECT 1 AS n FROM weather_infos WHERE id = ?", w.Id))
            return [];
        var next = w with { Cancelled = w.InfoType == "取消", UpdatedAt = at };
        if (w.InfoType != "発表")
        {
            var latest = Sql.Text(c, """
                SELECT data FROM weather_infos WHERE series = ?
                           ORDER BY datetime(reported_at) DESC LIMIT 1
                """, w.Series);
            // 訂正は、同じ一連の情報で同じ時刻の報を置き換える。無ければ一連の情報のいちばん新しい報を置き換える
            var same = w.InfoType == "訂正"
                ? Sql.Text(c, """
                    SELECT data FROM weather_infos WHERE series = ?
                                     AND datetime(reported_at) = datetime(?) LIMIT 1
                    """, w.Series, w.ReportedAt)
                : null;
            var row = same ?? latest;
            var prev = row is null ? null : Parse<WeatherInfo>(row);
            // 予備の訂正は、手元も訂正で中身が同じなら採らない。手元が気象庁 XML の訂正なら比べずに採らない
            if (w.Source == "jma-bosai" && w.InfoType == "訂正" && prev?.InfoType == "訂正" &&
                (prev.Source != "jma-bosai" || InfoContent(prev) == InfoContent(w)))
                return [];
            if (prev is not null && w.InfoType == "取消")
            {
                if (prev.Cancelled) return [];
                next = prev with { Cancelled = true, UpdatedAt = at };
            }
            else if (w.InfoType == "取消" && w.Kind == "bosai")
            {
                // 取り消す報を持っていない気象防災速報の取消は、並べない
                return [];
            }
            else if (prev is not null)
            {
                next = next with { Id = prev.Id };
            }
        }
        Sql.Run(c, """
            INSERT INTO weather_infos (id, series, kind, status, reported_at, data)
                     VALUES (?, ?, ?, ?, ?, ?)
                     ON CONFLICT (id) DO UPDATE SET reported_at = excluded.reported_at, data = excluded.data
            """, next.Id, next.Series, next.Kind, next.Status, next.ReportedAt, Json.Write(next));
        return [Event(c, "weather", next.Id, Json.Write(next))];
    }

    /// <summary>台風の暴風域に入る確率。台風ごとにいちばん新しい報だけを持つ。取消はその台風の確率を消す。イベントは出さない</summary>
    void ApplyTyphoonProbability(SqliteConnection c, TyphoonProbability p, string infoType)
    {
        if (infoType == "取消")
        {
            Sql.Run(c, "DELETE FROM typhoon_probs WHERE series = ?", p.Series);
            return;
        }
        if (Sql.Text(c, "SELECT data FROM typhoon_probs WHERE series = ?", p.Series) is { } row)
        {
            var prev = Parse<TyphoonProbability>(row);
            var d = Time.Ms(p.ReportedAt) - Time.Ms(prev.ReportedAt);
            if (d < 0 || (d == 0 && infoType != "訂正")) return;
        }
        Sql.Run(c, """
            INSERT INTO typhoon_probs (series, status, reported_at, data) VALUES (?, ?, ?, ?)
                     ON CONFLICT (series) DO UPDATE SET status = excluded.status,
                       reported_at = excluded.reported_at, data = excluded.data
            """, p.Series, p.Status, p.ReportedAt, Json.Write(p));
    }

    /// <summary>1 つの台風のこれまでの経路 (新しい 500 通までを見る)</summary>
    public List<TrackPoint> TyphoonTrack(string series) => TrackPoints(db.Use(c => Sql.Texts(c, """
        SELECT data FROM weather_infos WHERE series = ? AND kind = 'typhoon' AND status = 'normal'
                   ORDER BY datetime(reported_at) DESC LIMIT 500
        """, series)).Select(Parse<WeatherInfo>));

    /// <summary>
    /// 1 つの台風の報から、これまでの経路の点を作る (src/lib/map/typhoon.ts の trackPoints)。取消・訓練・試験と中心の無い報は使わない。
    /// 同じ実況の時刻の報が幾つもあれば、あとに発表したものを採る。時刻の順
    /// </summary>
    public static List<TrackPoint> TrackPoints(IEnumerable<WeatherInfo> reports)
    {
        var byTime = new Dictionary<string, (double At, TrackPoint P)>();
        foreach (var w in reports)
        {
            var t = w.Typhoon;
            if (w.Kind != "typhoon" || w.Status != "normal" || w.Cancelled) continue;
            if (t?.Lat is not { } lat || t.Lon is not { } lon) continue;
            var ms = Time.Parse(t.Time ?? w.ReportedAt);
            if (double.IsNaN(ms)) continue;
            var time = Iso(ms);
            var at = Time.Parse(w.ReportedAt);
            if (byTime.TryGetValue(time, out var prev) && prev.At >= at) continue;
            byTime[time] = (at, new TrackPoint(time, lat, lon));
        }
        return Merge.StableSort(byTime.Values.Select(x => x.P), (a, b) => Time.Parse(a.Time) - Time.Parse(b.Time));
    }

    public TyphoonProbability? TyphoonProbability(string series) =>
        db.Use(c => Sql.Text(c, "SELECT data FROM typhoon_probs WHERE series = ?", series)) is { } row ? Parse<TyphoonProbability>(row) : null;

    /// <summary>早期注意情報。府県予報区と種別ごとのいまの 1 通を、新しい報で置き換える (前の報より古い報は捨てる)</summary>
    List<SonaeEvent> ApplyOutlook(SqliteConnection c, WarningOutlook o, string at)
    {
        if (Sql.Text(c, "SELECT reported_at FROM weather_outlooks WHERE id = ?", o.Id) is { } prev && Time.Ms(o.ReportedAt) <= Time.Ms(prev))
            return [];
        var next = o with { UpdatedAt = at };
        Sql.Run(c, """
            INSERT INTO weather_outlooks (id, code, office, status, reported_at, data)
                     VALUES (?, ?, ?, ?, ?, ?)
                     ON CONFLICT (id) DO UPDATE SET reported_at = excluded.reported_at, data = excluded.data
            """, next.Id, next.Code, next.Office.Code, next.Status, next.ReportedAt, Json.Write(next));
        return [Event(c, "outlook", next.Id, Json.Write(next))];
    }

    /// <summary>いまの早期注意情報 (訓練・試験は除く)</summary>
    public List<WarningOutlook> Outlooks() =>
        [.. db.Use(c => Sql.Texts(c, "SELECT data FROM weather_outlooks WHERE status = 'normal'")).Select(Parse<WarningOutlook>)];

    public WeatherInfo? WeatherInfo(string id) =>
        db.Use(c => Sql.Text(c, "SELECT data FROM weather_infos WHERE id = ?", id)) is { } row ? Parse<WeatherInfo>(row) : null;

    /// <summary>
    /// 新しい順の気象の報。解説の情報は数に入れず、この 3 日の分から一連の情報ごとにいちばん新しい報を notes 件まで足す
    /// </summary>
    public List<WeatherInfo> WeatherInfos(int limit = 100, int notes = 60)
    {
        var kinds = string.Join(", ", Warnings.NoteKinds.Select(k => $"'{k}'"));
        var since = Iso(Time.Ms(now()) - 3 * Day);
        var (main, noteRows) = db.Use(c => (
            Sql.Texts(c, $"""
                SELECT data FROM weather_infos WHERE status = 'normal' AND kind NOT IN ({kinds})
                           ORDER BY datetime(reported_at) DESC LIMIT ?
                """, limit),
            Sql.Texts(c, $"""
                SELECT data FROM weather_infos WHERE status = 'normal' AND kind IN ({kinds})
                               AND datetime(reported_at) > datetime(?)
                             ORDER BY datetime(reported_at) DESC LIMIT 2000
                """, since)));
        var note = CollapseNotes(noteRows.Select(Parse<WeatherInfo>)).Take(notes);
        return Merge.StableSort(main.Select(Parse<WeatherInfo>).Concat(note), (a, b) => Time.Ms(b.ReportedAt) - Time.Ms(a.ReportedAt));
    }

    /// <summary>新しい順の気象の報から、解説の情報と台風情報を一連の情報ごとにいちばん新しい 1 つにする</summary>
    public static IEnumerable<WeatherInfo> CollapseNotes(IEnumerable<WeatherInfo> infos)
    {
        var seen = new HashSet<string>();
        foreach (var x in infos)
        {
            if (!Warnings.NoteKinds.Contains(x.Kind) && x.Kind != "typhoon") yield return x;
            else if (seen.Add(x.Series)) yield return x;
        }
    }

    static WeatherWarning? Warning(SqliteConnection c, string id) =>
        Sql.Text(c, "SELECT data FROM weather_warnings WHERE id = ?", id) is { } row ? Parse<WeatherWarning>(row) : null;

    /// <summary>1 つの府県予報区の、種別ごとの最後の報 (訓練・試験は除く)</summary>
    public List<WeatherWarning> OfficeWarnings(string office) =>
        [.. db.Use(c => Sql.Texts(c, "SELECT data FROM weather_warnings WHERE office = ? AND status = 'normal'", office)).Select(Parse<WeatherWarning>)];

    /// <summary>いまの気象警報・注意報 (訓練・試験は除く)</summary>
    public List<WeatherWarning> CurrentWarnings() =>
        [.. db.Use(c => Sql.Texts(c, """
            SELECT data FROM weather_warnings WHERE status = 'normal'
                     ORDER BY datetime(reported_at) DESC
            """)).Select(Parse<WeatherWarning>)];

    /// <summary>海外の地震。同じ機関の同じ id の発表は置き換え、無ければ時刻・位置・M の近い地震にまとめる。中身が変わらなければイベントを出さない</summary>
    List<SonaeEvent> ApplyForeign(SqliteConnection c, ForeignReport r, string at)
    {
        var key = $" {r.Source}:{r.SourceId} ";
        var t = Time.Parse(r.OriginTime);
        if (!double.IsFinite(t)) return [];
        var candidates = Sql.Texts(c, """
            SELECT data FROM foreign_quakes
                     WHERE instr(sources, ?) > 0
                        OR datetime(origin_time) BETWEEN datetime(?) AND datetime(?)
            """, key, Iso(t - 10 * 60_000), Iso(t + 10 * 60_000)).Select(Parse<ForeignQuake>).ToList();
        var prev = candidates.FirstOrDefault(q => q.Reports.Any(x => x.Source == r.Source && x.SourceId == r.SourceId)) ??
            candidates.FirstOrDefault(q =>
                // 同じ機関の別の地震とは結ばない
                !q.Reports.Any(x => x.Source == r.Source) &&
                Foreign.Same(q.OriginTime, q.Lat, q.Lon, q.Magnitude, r.OriginTime, r.Lat, r.Lon, r.Magnitude));
        var reports = (prev?.Reports.Where(x => !(x.Source == r.Source && x.SourceId == r.SourceId)) ?? []).Append(r).ToList();
        var id = prev?.Id ?? $"{r.Source}-{r.SourceId}";
        var next = Foreign.FromReports(id, reports, at);
        if (prev is not null && Json.Write(prev with { UpdatedAt = "" }) == Json.Write(next with { UpdatedAt = "" })) return [];
        Sql.Run(c, """
            INSERT INTO foreign_quakes (id, origin_time, sources, updated_at, data)
                     VALUES (?, ?, ?, ?, ?)
                     ON CONFLICT (id) DO UPDATE SET origin_time = excluded.origin_time,
                       sources = excluded.sources, updated_at = excluded.updated_at,
                       data = excluded.data
            """, next.Id, next.OriginTime, $" {string.Join("  ", next.Reports.Select(x => $"{x.Source}:{x.SourceId}"))} ", next.UpdatedAt, Json.Write(next));
        return [Event(c, "foreign", next.Id, Json.Write(next))];
    }

    public ForeignQuake? ForeignQuake(string id) =>
        db.Use(c => Sql.Text(c, "SELECT data FROM foreign_quakes WHERE id = ?", id)) is { } row ? Parse<ForeignQuake>(row) : null;

    /// <summary>新しい順の海外の地震</summary>
    public List<ForeignQuake> ForeignQuakes(int limit = 100) =>
        [.. db.Use(c => Sql.Texts(c, "SELECT data FROM foreign_quakes ORDER BY datetime(origin_time) DESC LIMIT ?", limit)).Select(Parse<ForeignQuake>)];

    /// <summary>火山の報は 1 つずつ行にする。取消は、同じ一連の情報のいちばん新しい報に印を付ける</summary>
    List<SonaeEvent> ApplyVolcano(SqliteConnection c, Volcano v, string at, List<AshWindow>? ash)
    {
        var series = $"{v.Code}-{v.EventId}";
        var next = v with { Cancelled = v.InfoType == "取消", UpdatedAt = at };
        if (v.InfoType != "発表")
        {
            var row = Sql.Text(c, """
                SELECT data FROM volcanoes WHERE series = ? AND status = ?
                           ORDER BY datetime(reported_at) DESC LIMIT 1
                """, series, v.Status);
            var prev = row is null ? null : Parse<Volcano>(row);
            if (prev is not null && v.InfoType == "取消")
            {
                if (prev.Cancelled) return [];
                next = prev with { Cancelled = true, UpdatedAt = at };
            }
            else if (prev is not null)
            {
                // 訂正は前の報を置き換える (同じ id のまま)
                next = next with { Id = prev.Id };
            }
        }
        Sql.Run(c, """
            INSERT INTO volcanoes (id, series, status, reported_at, data) VALUES (?, ?, ?, ?, ?)
                     ON CONFLICT (id) DO UPDATE SET reported_at = excluded.reported_at,
                       data = excluded.data
            """, next.Id, series, next.Status, next.ReportedAt, Json.Write(next));
        if (ash is { Count: > 0 } && !next.Cancelled) PutAsh(c, next, series, ash);
        return [Event(c, "volcano", next.Id, Json.Write(next))];
    }

    /// <summary>降灰予報の範囲を、報の id ごとに置く。定時 (VFVO53) は同じ series のいちばん新しい報だけを残す</summary>
    static void PutAsh(SqliteConnection c, Volcano v, string series, List<AshWindow> ash)
    {
        if (v.Code == "VFVO53" && Sql.Exists(c, """
            SELECT 1 FROM volcano_ash WHERE series = ? AND id <> ?
                         AND datetime(reported_at) > datetime(?)
            """, series, v.Id, v.ReportedAt))
            return;
        Sql.Run(c, """
            INSERT INTO volcano_ash (id, series, reported_at, data) VALUES (?, ?, ?, ?)
                     ON CONFLICT (id) DO UPDATE SET reported_at = excluded.reported_at,
                       data = excluded.data
            """, v.Id, series, v.ReportedAt, Json.Write(ash));
        if (v.Code == "VFVO53")
            Sql.Run(c, """
                DELETE FROM volcano_ash WHERE series = ? AND id <> ?
                             AND datetime(reported_at) <= datetime(?)
                """, series, v.Id, v.ReportedAt);
    }

    /// <summary>降灰予報の範囲 (地図に描く)。受けていない・範囲の無い・取り消された報は null</summary>
    public VolcanoAshMap? VolcanoAsh(string id)
    {
        var v = Volcano(id);
        if (v is null || v.Cancelled) return null;
        if (db.Use(c => Sql.Text(c, "SELECT data FROM volcano_ash WHERE id = ?", id)) is not { } row) return null;
        return new VolcanoAshMap { Id = id, Code = v.Code, ReportedAt = v.ReportedAt, Windows = Parse<List<AshWindow>>(row) };
    }

    SonaeEvent Event(SqliteConnection c, string type, string key, string data)
    {
        var seq = Sql.Scalar(c, "INSERT INTO events (at, type, key, data) VALUES (?, ?, ?, ?) RETURNING seq", now(), type, key, data);
        return new SonaeEvent(seq is long n ? n : 0, type, data);
    }

    /// <summary>地震識別番号で、無ければ時刻の近い地震で結ぶ</summary>
    static Quake? FindQuake(SqliteConnection c, QuakeItem item)
    {
        if (!string.IsNullOrEmpty(item.EventId) &&
            Sql.Text(c, "SELECT data FROM quakes WHERE event_id = ? AND status = ?", item.EventId, item.Status) is { } row)
            return Parse<Quake>(row);
        var t = Time.Ms(item.Report.OriginTime ?? item.Report.TargetTime);
        if (!double.IsFinite(t)) return null;
        var candidates = Sql.Texts(c, """
            SELECT data FROM quakes WHERE status = ?
                       AND datetime(origin_time) BETWEEN datetime(?) AND datetime(?)
            """, item.Status, Iso(t - 5 * 60_000), Iso(t + 5 * 60_000)).Select(Parse<Quake>);
        return candidates.FirstOrDefault(q =>
            // 番号が付いた地震どうしは、番号が違えば別の地震 (震度速報だけは自動で、番号がずれうる)
            (string.IsNullOrEmpty(q.EventId) || string.IsNullOrEmpty(item.EventId) || item.Report.Kind == "scale" || q.Reports.All(r => r.Kind == "scale")) &&
            Merge.SameQuakeByTime(q, item.Report));
    }

    /// <summary>地震識別番号が重なる津波、無ければ番号の無いいま続いている津波に結ぶ</summary>
    static Tsunami? FindTsunami(SqliteConnection c, TsunamiReport r)
    {
        var at = Time.Ms(r.ReportedAt);
        if (!double.IsFinite(at)) return null;
        var recent = Sql.Texts(c, "SELECT data FROM tsunamis WHERE status = ? AND datetime(issued_at) >= datetime(?) ORDER BY datetime(issued_at) DESC",
            r.Status, Iso(at - 2 * Day)).Select(ReadTsunami).ToList();
        if (r.EventIds.Count > 0)
        {
            var byId = recent.FirstOrDefault(t => t.EventIds.Any(r.EventIds.Contains));
            if (byId is not null) return byId;
            // P2P で先に受けた津波 (番号なし) が続いていれば、そこに重ねる
            return recent.FirstOrDefault(t => t.EventIds.Count == 0 && !t.Ended && Math.Abs(Time.Ms(r.ReportedAt) - Time.Ms(t.IssuedAt)) < 60 * 60_000);
        }
        return recent.FirstOrDefault(t => !t.Ended && !t.Cancelled);
    }

    static Eew? Eew(SqliteConnection c, string eventId, string status) =>
        Sql.Text(c, "SELECT data FROM eews WHERE event_id = ?", EewKey(eventId, status)) is { } row ? Parse<Eew>(row) : null;

    public Eew? Eew(string eventId, string status = "normal") => db.Use(c => Eew(c, eventId, status));

    public Quake? Quake(string id) =>
        db.Use(c => Sql.Text(c, "SELECT data FROM quakes WHERE id = ?", id)) is { } row ? Parse<Quake>(row) : null;

    public Tsunami? Tsunami(string id) =>
        db.Use(c => Sql.Text(c, "SELECT data FROM tsunamis WHERE id = ?", id)) is { } row ? ReadTsunami(row) : null;

    static Advisory? Advisory(SqliteConnection c, string id) =>
        Sql.Text(c, "SELECT data FROM advisories WHERE id = ?", id) is { } row ? Parse<Advisory>(row) : null;

    public Advisory? Advisory(string id) => db.Use(c => Advisory(c, id));

    static LongPeriod? LongPeriod(SqliteConnection c, string id) =>
        Sql.Text(c, "SELECT data FROM long_periods WHERE id = ?", id) is { } row ? Parse<LongPeriod>(row) : null;

    /// <summary>長周期地震動に関する観測情報。id は地震識別番号 (訓練・試験は後ろに付く)</summary>
    public LongPeriod? LongPeriod(string id) => db.Use(c => LongPeriod(c, id));

    public LongPeriod? LongPeriodOf(string eventId, string status) => LongPeriod(EewKey(eventId, status));

    public List<LongPeriod> LongPeriods(int limit = 50) =>
        [.. db.Use(c => Sql.Texts(c, """
            SELECT data FROM long_periods WHERE status = 'normal'
                     ORDER BY datetime(reported_at) DESC LIMIT ?
            """, limit)).Select(Parse<LongPeriod>)];

    /// <summary>新しい順の地震。発生の時刻が無いもの (震度速報だけ) は更新の時刻で並べる</summary>
    public List<Quake> Quakes(int limit = 50) =>
        [.. db.Use(c => Sql.Texts(c, """
            SELECT data FROM quakes WHERE status = 'normal'
                     ORDER BY datetime(COALESCE(origin_time, updated_at)) DESC LIMIT ?
            """, limit)).Select(Parse<Quake>)];

    /// <summary>発生 (無ければ更新) の時刻が since 以後の地震。数で切らない</summary>
    public List<Quake> QuakesSince(string since) =>
        [.. db.Use(c => Sql.Texts(c, """
            SELECT data FROM quakes WHERE status = 'normal'
                     AND datetime(COALESCE(origin_time, updated_at)) >= datetime(?)
            """, since)).Select(Parse<Quake>)];

    public List<Tsunami> Tsunamis(int limit = 20) =>
        [.. db.Use(c => Sql.Texts(c, """
            SELECT data FROM tsunamis WHERE status = 'normal'
                     ORDER BY datetime(issued_at) DESC LIMIT ?
            """, limit)).Select(ReadTsunami)];

    public List<Eew> Eews(int limit = 20, bool includeTraining = false) =>
        [.. db.Use(c => Sql.Texts(c, $"""
            SELECT data FROM eews {(includeTraining ? "" : "WHERE status = 'normal'")}
                     ORDER BY datetime(issued_at) DESC LIMIT ?
            """, limit)).Select(Parse<Eew>)];

    public Volcano? Volcano(string id) =>
        db.Use(c => Sql.Text(c, "SELECT data FROM volcanoes WHERE id = ?", id)) is { } row ? Parse<Volcano>(row) : null;

    static bool IsRoutineVolcano(Volcano v) => v.Code is "VFVO52" or "VFVO53" or "VFVO60";

    /// <summary>新しい順の火山の報から、いつも出る種別を火山と種別ごとにいちばん新しい 1 つにする</summary>
    public static IEnumerable<Volcano> CollapseRoutineVolcanoes(IEnumerable<Volcano> reports)
    {
        var seen = new HashSet<string>();
        foreach (var r in reports)
        {
            if (!IsRoutineVolcano(r))
            {
                yield return r;
                continue;
            }
            var codes = string.Join(",", r.Volcanoes.Select(a => a.Code));
            if (seen.Add($"{r.Code}:{(codes.Length > 0 ? codes : r.EventId)}")) yield return r;
        }
    }

    /// <summary>新しい順の火山の報。いつも出る種別は数に入れず、この 2 日の分から火山と種別ごとにいちばん新しい報だけを足す</summary>
    public List<Volcano> Volcanoes(int limit = 50)
    {
        var since = Iso(Time.Ms(now()) - 2 * Day);
        var (main, routine) = db.Use(c => (
            Sql.Texts(c, """
                SELECT data FROM volcanoes WHERE status = 'normal'
                             AND series NOT LIKE 'VFVO52-%' AND series NOT LIKE 'VFVO53-%'
                             AND series NOT LIKE 'VFVO60-%'
                           ORDER BY datetime(reported_at) DESC LIMIT ?
                """, limit),
            Sql.Texts(c, """
                SELECT data FROM volcanoes WHERE status = 'normal'
                               AND (series LIKE 'VFVO52-%' OR series LIKE 'VFVO53-%'
                                 OR series LIKE 'VFVO60-%')
                               AND datetime(reported_at) > datetime(?)
                             ORDER BY datetime(reported_at) DESC LIMIT 2000
                """, since)));
        return Merge.StableSort(main.Select(Parse<Volcano>).Concat(CollapseRoutineVolcanoes(routine.Select(Parse<Volcano>))),
            (a, b) => Time.Ms(b.ReportedAt) - Time.Ms(a.ReportedAt));
    }

    /// <summary>火山ごとの、いまの噴火警報・予報 (取り消されたものは飛ばしてその前の報。地図の火山の印)</summary>
    public List<Volcano> VolcanoLevels()
    {
        var rows = db.Use(c => Sql.Texts(c, """
            SELECT data FROM volcanoes WHERE series LIKE 'VFVO50-%' AND status = 'normal'
                     ORDER BY datetime(reported_at) DESC LIMIT 2000
            """)).Select(Parse<Volcano>);
        var seen = new HashSet<string>();
        var out_ = new List<Volcano>();
        foreach (var r in rows)
        {
            if (r.Code != "VFVO50" || r.Cancelled || r.Status != "normal") continue;
            var fresh = r.Volcanoes.Where(a => !seen.Contains(a.Code)).ToList();
            if (fresh.Count == 0) continue;
            foreach (var a in fresh) seen.Add(a.Code);
            out_.Add(r);
        }
        return out_;
    }

    public List<Advisory> Advisories(int limit = 20) =>
        [.. db.Use(c => Sql.Texts(c, """
            SELECT data FROM advisories WHERE status = 'normal'
                     ORDER BY datetime(reported_at) DESC LIMIT ?
            """, limit)).Select(Parse<Advisory>)];

    /// <summary>SSE の埋め直し。seq より後のものを古い順に</summary>
    public List<SonaeEvent> EventsAfter(long seq, int limit = 500) =>
        db.Use(c => Sql.Rows(c, "SELECT seq, type, data FROM events WHERE seq > ? ORDER BY seq LIMIT ?",
            r => new SonaeEvent(r.GetInt64(0), r.GetString(1), r.GetString(2)), seq, limit));

    public long LastSeq() => db.Use(c => Sql.Scalar(c, "SELECT MAX(seq) AS seq FROM events") is long n ? n : 0);

    /// <summary>古い原文を捨てる。重複の除去の鍵は残す</summary>
    public int Prune(int days = RawRetentionDays)
    {
        var before = Iso(Time.Ms(now()) - days * Day);
        return db.Use(c =>
        {
            // 気象の警報・注意報などのイベントも同じ期間で捨てる (いまの状態は別の表にある)
            Sql.Run(c, "DELETE FROM events WHERE type IN ('warning', 'weather', 'outlook') AND at < ?", before);
            Sql.Run(c, "DELETE FROM typhoon_probs WHERE datetime(reported_at) < datetime(?)", before);
            Sql.Run(c, "DELETE FROM volcano_ash WHERE datetime(reported_at) < datetime(?)", before);
            return Sql.Run(c, "UPDATE raw_messages SET body = NULL WHERE body IS NOT NULL AND received_at < ?", before);
        });
    }
}
