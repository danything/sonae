using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

public sealed record BosaiOptions
{
    /// <summary>主の源 (気象庁 XML のフィード) のいまの状態</summary>
    public required Func<SourceStatus> Primary { get; init; }
    public required HttpClient Http { get; init; }
    public Func<double, CancellationToken, Task>? Sleep { get; init; }
    public Action<string>? Log { get; init; }
    public TimeProvider? Time { get; init; }
}

/// <summary>
/// 気象庁ホームページ (bosai) の津波と火山の JSON (jma-bosai-eqvol.ts)。気象庁防災情報 XML の地震火山のフィード (jma) が取れない間だけ
/// 取得する予備 (docs/design.md の 2.1 の「予備の源」・2.2)。
/// - ふだんは取得しない (状態は standby)。主のフィードが 3 分より長く取れないときだけ、60 秒ごとに取る
/// - 津波: 一覧 tsunami/data/list.json を条件付きで取り、新しい VTSE41・VTSE51・VTSE52 の本文を 1 回だけ取る。
///   本文は電文を JSON にした形なので、XML に戻して気象庁 XML と同じ読み方で読む。JSON で抜けた津波の高さの description は作り直す
/// - 火山: 噴火警報・予報のいまの一覧 volcano/data/warning.json と噴火速報の一覧 volcano/data/eruption.json を条件付きで取り、
///   新しい報の本文を 1 回だけ取る。VFVO50・VFVO56 の XML に組み直して同じ読み方で読む。噴火速報の一覧の中身の形は確かめられていない
/// - 主のフィードが最後に取れた時刻 (の 10 分前) より前の報は採らない
/// - 公式の API ではない。形が変わって読めなくなったら、その報の原文を残して状態にエラーを出すだけにする
/// - 受けた報の source は、津波が jma-bosai-eqvol、火山が jma-bosai
/// 利用条件は気象庁ホームページの利用規約 (公共データ利用規約 第 1.0 版)。出典は「気象庁ホームページ」
/// </summary>
public static partial class BosaiEqvol
{
    const string Base = "https://www.jma.go.jp/bosai";
    public const string TsunamiList = Base + "/tsunami/data/list.json";
    public static string TsunamiUrl(string name) => $"{Base}/tsunami/data/{name}";
    public const string VolcanoWarning = Base + "/volcano/data/warning.json";
    public static string VolcanoWarningUrl(string id) => $"{Base}/volcano/data/warning/{id}.json";
    public const string VolcanoEruption = Base + "/volcano/data/eruption.json";
    static string VolcanoEruptionUrl(string id) => $"{Base}/volcano/data/eruption/{id}.json";

    /// <summary>本文が 404・410 だったとき、諦めるまでに取得する回数 (一覧が先に出て本文が遅れることがある)</summary>
    const int BodyMissLimit = 5;
    /// <summary>捨てた一覧の項目の訳を置く鍵 (報の鍵とぶつからない)</summary>
    const string Dropped = "#dropped";
    /// <summary>一回に取る本文の数の上限 (一覧ごと)</summary>
    const int MaxBodies = 10;
    const string StandbyReason = "気象庁 XML (地震火山) が取れない間だけ取ります";

    /// <summary>文字か数 (数は String(n))</summary>
    static string? Str(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => JsJson.StringOf(v),
        JsonValueKind.Number => JsJson.NumberText(JsJson.Number(v)),
        _ => null,
    };

    static string Esc(string s) => JmaXml.EscapeXml(s);

    /// <summary>要素の名前に使ってよい字か (JSON のキーをそのまま要素にするので、ほかの字は捨てる)</summary>
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.-]*\z")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^en[A-Z]")]
    private static partial Regex EnglishPattern();

    [GeneratedRegex(@"^([<>]?)([0-9]+(?:\.[0-9]+)?)\z")]
    private static partial Regex HeightPattern();

    /// <summary>電文が数でなく言葉で書く津波の高さ</summary>
    static readonly HashSet<string> HeightWords = ["巨大", "高い"];

    static string Full(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(c == '.' ? '．' : c is >= '0' and <= '9' ? (char)(c + 0xfee0) : c);
        return sb.ToString();
    }

    /// <summary>
    /// 津波の高さの値 (「&lt;0.2」「&gt;10」「1」「巨大」) から、電文の description (「０．２ｍ未満」「１０ｍ超」「１ｍ」「巨大」) を作り直す。
    /// 数でも言葉の高さでもない値は空を返す (読み方は高さの条件に落ちる)
    /// </summary>
    public static string TsunamiHeightText(string v)
    {
        var t = JsJson.Trim(v);
        var m = HeightPattern().Match(t);
        if (!m.Success) return HeightWords.Contains(t) ? t : "";
        var n = $"{Full(m.Groups[2].Value)}ｍ";
        return m.Groups[1].Value == "<" ? $"{n}未満" : m.Groups[1].Value == ">" ? $"{n}超" : n;
    }

    /// <summary>
    /// 電文を JSON にした形 (要素の名前がキー、繰り返しは並び、中身は文字) を XML に戻す。英語の名前 (en…) と null は捨てる。
    /// 津波の高さは名前空間の付いた要素に戻し、description を作り直す
    /// </summary>
    public static string JsonToXml(JsonElement value, string name)
    {
        var sb = new StringBuilder();
        JsonToXml(value, name, sb);
        return sb.ToString();
    }

    static void JsonToXml(JsonElement value, string name, StringBuilder sb)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return;
            case JsonValueKind.Array:
                foreach (var v in value.EnumerateArray()) JsonToXml(v, name, sb);
                return;
        }
        if (name == "TsunamiHeight")
        {
            // 形が違う (オブジェクトなど) なら、黙って高さを消さずに読めないとする (原文を残す)
            var t = Str(value) ?? throw new JmaFormatException("津波の高さの形が違います");
            sb.Append($"<jmx_eb:TsunamiHeight description=\"{Esc(TsunamiHeightText(t))}\">{Esc(t.Length > 0 && t[0] is '<' or '>' ? t[1..] : t)}</jmx_eb:TsunamiHeight>");
            return;
        }
        if (value.ValueKind == JsonValueKind.Object)
        {
            sb.Append('<').Append(name).Append('>');
            foreach (var (k, v) in AxisJmx.Entries(value))
                if (NamePattern().IsMatch(k) && !EnglishPattern().IsMatch(k)) JsonToXml(v, k, sb);
            sb.Append("</").Append(name).Append('>');
            return;
        }
        if (Str(value) is { } s) sb.Append('<').Append(name).Append('>').Append(Esc(s)).Append("</").Append(name).Append('>');
    }

    static string Root(string inner) => $"<Report xmlns:jmx_eb=\"http://xml.kishou.go.jp/jmaxml1/elementBasis1/\">{inner}</Report>";

    /// <summary>津波の一覧の 1 項目。Name は本文の名前、Code は VTSE41・VTSE51・VTSE52</summary>
    public sealed record TsunamiEntry(string Name, string Code, string ReportedAt);

    [GeneratedRegex(@"^[0-9]{14}_[0-9]{14}_(VTSE41|VTSE5[12])_[0-9]+\.json\z")]
    private static partial Regex TsunamiName();

    static JsonElement Array(string text, string what)
    {
        var all = ForeignJs.ParseJson(text);
        return all.ValueKind == JsonValueKind.Array ? all : throw new JmaFormatException($"{what}が配列ではありません");
    }

    /// <summary>津波の一覧 (list.json) を古い順に。配列でなければ例外</summary>
    public static List<TsunamiEntry> ParseTsunamiList(string text)
    {
        var items = new List<TsunamiEntry>();
        foreach (var v in Array(text, "津波の一覧").EnumerateArray())
        {
            if (v.ValueKind != JsonValueKind.Object) continue;
            var name = Str(JsJson.Get(v, "json"));
            var m = name is null ? null : TsunamiName().Match(name);
            var reportedAt = Str(JsJson.Get(v, "rdt"));
            if (name is not { Length: > 0 } || m is not { Success: true } || reportedAt is not { Length: > 0 } || !double.IsFinite(Time.Parse(reportedAt))) continue;
            items.Add(new TsunamiEntry(name, m.Groups[1].Value, reportedAt));
        }
        return [.. items.OrderBy(i => Time.Parse(i.ReportedAt))];
    }

    /// <summary>津波の本文を、気象庁 XML と同じ津波の報に (源は jma-bosai-eqvol)。形が違えば例外</summary>
    public static List<Normalized> ParseTsunami(string text, string code)
    {
        var d = ForeignJs.ParseJson(text);
        if (d.ValueKind != JsonValueKind.Object || JsJson.Get(d, "Control").ValueKind != JsonValueKind.Object || JsJson.Get(d, "Head").ValueKind != JsonValueKind.Object)
            throw new JmaFormatException("津波の本文の形が違います");
        var xml = Root(string.Concat(new[] { "Control", "Head", "Body" }.Select(k => JsonToXml(JsJson.Get(d, k), k))));
        return [.. JmaXml.ParseJmaXml(xml, code).Select(n => n is Model.TsunamiItem t ? new Model.TsunamiItem(t.Report with { Source = "jma-bosai-eqvol" }) : n)];
    }

    /// <summary>火山の一覧の 1 項目。EventId は本文の名前に使う識別番号 (噴火警報・予報は火山のコード)</summary>
    public sealed record VolcanoEntry(string EventId, string ReportedAt);

    [GeneratedRegex(@"^[0-9A-Za-z_]{1,40}\z")]
    private static partial Regex EventIdPattern();

    /// <summary>火山の一覧を古い順に読む。配列でなければ例外。識別番号が英数と下線でない項目は捨てる (本文の URL に使うため)</summary>
    public static List<VolcanoEntry> ParseVolcanoList(string text)
    {
        var items = new List<VolcanoEntry>();
        foreach (var v in Array(text, "火山の一覧").EnumerateArray())
        {
            if (v.ValueKind != JsonValueKind.Object) continue;
            var eventId = Str(JsJson.Get(v, "eventId"));
            var reportedAt = Str(JsJson.Get(v, "reportDatetime"));
            if (eventId is not { Length: > 0 } || !EventIdPattern().IsMatch(eventId) || reportedAt is not { Length: > 0 } || !double.IsFinite(Time.Parse(reportedAt))) continue;
            items.Add(new VolcanoEntry(eventId, reportedAt));
        }
        // 古い順に取る (一度に取る数を超えたとき、残りは次の回に)
        return [.. items.OrderBy(i => Time.Parse(i.ReportedAt))];
    }

    /// <summary>
    /// 火山の本文 (噴火警報・予報 warning/&lt;火山&gt;.json・噴火速報 eruption/&lt;識別番号&gt;.json) を、気象庁 XML と同じ火山の報に。
    /// 電文の要素を名前を変えて並べた形なので、VFVO50・VFVO56 の XML に組み直す。電文の見出しは JSON に無いが、
    /// volcanoHeadline と同じ字 (サンプル電文で確かめた) なので、それを置く。形が違えば例外
    /// </summary>
    public static List<Normalized> ParseVolcano(string text, string code)
    {
        var d = ForeignJs.ParseJson(text);
        if (d.ValueKind != JsonValueKind.Object) throw new JmaFormatException("火山の本文の形が違います");
        var reportedAt = Str(JsJson.Get(d, "reportDatetime"));
        if (reportedAt is not { Length: > 0 } || !double.IsFinite(Time.Parse(reportedAt))) throw new JmaFormatException("発表の時刻がありません");
        static string El(string n, string? v) => string.IsNullOrEmpty(v) ? "" : $"<{n}>{Esc(v)}</{n}>";
        string S(JsonElement o, string k) => Str(JsJson.Get(o, k)) ?? "";
        string? N(JsonElement o, string k) => Str(JsJson.Get(o, k));
        IEnumerable<JsonElement> Objects(JsonElement v) => JsJson.Arr(v).Where(x => x.ValueKind == JsonValueKind.Object);
        var infos = new StringBuilder();
        foreach (var info in Objects(JsJson.Get(d, "volcanoInfos")))
        {
            var items = new StringBuilder();
            foreach (var it in Objects(JsJson.Get(info, "items")))
            {
                var areas = string.Concat(Objects(JsJson.Get(it, "areas")).Select(a => $"<Area>{El("Name", N(a, "name"))}{El("Code", N(a, "code"))}</Area>"));
                var eventTime = N(it, "eventDatetime") ?? N(d, "eventDatetime");
                items.Append($"<Item><Kind>{El("Name", N(it, "name"))}{El("Code", N(it, "code"))}{El("Condition", N(it, "condition"))}</Kind>");
                if (!string.IsNullOrEmpty(N(it, "lastCode"))) items.Append($"<LastKind>{El("Code", N(it, "lastCode"))}</LastKind>");
                if (!string.IsNullOrEmpty(eventTime)) items.Append($"<EventTime>{El("EventDateTime", eventTime)}</EventTime>");
                items.Append($"<Areas>{areas}</Areas></Item>");
            }
            infos.Append($"<VolcanoInfo type=\"{Esc(S(info, "type"))}\">{items}</VolcanoInfo>");
        }
        var headline = N(d, "volcanoHeadline");
        var infoType = N(d, "infoType");
        var xml = Root(
            $"<Control>{El("Title", N(d, "controlTitle"))}<Status>通常</Status></Control>" +
            $"<Head>{El("Title", N(d, "headTitle"))}{El("ReportDateTime", reportedAt)}{El("EventID", N(d, "eventId"))}{El("InfoType", string.IsNullOrEmpty(infoType) ? "発表" : infoType)}" +
            $"<Headline>{El("Text", headline)}</Headline></Head>" +
            $"<Body>{infos}<VolcanoInfoContent>{El("VolcanoHeadline", headline)}{El("VolcanoActivity", N(d, "volcanoActivity"))}{El("VolcanoPrevention", N(d, "volcanoPrevention"))}{El("NextAdvisory", N(d, "nextAdvisory"))}{El("Appendix", N(d, "appendix"))}</VolcanoInfoContent></Body>");
        List<Normalized> out_ = [.. JmaXml.ParseJmaXml(xml, code).Select(n => n is Model.VolcanoItem v ? v with { Volcano = v.Volcano with { Source = "jma-bosai" } } : n)];
        if (!out_.Exists(n => n is Model.VolcanoItem v && v.Volcano.Volcanoes.Count > 0)) throw new JmaFormatException("対象の火山を読めませんでした");
        return out_;
    }

    public static ISource Source(ISourceContext ctx, BosaiOptions o) => new EqvolSource(ctx, o);

    sealed class EqvolSource : ISource
    {
        const string SourceId = "jma-bosai-eqvol";
        const string Tag = "[jma-bosai-eqvol]";
        readonly ISourceContext ctx;
        readonly BosaiOptions o;
        readonly StatusTracker status;
        readonly BosaiFetcher http;
        readonly Action<string> log;
        /// <summary>本文が 404・410 のまま諦めた報 (一覧に載っている間は取り直さない)</summary>
        readonly Dictionary<string, HashSet<string>> gone = [];
        /// <summary>本文が 404・410 だった回数 (一覧が先に出て本文がまだ置かれていないことがあるので、すぐには諦めない)</summary>
        readonly Dictionary<string, Dictionary<string, int>> missTries = [];
        /// <summary>読めなかった報と、諦めた報の訳 (一覧に載っている間は、受信の状態に出し続ける)</summary>
        readonly Dictionary<string, OrderedDictionary<string, string>> trouble = [];

        public EqvolSource(ISourceContext ctx, BosaiOptions o)
        {
            this.ctx = ctx;
            this.o = o;
            status = new StatusTracker(SourceId, ctx.OnStatus, new SourceTransport { Kind = "poll", EveryMs = Standby.IntervalMs }, o.Time);
            http = new BosaiFetcher(o.Http);
            log = o.Log ?? Console.WriteLine;
        }

        public string Id => SourceId;

        public SourceStatus Status()
        {
            var s = status.Get();
            return s.State == "standby" ? s with { Reason = StandbyReason } : s;
        }

        public Task RunAsync(CancellationToken stop) => Standby.Run(new StandbyLoop
        {
            Status = status,
            Primary = o.Primary,
            // 津波・噴火警報・噴火速報は別の一覧なので、どれかが取れなくてもほかは取る
            Parts = [("tsunami", Tsunami), ("VFVO56", Volcano("VFVO56")), ("VFVO50", Volcano("VFVO50"))],
            Now = () => Time.NowMs(o.Time),
            Wait = o.Sleep ?? Fetching.Sleep,
            Log = log,
            Tag = Tag,
        }, stop);

        sealed record Drain<T>(
            string ListUrl,
            Func<string, (List<T> Items, int Dropped)> ParseList,
            Func<T, string> KeyOf,
            Func<T, string> ReportedAt,
            Func<T, string> BodyUrl,
            Func<T, string> CodeOf,
            Func<string, T, List<Normalized>> Parse,
            // 本文が一覧の項目より古い (配信の途中で、前の報がまだ置かれている) なら true。取らずに次の回へ回す
            Func<string, T, bool>? Behind = null);

        /// <summary>
        /// 一覧を条件付きで取り、まだ受けていない報の本文を 1 回ずつ取って渡す。取り残しがあれば控えを覚えず、
        /// 次の回に一覧を読み直す。読めない報・取れない報・読めない一覧の項目は、黙って落とさず訳を返す (受信の状態に出す)
        /// </summary>
        async Task<List<string>?> Run<T>(Drain<T> p, CancellationToken stop, double since)
        {
            if (!trouble.TryGetValue(p.ListUrl, out var problems)) trouble[p.ListUrl] = problems = new OrderedDictionary<string, string>();
            var r = await http.Get(p.ListUrl, stop, true);
            if (r is null) return [.. problems.Values];
            var (items, dropped) = p.ParseList(r.Text);
            var listed = items.Select(p.KeyOf).ToHashSet();
            // 一覧に載っていない報は忘れる (載り直したら、また取る)
            var missing = (gone.GetValueOrDefault(p.ListUrl) ?? []).Where(listed.Contains).ToHashSet();
            gone[p.ListUrl] = missing;
            foreach (var k in problems.Keys.ToList())
                if (!listed.Contains(k)) problems.Remove(k);
            // 捨てた項目の数も、一覧が変わるまで出し続ける (次の回が 304 でも消さない)
            if (dropped > 0) problems[Dropped] = $"{p.ListUrl} の {dropped} 項目を読めませんでした";
            if (!missTries.TryGetValue(p.ListUrl, out var tries)) missTries[p.ListUrl] = tries = [];
            foreach (var k in tries.Keys.ToList())
                if (!listed.Contains(k)) tries.Remove(k);
            // 取り直した回数を数え、上限に届いたら true
            bool Tried(string key)
            {
                var n = tries.GetValueOrDefault(key) + 1;
                tries[key] = n;
                return n >= BodyMissLimit;
            }
            var todo = items.Where(i =>
            {
                var k = p.KeyOf(i);
                return Time.Parse(p.ReportedAt(i)) >= since && !missing.Contains(k) && !ctx.Seen(SourceId, k);
            }).ToList();
            var left = todo.Count > MaxBodies;
            foreach (var i in todo.Take(MaxBodies))
            {
                if (stop.IsCancellationRequested) return [];
                var key = p.KeyOf(i);
                string body;
                try
                {
                    var res = await http.Get(p.BodyUrl(i), stop, false);
                    // 本文は条件を付けずに取るので 304 は来ないが、null を除く
                    if (res is null) continue;
                    body = res.Text;
                }
                catch (Exception err)
                {
                    if (stop.IsCancellationRequested) return [];
                    log($"{Tag} {Fetching.Describe(err)}");
                    if (BosaiFetcher.Retryable(err)) left = true;
                    else if (err is BosaiHttpException)
                    {
                        if (Tried(key))
                        {
                            tries.Remove(key);
                            missing.Add(key);
                            problems[key] = $"{key} の本文を取れません ({err.Message})";
                        }
                        else left = true;
                    }
                    continue;
                }
                var stale = false;
                try
                {
                    stale = p.Behind?.Invoke(body, i) ?? false;
                }
                catch (Exception)
                {
                    // 時刻を読めない本文は、下の読み方で読めないとする
                }
                if (stale)
                {
                    // 取り直し続ける (古い本文を新しい報の鍵で受けない)。続くなら、形が違うかもしれないので状態に出す
                    log($"{Tag} {key} の本文がまだ前の報なので、次の回に取り直します");
                    if (Tried(key)) problems[key] = $"{key} の本文が一覧の時刻より古いままです";
                    left = true;
                    continue;
                }
                tries.Remove(key);
                problems.Remove(key);
                Incoming incoming;
                try
                {
                    incoming = new Incoming { Source = SourceId, Key = key, Code = p.CodeOf(i), Body = body, Items = p.Parse(body, i) };
                }
                catch (Exception err)
                {
                    // 読めない本文も原文は残す (読み方を直したら流し直す)。黙って落とさず、受信の状態に出す
                    var why = Fetching.Describe(err);
                    log($"{Tag} {key} を読めませんでした: {why}");
                    problems[key] = $"{key} を読めませんでした (原文を残しました): {why}";
                    incoming = new Incoming { Source = SourceId, Key = key, Code = p.CodeOf(i), Body = body, Items = [], Error = why };
                }
                ctx.Emit(incoming);
                status.Seen(true);
            }
            if (!left) http.Remember(p.ListUrl, r.Validators);
            return [.. problems.Values];
        }

        Task<List<string>?> Tsunami(CancellationToken stop, double since) => Run(new Drain<TsunamiEntry>(
            TsunamiList,
            // 名前の形が違う項目 (ほかの種類の電文) は、もともと取らないものなので数えない
            text => (ParseTsunamiList(text), 0),
            i => $"tsunami:{i.Name}",
            i => i.ReportedAt,
            i => TsunamiUrl(i.Name),
            i => i.Code,
            (text, i) => ParseTsunami(text, i.Code)), stop, since);

        StandbyPart Volcano(string code)
        {
            var (listUrl, bodyUrl) = code == "VFVO50" ? (VolcanoWarning, (Func<string, string>)VolcanoWarningUrl) : (VolcanoEruption, VolcanoEruptionUrl);
            return (stop, since) => Run(new Drain<VolcanoEntry>(
                listUrl,
                // 項目の形が違えば (噴火速報の一覧は形を確かめられていない)、黙って捨てずに数える
                text =>
                {
                    var items = ParseVolcanoList(text);
                    var all = ForeignJs.ParseJson(text);
                    return (items, (all.ValueKind == JsonValueKind.Array ? all.GetArrayLength() : 0) - items.Count);
                },
                // 噴火警報・予報のいまの一覧は火山ごとにいちばん新しい報なので、火山と発表の時刻で 1 つの報になる
                i => $"{code}:{i.EventId}:{i.ReportedAt}",
                i => i.ReportedAt,
                i => bodyUrl(i.EventId),
                _ => code,
                (text, _) => ParseVolcano(text, code),
                // 火山の本文は火山ごとに 1 つで差し替わるので、一覧より古ければ (前の報が残っていれば) 待つ
                (text, i) =>
                {
                    var d = ForeignJs.ParseJson(text);
                    var at = d.ValueKind == JsonValueKind.Object ? Time.Parse(Str(JsJson.Get(d, "reportDatetime")) ?? "") : double.NaN;
                    return double.IsFinite(at) && at < Time.Parse(i.ReportedAt);
                }), stop, since);
        }
    }
}
