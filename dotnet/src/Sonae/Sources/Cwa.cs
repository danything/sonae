using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;
using static Sonae.Sources.ForeignJs;

namespace Sonae.Sources;

/// <summary>
/// 台湾の中央氣象署 (CWA) の「顯著有感地震報告」(E-A0015-001、cwa.ts)。授権碼 (環境変数 CWA_API_KEY) が無ければ作らない
/// (登録の手順は docs/cwa.md)。新しい 10 件を 2 分ごとに取る。鍵は地震の番号と時刻・M・位置。
/// 時刻は台湾の時刻 (UTC+8) で時差の印が無い。政府資料開放授權條款 第 1 版、出典の表示が要る
/// </summary>
public static partial class Cwa
{
    public const string Url = "https://opendata.cwa.gov.tw/api/v1/rest/datastore/E-A0015-001";

    [GeneratedRegex(@"^https://(?:[a-z0-9-]+\.)*cwa\.gov\.tw/")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"[zZ]|[+-][0-9]{2}:?[0-9]{2}\z")]
    private static partial Regex ZonePattern();

    /// <summary>画面にリンクとして出してよい URL か (CWA とその下の名前の https だけ)</summary>
    public static bool Link(string url) => LinkPattern().IsMatch(url);

    /// <summary>「2026-11-13 10:20:30」(台湾の時刻) を ISO 8601 (UTC) に。時差が付いていればそれに従う</summary>
    public static string? ToIso(string? v)
    {
        if (string.IsNullOrEmpty(v)) return null;
        var s = Trim(v);
        var space = s.IndexOf(' ', StringComparison.Ordinal);
        if (space >= 0) s = string.Concat(s.AsSpan(0, space), "T", s.AsSpan(space + 1));
        var t = Time.Parse(ZonePattern().IsMatch(s) ? s : $"{s}+08:00");
        return double.IsFinite(t) ? Iso(t) : null;
    }

    /// <summary>応答を読む。形式が違えば例外 (その回を捨てる)</summary>
    public static List<Incoming> Parse(string text)
    {
        var doc = ParseJson(text);
        var success = Get(doc, "success");
        if (!(Str(success) == "true" || success is { ValueKind: JsonValueKind.True }))
            throw new FormatException("CWA の応答が success ではありません");
        if (Get(Get(doc, "records"), "Earthquake") is not { ValueKind: JsonValueKind.Array } list)
            throw new FormatException("records.Earthquake がありません");
        var items = new List<Incoming>();
        foreach (var e in list.EnumerateArray())
        {
            var info = Get(e, "EarthquakeInfo");
            var epi = Get(info, "Epicenter");
            var mag = Get(info, "EarthquakeMagnitude");
            var no = NumOrText(Get(e, "EarthquakeNo"));
            var time = ToIso(StrTrim(Get(info, "OriginTime")));
            var lat = NumOrText(Get(epi, "EpicenterLatitude"));
            var lon = NumOrText(Get(epi, "EpicenterLongitude"));
            if (no is null || time is null || lat is null || lon is null) continue;
            var m = NumOrText(Get(mag, "MagnitudeValue"));
            var web = StrTrim(Get(e, "Web"));
            var report = new ForeignReport
            {
                Source = "cwa",
                SourceId = NumberText(no.Value),
                Url = web is not null && Link(web) ? web : null,
                OriginTime = time,
                Lat = lat.Value,
                Lon = lon.Value,
                DepthKm = NumOrText(Get(info, "FocalDepth")),
                Magnitude = m,
                MagType = StrTrim(Get(mag, "MagnitudeType")),
                Place = StrTrim(Get(epi, "Location")) ?? "台湾付近",
            };
            items.Add(new Incoming
            {
                Source = "cwa",
                Key = $"{NumberText(no.Value)}@{time}:{(m is { } x ? NumberText(x) : "")}:{NumberText(lat.Value)}:{NumberText(lon.Value)}",
                Code = "E-A0015-001",
                Body = Stringify(e),
                Items = [new ForeignItem(report)],
            });
        }
        return items;
    }

    /// <summary>URLSearchParams の書き方 (application/x-www-form-urlencoded)</summary>
    static string FormEncode(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '*' or '-' or '.' or '_') sb.Append(c);
            else if (c == ' ') sb.Append('+');
            else sb.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>授権碼があれば CWA の情報源を作る。無ければ null (受信の状態には off で並べる)</summary>
    public static PollSource? Source(ISourceContext ctx, HttpClient http, string? key, Func<PollOptions, PollOptions>? with = null)
    {
        if (key is null || Trim(key) == "") return null;
        // 授権碼は仕様のとおり query の Authorization で渡す。PollSource はログと状態の欄で伏せる (Redact)
        var o = new PollOptions
        {
            Id = "cwa",
            Url = $"{Url}?Authorization={FormEncode(Trim(key))}&format=JSON&limit=10",
            IntervalMs = 120_000,
            MinIntervalMs = 60_000,
            Headers = new Dictionary<string, string> { ["accept"] = "application/json" },
            Parse = (text, _, _) => Task.FromResult(Parse(text)),
            Http = http,
        };
        return new PollSource(ctx, with is null ? o : with(o));
    }
}
