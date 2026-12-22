using System.Text;
using System.Text.RegularExpressions;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

/// <summary>
/// 読み上げの原稿 (docs/design.md の 2.4)。通知から、読み上げる文を区切りごとの並びにする。
/// 画面も src/lib/readout.ts で同じ原稿を作るので、そろえておく。副作用の無い関数だけを置く。
/// 緊急地震速報の予測震度・到達予測時刻は読まない。気象庁の文 (見出し・津波の付加文) は言い換えずに読む。
/// 読み上げるだけの字なので、半角の数字と日本語の間に空白を入れない
/// </summary>
public static partial class Readout
{
    /// <summary>冒頭の決まった文。起動したときに合成しておく</summary>
    public static class Openings
    {
        public const string EewWarning = "緊急地震速報です。強い揺れに警戒してください。";
        public const string EewForecast = "緊急地震速報、予報です。";
        public const string QuakeScale = "震度速報です。";
        public const string QuakeInfo = "地震情報です。";
        public const string TsunamiMajor = "大津波警報が発表されました。";
        public const string TsunamiWarning = "津波警報が発表されました。";
        public const string TsunamiWatch = "津波注意報が発表されました。";
        public const string Nankai = "南海トラフ地震に関連する情報です。";
        public const string Aftershock = "北海道・三陸沖後発地震注意情報です。";
        public const string Eruption = "噴火速報です。";
        public const string Volcano = "火山の情報です。";
        public const string WeatherSpecial = "気象の特別警報です。";
        public const string WeatherDanger = "気象の危険警報です。";
        public const string WeatherWarning = "気象の警報です。";
        public const string WeatherAdvisory = "気象の注意報です。";
        public const string RecordRain = "記録的短時間大雨情報です。";
        public const string Tornado = "竜巻注意情報です。";
        public const string Bosai = "気象防災速報です。";

        /// <summary>readout.ts の OPENINGS と同じ並び</summary>
        public static readonly string[] All =
        [
            EewWarning, EewForecast, QuakeScale, QuakeInfo, TsunamiMajor, TsunamiWarning, TsunamiWatch, Nankai, Aftershock,
            Eruption, Volcano, WeatherSpecial, WeatherDanger, WeatherWarning, WeatherAdvisory, RecordRain, Tornado, Bosai,
        ];
    }

    /// <summary>現在地の気象の通知で、地域の文の前に読む文</summary>
    public const string Here = "現在地の情報です。";

    /// <summary>「試しに鳴らす」で読む文</summary>
    public const string Sample = "そなえの読み上げです。この声で地震や津波の情報をお知らせします。";

    /// <summary>画面への配信 (SSE) が切れた・戻ったときに読む文</summary>
    public const string ConnectionDown = "そなえの受信が切れました。再接続しています。";
    public const string ConnectionBack = "そなえの受信が戻りました。";

    /// <summary>合成しておく文 (冒頭の文と試しの文と、受信が切れた・戻ったときの文)</summary>
    public static readonly IReadOnlyList<string> FixedTexts = [.. Openings.All, Here, Sample, ConnectionDown, ConnectionBack];
    static readonly HashSet<string> Fixed = [.. FixedTexts];

    public static bool IsFixed(string text) => Fixed.Contains(text);

    /// <summary>地域を並べて読む数の上限。超えたら「など」で数を言う</summary>
    const int ListMax = 10;

    [GeneratedRegex("、+")]
    private static partial Regex Commas();

    [GeneratedRegex(@"、(。|\z)")]
    private static partial Regex CommaBeforeEnd();

    [GeneratedRegex(ForeignJs.Space + "+")]
    private static partial Regex Spaces();

    [GeneratedRegex("[^。]+。?")]
    private static partial Regex Sentence();

    /// <summary>全角の数字・英字を半角に、読ませない記号を外す</summary>
    public static string Clean(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is (>= '０' and <= '９') or (>= 'Ａ' and <= 'Ｚ') or (>= 'ａ' and <= 'ｚ') or '．') b.Append((char)(c - 0xfee0));
            else if (c is '＜' or '＞' or '<' or '>' or '「' or '」' or '『' or '』') continue;
            else if (c is '（' or '(' or '）' or ')') b.Append('、');
            else b.Append(c);
        }
        var t = Commas().Replace(b.ToString(), "、");
        t = CommaBeforeEnd().Replace(t, "$1");
        t = Spaces().Replace(t, "");
        return ForeignJs.Trim(t);
    }

    /// <summary>文ごとに区切る (句点で終わらない終わりの文も 1 つに)</summary>
    public static List<string> Sentences(string s) =>
        [.. Sentence().Matches(s).Select(m => ForeignJs.Trim(m.Value)).Where(x => x.Length > 0)];

    /// <summary>地域の名前を「、」で並べる。多ければ先の幾つかと「など、N の地域」</summary>
    public static string ListOf(IEnumerable<string> names, string unit = "地域")
    {
        var uniq = names.Select(Clean).Distinct().ToList();
        if (uniq.Count <= ListMax) return string.Join("、", uniq);
        return $"{string.Join("、", uniq.Take(ListMax))}など、{uniq.Count}の{unit}";
    }

    /// <summary>「8時43分」(日本時間)</summary>
    static string? ClockText(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return null;
        var ms = Time.Parse(iso);
        if (!double.IsFinite(ms)) return null;
        var t = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Floor(ms)).ToOffset(Time.Jst);
        return $"{t.Hour}時{t.Minute}分";
    }

    /// <summary>震度の読み方 (「震度5弱」)。未入電は別に言うので、ここでは 5 弱以上</summary>
    static string IntensityWords(string i) => $"震度{(i == Intensity.Unreceived ? "5弱以上" : Intensity.Label(i))}";

    static string? MagnitudeWords(MaybeNull? magnitude, string? text)
    {
        if (magnitude?.Value is { } m) return $"マグニチュード{ForeignJs.ToFixed(m, 1)}";
        return string.IsNullOrEmpty(text) ? null : Clean(text).Replace("M", "マグニチュード", StringComparison.Ordinal);
    }

    static string? PlaceOf(Hypocenter? h) => string.IsNullOrEmpty(h?.Name) ? null : Clean(h.Name);

    static List<string> EewParts(Eew e)
    {
        var place = PlaceOf(e.Hypocenter);
        if (e.Kind == "warning")
        {
            // 決まった文を 2 度読む (テレビ・ラジオの伝え方と同じ)。その間に地域の文を合成する
            var w = new List<string> { Openings.EewWarning, Openings.EewWarning };
            if (e.WarnAreas.Count > 0) w.Add($"強い揺れに警戒が必要な地域は、{ListOf(e.WarnAreas)}です。");
            if (place is not null) w.Add($"震源は{place}です。");
            return w;
        }
        var o = new List<string> { Openings.EewForecast };
        var m = e.Magnitude is { } mag ? $"マグニチュード{ForeignJs.ToFixed(mag, 1)}" : null;
        if (place is not null) o.Add($"震源は{place}{(m is not null ? $"、規模は{m}" : "")}と推定されています。");
        else if (m is not null) o.Add($"規模は{m}と推定されています。");
        if (e.Assumed) o.Add("震源は仮のものです。");
        return o;
    }

    /// <summary>震度の高いほうから 2 つの段ごとに「震度Xを観測したのは、…です。」</summary>
    static List<string> IntensityLines(List<AreaIntensity> areas)
    {
        var byInt = new List<(string Int, List<string> Names)>();
        foreach (var a in areas)
        {
            var at = byInt.FindIndex(x => x.Int == a.Int);
            if (at < 0) byInt.Add((a.Int, [a.Name]));
            else byInt[at].Names.Add(a.Name);
        }
        var ordered = Merge.StableSort(byInt, (a, b) =>
        {
            var d = Intensity.Rank(b.Int) - Intensity.Rank(a.Int);
            return d != 0 ? d : a.Int == Intensity.Unreceived ? 1 : -1;
        });
        var out_ = new List<string>();
        foreach (var (i, list) in ordered.Take(2))
        {
            var names = ListOf(list);
            out_.Add(i == Intensity.Unreceived
                ? $"震度5弱以上とみられ、まだ震度が入っていない地域は、{names}です。"
                : $"{IntensityWords(i)}を観測したのは、{names}です。");
        }
        return out_;
    }

    static List<string> QuakeParts(Quake q)
    {
        var latest = q.Reports.Count > 0 ? q.Reports[^1] : null;
        var when = ClockText(q.OriginTime ?? latest?.TargetTime);
        var whenText = when is not null ? $"{when}ごろ、" : "";
        var place = PlaceOf(q.Hypocenter);
        var o = new List<string>();
        if (place is null)
        {
            // 震度速報 (震源がまだ決まっていない)
            o.Add(Openings.QuakeScale);
            var max = !string.IsNullOrEmpty(q.MaxInt) ? $"最大{IntensityWords(q.MaxInt)}を観測する" : "";
            o.Add($"{whenText}{max}地震がありました。");
        }
        else
        {
            o.Add(Openings.QuakeInfo);
            o.Add($"{whenText}{place}を震源とする地震がありました。");
            var depth = q.Hypocenter?.DepthKm;
            string? depthText = depth is null ? null : depth == 0 ? "ごく浅く" : $"約{JsNumber.Text(depth.Value)}キロメートル";
            var m = MagnitudeWords(q.Magnitude, q.MagnitudeText);
            if (depthText is not null && m is not null)
            {
                var at = m.IndexOf("マグニチュード", StringComparison.Ordinal);
                var bare = at < 0 ? m : m.Remove(at, "マグニチュード".Length);
                o.Add($"震源の深さは{depthText}、地震の規模を示すマグニチュードは{bare}と推定されています。");
            }
            else if (m is not null) o.Add($"地震の規模は{m}と推定されています。");
            if (!string.IsNullOrEmpty(q.MaxInt)) o.Add($"最大{IntensityWords(q.MaxInt)}を観測しました。");
        }
        o.AddRange(IntensityLines(q.Areas));
        // 津波の有無は気象庁の文のまま (「この地震による津波の心配はありません。」など)
        foreach (var c in q.Comments)
            if (c.Contains("津波", StringComparison.Ordinal)) o.AddRange(Sentences(Clean(c)));
        return o;
    }

    static readonly Dictionary<string, string> TsunamiOpening = new()
    {
        ["major"] = Openings.TsunamiMajor,
        ["warning"] = Openings.TsunamiWarning,
        ["watch"] = Openings.TsunamiWatch,
    };

    static readonly Dictionary<string, string> TsunamiWords = new()
    {
        ["major"] = "大津波警報",
        ["warning"] = "津波警報",
        ["watch"] = "津波注意報",
    };

    static List<string> TsunamiParts(Tsunami t, string top)
    {
        var o = new List<string>();
        if (TsunamiOpening.TryGetValue(top, out var opening)) o.Add(opening);
        List<string> Names(string g) => [.. t.Areas.Where(a => a.Grade == g).Select(a => a.Name)];
        // 大津波警報と津波警報の地域を先に、全部読む (逃げる人に要るので「など」で縮めない)
        foreach (var g in new[] { "major", "warning" })
        {
            var list = Names(g).Select(Clean).Distinct().ToList();
            if (list.Count > 0) o.Add($"{TsunamiWords[g]}が出ている地域は、{string.Join("、", list)}です。");
        }
        if (!string.IsNullOrEmpty(t.Headline)) o.AddRange(Sentences(Clean(t.Headline)));
        var watch = Names("watch");
        if (watch.Count > 0) o.Add($"津波注意報が出ている地域は、{ListOf(watch)}です。");
        return o;
    }

    static List<string> VolcanoParts(Volcano v)
    {
        var names = string.Join("、", v.Volcanoes.Select(a => Clean(a.Name)));
        var headline = Sentences(Clean(v.Headline));
        if (v.Code == "VFVO56")
            return [Openings.Eruption, .. headline.Count > 0 ? headline : [$"{names}で噴火が発生しました。"]];
        return [Openings.Volcano, $"{Clean(v.Title)}が発表されました。", .. headline];
    }

    static readonly Dictionary<long, string> WarningOpening = new()
    {
        [4] = Openings.WeatherDanger,
        [3] = Openings.WeatherWarning,
        [2] = Openings.WeatherAdvisory,
    };

    /// <summary>format.ts の kindText (「レベル３大雨警報」の全角の数字を半角に)</summary>
    static string KindText(string name) => string.Concat(name.Select(c => c is >= '０' and <= '９' ? (char)(c - 0xfee0) : c));

    /// <summary>種類の名前の読む形</summary>
    internal static string KindWords(string name) => Clean(KindText(name));

    /// <summary>出ている種類の名前 (段の高い順。「レベル4土砂災害危険警報」)</summary>
    static IEnumerable<string> KindNames(WarningArea a, long min = 1) =>
        Merge.StableSort(a.Kinds.Where(k => k.Level >= min), (x, y) => y.Level - x.Level).Select(k => KindWords(k.Name));

    /// <summary>府県予報区ごとに言う段。どこかの特別警報と、「全国」の危険警報。無ければ 0</summary>
    static long WideLevel(Notice n) => n.Special == true ? n.Level : n.Level >= 5 ? 5 : 0;

    /// <summary>同じ字で読みが違う町村 (南牧村は群馬県が「なんもくむら」、長野県が「みなみまきむら」)。readout.ts の SAME_NAMES と同じ</summary>
    internal static readonly HashSet<string> SameNames = ["南牧村", "明和町", "朝日町", "池田町", "川西町", "広川町", "松前町"];

    /// <summary>市町村等の名前。同じ字で読みが違うものは、読み分けられるよう府県予報区の名前を付ける (「群馬県南牧村」)</summary>
    static string CityName(string name, WeatherWarning w) => SameNames.Contains(name) ? w.Office.Name + name : name;

    /// <summary>
    /// 気象警報・注意報。住んでいる地域の段か、どこかの特別警報・危険警報。種類の名前と見出しは電文のまま読む。
    /// 地域は電文の市町村等の名前で読む (サーバーが前もって合成できるように)
    /// </summary>
    static List<string> WarningParts(Notice n, WeatherWarning w)
    {
        var o = new List<string>();
        var wide = WideLevel(n);
        var special = wide >= 4 ? w.Areas.Where(a => Warnings.AreaLevel(a) >= wide).ToList() : [];
        if (special.Count > 0)
        {
            var names = special.SelectMany(a => KindNames(a, wide)).Distinct();
            o.Add(wide >= 5 ? Openings.WeatherSpecial : Openings.WeatherDanger);
            o.Add($"{Clean(w.Office.Name)}に、{string.Join("、", names)}が出ています。");
            o.Add($"対象の市町村は、{ListOf(special.Select(a => CityName(a.Name, w)), "市町村")}です。");
        }
        else
        {
            if (!WarningOpening.TryGetValue(Math.Min(n.Level, 4), out var opening) || n.Area is null) return [];
            o.Add(opening);
        }
        if (n.Area is { } area)
        {
            var kinds = KindNames(area).ToList();
            if (kinds.Count > 0)
            {
                if (n.Here == true) o.Add(Here);
                o.Add($"{Clean(CityName(area.Name, w))}には、{string.Join("、", kinds)}が出ています。");
            }
        }
        o.AddRange(Sentences(Clean(w.Headline)));
        return o;
    }

    /// <summary>記録的短時間大雨情報・竜巻注意情報・府県気象防災速報。決まった文と、気象庁の見出しのまま</summary>
    static List<string> WeatherInfoParts(WeatherInfo i, bool here)
    {
        List<string> headline = [.. here ? [Here] : Array.Empty<string>(), .. Sentences(Clean(i.Headline))];
        if (i.Kind == "rain") return [Openings.RecordRain, .. headline];
        if (Warnings.IsNotifiedBosai(i)) return [Openings.Bosai, .. headline];
        if (i.Kind == "tornado")
        {
            var until = ClockText(i.ValidUntil);
            // 有効期限は電文の値 (見出しに無ければ足す)
            List<string> tail = until is not null && !headline.Any(s => s.Contains("有効", StringComparison.Ordinal)) ? [$"この情報は{until}まで有効です。"] : [];
            return [Openings.Tornado, .. headline, .. tail];
        }
        return [];
    }

    /// <summary>
    /// 読み上げに使うかもしれない文の全部。気象警報・注意報は住んでいる地域で文が変わるので、電文に出てくる市町村等ごとに作る。
    /// サーバーは、端末がリクエストした文がこの中にあるときだけ合成する
    /// </summary>
    public static List<string> Candidates(Notice n)
    {
        if (n.Event.Data is not WeatherWarning w) return Of(n);
        var seen = new HashSet<string>();
        var o = new List<string>();
        void Add(Notice m)
        {
            foreach (var p in Of(m))
                if (seen.Add(p)) o.Add(p);
        }
        // 府県予報区ごとに言う段 (特別警報と「全国」の危険警報) は、出ているいちばん高い段で言う
        var top = Warnings.Top(w);
        var wide = top >= 4 ? top : 0;
        if (wide > 0) Add(n with { Special = true, Level = wide });
        foreach (var area in w.Areas)
        {
            Add(n with { Special = false, Level = Warnings.AreaLevel(area), Area = area });
            if (wide > 0) Add(n with { Special = true, Level = wide, Area = area });
        }
        return o;
    }

    /// <summary>
    /// 通知から読み上げの原稿を作る。区切りごとの文の並びで、決まった文はそのまま、変わる文は 1 文ずつ。取消・解除は読まない。
    /// 知らない種類は、通知の見出しと本文を読む
    /// </summary>
    public static List<string> Of(Notice n)
    {
        if (n.Closing) return [];
        List<string> parts;
        switch (n.Event.Data)
        {
            case Eew e:
                parts = EewParts(e);
                break;
            case Quake q:
                parts = QuakeParts(q);
                break;
            case Tsunami t:
                var top = new[] { "major", "warning", "watch" }.FirstOrDefault(g => t.Areas.Any(a => a.Grade == g));
                parts = top is null ? [] : TsunamiParts(t, top);
                break;
            case Advisory a:
                var serial = !string.IsNullOrEmpty(a.SerialName) ? $"、{Clean(a.SerialName)}" : "";
                parts = [a.Code == "VYSE60" ? Openings.Aftershock : Openings.Nankai, $"{Clean(a.Title)}{serial}が発表されました。", .. Sentences(Clean(a.Headline))];
                break;
            case Volcano v:
                parts = VolcanoParts(v);
                break;
            case WeatherWarning w:
                parts = WarningParts(n, w);
                break;
            case WeatherInfo i:
                parts = WeatherInfoParts(i, n.Here == true);
                break;
            default:
                parts = [Clean(n.Title), .. Sentences(Clean(n.Body))];
                break;
        }
        return [.. parts.SelectMany(p => IsFixed(p) ? [p] : Sentences(p)).Where(p => p.Length > 0)];
    }
}
