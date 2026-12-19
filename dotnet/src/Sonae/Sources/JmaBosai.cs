using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;
using static Sonae.Sources.ForeignJs;

namespace Sonae.Sources;

/// <summary>
/// 気象庁ホームページ (bosai) の国際津波関連情報 (北西太平洋津波情報センターの電報 WEPA40、jma-bosai.ts)。
/// 一覧 (1 か月分) を 60 秒ごとに取り、新しい電報があれば本文 (英文) を 1 回だけ取る。取れなかった電報は 30 分は取り直さない。
/// 公式の API ではない (ホームページの表示用で、予告なく変わる)。形式が変わったらその回を捨てて状態にエラーを出すだけにする。
/// 各国の機関に向けた情報で、日本の沿岸の津波予報ではない。お知らせの一覧にだけ出し、知らせない。
/// 利用条件は気象庁ホームページの利用規約 (公共データ利用規約 第 1.0 版)。出典は「気象庁ホームページ」
/// </summary>
public static partial class BosaiTsunami
{
    const string Base = "https://www.jma.go.jp/bosai/pacifictsunami";
    public const string List = Base + "/data/list.json";
    public static string TextUrl(string fname) => $"{Base}/data/wepa40/{fname}";

    /// <summary>一度に取得する本文の数の上限 (起動したときに 1 か月分をまとめて取得しない)</summary>
    const int MaxTexts = 5;
    /// <summary>取れなかった電報を取り直さない時間</summary>
    const long RetryAfterMs = 30 * 60_000;
    /// <summary>本文の長さの上限 (これより長い所は捨てる)</summary>
    const int MaxText = 20_000;

    public sealed record ListItem(string Time, string Fname, string? Lat = null, string? Lon = null, double? Depth = null, double? Mag = null);

    [GeneratedRegex(@"^([0-9]{14})_[0-9]+_WEPA40_RJTD\.txt\z")]
    private static partial Regex FnamePattern();

    [GeneratedRegex(@"\r\n?")]
    private static partial Regex CrPattern();

    [GeneratedRegex(@"\nEVALUATION\n" + Space + @"*([^\n\r\u2028\u2029]+)")]
    private static partial Regex EvaluationPattern();

    /// <summary>ICU の並び (Bun の localeCompare) に寄せる: ファイル名の字のうち _ は数字より前</summary>
    static int CompareFname(string a, string b)
    {
        static int Key(char c) => c == '_' ? -1 : c;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
            if (Key(a[i]) != Key(b[i])) return Key(a[i]) - Key(b[i]);
        return a.Length - b.Length;
    }

    /// <summary>一覧を読む。形式が違えば例外 (その回を捨てる)。新しい順に並べる</summary>
    public static List<ListItem> ParseList(string text)
    {
        var list = ParseJson(text);
        if (list.ValueKind != JsonValueKind.Array) throw new FormatException("一覧が配列ではありません");
        var items = new List<ListItem>();
        foreach (var v in list.EnumerateArray())
        {
            var fname = Str(Get(v, "fname")) ?? "";
            var time = Str(Get(v, "time")) ?? "";
            if (!FnamePattern().IsMatch(fname) || !double.IsFinite(Time.Parse(time))) continue;
            var epi = Get(v, "epicenter");
            items.Add(new ListItem(time, fname, Str(Get(epi, "lat")), Str(Get(epi, "lon")), Num(Get(v, "depth")), Num(Get(v, "mag"))));
        }
        // 新しい順 (並びの同じものは元の順のまま)
        return [.. items.Select((x, i) => (x, i)).Order(Comparer<(ListItem x, int i)>.Create((p, q) =>
        {
            var c = CompareFname(q.x.Fname, p.x.Fname);
            return c != 0 ? c : p.i - q.i;
        })).Select(p => p.x)];
    }

    /// <summary>電報のファイル名の時刻 (<c>20261025022014</c> は UTC)</summary>
    static string? IssuedAt(string fname)
    {
        var m = FnamePattern().Match(fname);
        if (!m.Success) return null;
        var d = m.Groups[1].Value;
        var t = Time.Parse($"{d[..4]}-{d[4..6]}-{d[6..8]}T{d[8..10]}:{d[10..12]}:{d[12..14]}Z");
        return double.IsFinite(t) ? Iso(t) : null;
    }

    /// <summary>緯度・経度の書き方 (<c>+28.0</c>・<c>-13.8</c>) を「北緯 28.0」などに</summary>
    static string Coord(string? v, string minus, string plus) =>
        v is null ? "" : $"{(v.StartsWith('-') ? minus : plus)} {(v.Length > 0 && v[0] is '+' or '-' ? v[1..] : v)}";

    /// <summary>1 つの電報を、お知らせにする</summary>
    public static Advisory ToAdvisory(ListItem item, string body)
    {
        var t = CrPattern().Replace(body, "\n");
        var text = Trim(t.Length > MaxText ? t[..MaxText] : t);
        var first = Trim(text.Split('\n')[0]);
        // 評価の段落 (「THERE IS NO POSSIBILITY OF A TSUNAMI」など) の 1 行目
        var ev = EvaluationPattern().Match(text);
        var evaluation = ev.Success ? Trim(ev.Groups[1].Value) : null;
        var position = string.Join(" ", new[] { Coord(item.Lat, "南緯", "北緯"), Coord(item.Lon, "西経", "東経") }.Where(s => s != ""));
        var facts = new[]
        {
            item.Mag is { } mag ? $"M{ToFixed(mag, 1)}" : "",
            item.Depth is { } depth ? $"深さ {NumberText(Round(depth))} km" : "",
            position,
        }.Where(s => s != "");
        var id = item.Fname.EndsWith(".txt", StringComparison.Ordinal) ? item.Fname[..^4] : item.Fname;
        return new Advisory
        {
            Id = $"WEPA40-{id}",
            Code = "WEPA40",
            Source = "jma-bosai",
            EventId = id,
            Title = "国際津波関連情報 (北西太平洋)",
            SerialName = first == "" ? null : first,
            Status = "normal",
            InfoType = "発表",
            ReportedAt = IssuedAt(item.Fname) ?? Iso(Time.Parse(item.Time)),
            Headline = string.Join("。", new[] { string.Join("・", facts), evaluation }.Where(s => !string.IsNullOrEmpty(s))),
            Text = text,
            Url = TextUrl(item.Fname),
            UpdatedAt = "",
            Cancelled = false,
        };
    }

    public static PollSource Source(ISourceContext ctx, HttpClient http, Func<PollOptions, PollOptions>? with = null)
    {
        var failed = new Dictionary<string, long>();
        PollOptions? o = null;
        async Task<List<Incoming>> Parse(string text, string _, IPollTools tools)
        {
            var list = ParseList(text);
            var now = Time.NowMs(o!.Time);
            // 取り直さない控えは 30 分で捨てる (増え続けない)
            foreach (var (f, t) in failed.ToList())
                if (now - t > RetryAfterMs) failed.Remove(f);
            var unseen = list.Where(i => !ctx.Seen("jma-bosai", i.Fname)).ToList();
            var todo = unseen.Where(i => !failed.ContainsKey(i.Fname)).Take(MaxTexts).ToList();
            // 取り残し (上限で次に回したもの・取れなかったもの) があれば、次の回も一覧を読み直す
            if (unseen.Count > todo.Count) tools.LeftLater();
            var items = new List<Incoming>();
            // 古い順に渡す (一覧の並びと同じ向きに保存する)
            todo.Reverse();
            foreach (var item in todo)
            {
                string body;
                try
                {
                    body = await tools.FetchText(TextUrl(item.Fname));
                }
                catch (Exception err) when (!tools.Stop.IsCancellationRequested)
                {
                    failed[item.Fname] = now;
                    tools.LeftLater();
                    (o.Log ?? Console.WriteLine)($"[jma-bosai] {item.Fname} を取れませんでした: {Fetching.Describe(err)}");
                    continue;
                }
                items.Add(new Incoming
                {
                    Source = "jma-bosai",
                    Key = item.Fname,
                    Code = "WEPA40",
                    Body = body,
                    Items = [new AdvisoryItem(ToAdvisory(item, body))],
                });
            }
            return items;
        }
        o = new PollOptions
        {
            Id = "jma-bosai",
            Url = List,
            IntervalMs = 60_000,
            MinIntervalMs = 60_000,
            Parse = Parse,
            Http = http,
        };
        if (with is not null) o = with(o);
        return new PollSource(ctx, o);
    }
}
