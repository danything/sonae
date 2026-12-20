using System.Text.Json;
using System.Text.RegularExpressions;
using Sonae.Model;

namespace Sonae.Sources;

/// <summary>
/// 気象庁ホームページ (bosai) の警報・注意報と府県気象防災速報の JSON (jma-bosai-weather.ts)。気象庁防災情報 XML の気象のフィード
/// (jma-weather) が取れない間だけ取得する予備 (docs/design.md の 2.8 の「予備」)。
/// - ふだんは取得しない (状態は standby)。主のフィードが 3 分より長く取れないときだけ、60 秒ごとに取る
/// - 警報・注意報は全国の一覧 warning/data/r8/map.json を 1 分に 1 回まで、ETag と Last-Modified を付けて取る。
///   中身は R06 の電文と同じ形で、種類の名前は無いので別表 3 の名前 (<see cref="KindNames"/>) を当てる。府県予報区と市町村等の名前は
///   地域の表 common/const/area.json から引く (予備を使い始めたときに 1 回だけ取る)
/// - 府県気象防災速報 (線状降水帯・短時間大雪) は、気象情報の一覧を ETag を付けて取り、新しい速報の本文を 1 回だけ取る
/// - 主のフィードが最後に取れた時刻 (の 10 分前) より前の報は採らない
/// - 公式の API ではない。形が変わって読めなくなったら、その回を捨てて状態にエラーを出すだけにする
/// - 受けた報には source: jma-bosai を付ける。気象庁 XML の同じ報が届いたら、そちらに置き換わる (Store)
/// 利用条件は気象庁ホームページの利用規約 (公共データ利用規約 第 1.0 版)。出典は「気象庁ホームページ」
/// </summary>
public static partial class BosaiWeather
{
    const string Base = "https://www.jma.go.jp/bosai";
    public const string WarningMap = Base + "/warning/data/r8/map.json";
    public const string Area = Base + "/common/const/area.json";
    public const string Information = Base + "/information/data/r8/information.json";
    public static string DenbunUrl(string name) => $"{Base}/information/data/r8/denbun/{name}.json";

    /// <summary>全国の警報・注意報の一覧を取得する最短の間隔。配信元の max-age (60 秒) と同じ</summary>
    public const double MapMinIntervalMs = 60_000;
    /// <summary>一回に取る気象防災速報の本文の数の上限</summary>
    const int MaxDenbun = 10;
    /// <summary>地域の表を取り直す間隔 (表に無いコードが来たとき)</summary>
    const double AreaRefreshMs = 6 * 60 * 60_000;
    const string StandbyReason = "気象庁 XML (気象) が取れない間だけ取ります";

    /// <summary>
    /// 気象警報・注意報 (R06) の種類のコードと名前 (解説資料の別表 3)。電文の Kind/Name と同じ字 (全角の数字)。
    /// サンプル電文の名前と、気象庁ホームページの警報の画面の名前で確かめた (2026-11-28)
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> KindNames = new Dictionary<string, string>
    {
        ["33"] = "レベル５大雨特別警報",
        ["43"] = "レベル４大雨危険警報",
        ["03"] = "レベル３大雨警報",
        ["10"] = "レベル２大雨注意報",
        ["39"] = "レベル５土砂災害特別警報",
        ["49"] = "レベル４土砂災害危険警報",
        ["09"] = "レベル３土砂災害警報",
        ["29"] = "レベル２土砂災害注意報",
        ["38"] = "レベル５高潮特別警報",
        ["48"] = "レベル４高潮危険警報",
        ["08"] = "レベル３高潮警報",
        ["19"] = "レベル２高潮注意報",
        ["35"] = "暴風特別警報",
        ["05"] = "暴風警報",
        ["15"] = "強風注意報",
        ["32"] = "暴風雪特別警報",
        ["02"] = "暴風雪警報",
        ["13"] = "風雪注意報",
        ["37"] = "波浪特別警報",
        ["07"] = "波浪警報",
        ["16"] = "波浪注意報",
        ["36"] = "大雪特別警報",
        ["06"] = "大雪警報",
        ["12"] = "大雪注意報",
        ["14"] = "雷注意報",
        ["17"] = "融雪注意報",
        ["20"] = "濃霧注意報",
        ["21"] = "乾燥注意報",
        ["22"] = "なだれ注意報",
        ["23"] = "低温注意報",
        ["24"] = "霜注意報",
        ["25"] = "着氷注意報",
        ["26"] = "着雪注意報",
    };

    /// <summary>警報・注意報の電文の種別と現象の名前 (model.ts の WARNING_PHENOMENON)</summary>
    static readonly Dictionary<string, string> Phenomenon = new()
    {
        ["VPWW55"] = "大雨",
        ["VPWW56"] = "土砂災害",
        ["VPWW57"] = "高潮",
        ["VPWW58"] = "暴風",
        ["VPWW59"] = "波浪",
        ["VPWW60"] = "大雪",
        ["VPWW61"] = "その他の注意報",
    };

    /// <summary>地域の表のうち使うところ。Offices は府県予報区の名前、Class10 は一次細分区域の府県予報区、Class20 は市町村等の名前</summary>
    public sealed record Areas(Dictionary<string, string> Offices, Dictionary<string, string> Class10, Dictionary<string, string> Class20);

    /// <summary>空でない文字だけ (TS の str は文字ならそのまま。空は呼ぶ側の if で落ちる)</summary>
    static string? Str(JsonElement v) => JsJson.Text(v);

    static bool IsObject(JsonElement v) => v.ValueKind == JsonValueKind.Object;

    /// <summary>地域の表 (area.json) を読む。形が違えば例外</summary>
    public static Areas ParseAreas(string text)
    {
        var o = ForeignJs.ParseJson(text);
        if (!IsObject(o) || !IsObject(JsJson.Get(o, "offices")) || !IsObject(JsJson.Get(o, "class20s")))
            throw new JmaFormatException("地域の表の形が違います");
        static Dictionary<string, string> Pick(JsonElement v, string key)
        {
            var m = new Dictionary<string, string>();
            if (IsObject(v))
                foreach (var p in v.EnumerateObject())
                {
                    // 同じ名前が 2 回あれば後のもの (JSON.parse と同じ)
                    var s = IsObject(p.Value) ? Str(JsJson.Get(p.Value, key)) : null;
                    if (!string.IsNullOrEmpty(s)) m[p.Name] = s;
                    else m.Remove(p.Name);
                }
            return m;
        }
        return new Areas(Pick(JsJson.Get(o, "offices"), "name"), Pick(JsJson.Get(o, "class10s"), "parent"), Pick(JsJson.Get(o, "class20s"), "name"));
    }

    /// <summary>警報・注意報の 1 つの報 (map.json の 1 項目)。Key は <c>&lt;種別&gt;_&lt;府県予報区&gt;_&lt;発表の時刻 (UTC)&gt;</c>、ControlAt は電文の時刻 (UTC)</summary>
    public sealed record WarningEntry(string Key, string ControlAt, string Body, WeatherWarning Warning);

    /// <summary>
    /// 全国の警報・注意報の一覧 (map.json) を読む。配列でなければ例外 (その回を捨てる)。
    /// 府県予報区・市町村等が地域の表に無い項目と、知らない種類のコードのある項目は採らず Unknown に数える (表を取り直す)
    /// </summary>
    public static (List<WarningEntry> Warnings, int Unknown) ParseWarnings(string text, Areas areas)
    {
        var all = ForeignJs.ParseJson(text);
        if (all.ValueKind != JsonValueKind.Array) throw new JmaFormatException("警報・注意報の一覧が配列ではありません");
        var warnings = new List<WarningEntry>();
        var unknown = 0;
        foreach (var v in all.EnumerateArray())
        {
            var w = JsJson.Get(v, "warning");
            if (!IsObject(v) || !IsObject(w)) continue;
            var code = Str(JsJson.Get(v, "dataTypeCode"));
            if (string.IsNullOrEmpty(code) || !Warnings.Codes.Contains(code)) continue;
            var reportedAt = Str(JsJson.Get(v, "reportDatetime"));
            var controlAt = Str(JsJson.Get(v, "controlDatetime"));
            if (string.IsNullOrEmpty(reportedAt) || string.IsNullOrEmpty(controlAt) || !double.IsFinite(Time.Parse(reportedAt))) continue;
            var firstClass10 = JsJson.Arr(JsJson.Get(w, "class10Items"))
                .Select(i => IsObject(i) ? Str(JsJson.Get(i, "areaCode")) : null)
                .FirstOrDefault(s => !string.IsNullOrEmpty(s));
            var officeCode = firstClass10 is not null ? areas.Class10.GetValueOrDefault(firstClass10) : null;
            var officeName = officeCode is not null ? areas.Offices.GetValueOrDefault(officeCode) : null;
            if (officeCode is null || officeName is null)
            {
                unknown++;
                continue;
            }
            var active = new List<WarningArea>();
            var released = new List<WarningArea>();
            var readable = true;
            foreach (var item in JsJson.Arr(JsJson.Get(w, "class20Items")))
            {
                if (!IsObject(item)) continue;
                var areaCode = Str(JsJson.Get(item, "areaCode"));
                if (string.IsNullOrEmpty(areaCode)) continue;
                var on = new List<WarningKind>();
                var off = new List<WarningKind>();
                foreach (var k in JsJson.Arr(JsJson.Get(item, "kinds")))
                {
                    var kindCode = IsObject(k) ? Str(JsJson.Get(k, "code")) : null;
                    // 「発表警報・注意報はなし」は種類のコードが無い
                    if (string.IsNullOrEmpty(kindCode)) continue;
                    if (!KindNames.TryGetValue(kindCode, out var name))
                    {
                        readable = false;
                        continue;
                    }
                    var status = Str(JsJson.Get(k, "status")) ?? "";
                    var kind = new WarningKind { Code = kindCode, Name = name, Level = Warnings.Level(kindCode), Status = status };
                    if (status == "解除") off.Add(kind);
                    else if (kind.Level > 0) on.Add(kind);
                }
                if (on.Count == 0 && off.Count == 0) continue;
                if (!areas.Class20.TryGetValue(areaCode, out var areaName))
                {
                    readable = false;
                    continue;
                }
                if (on.Count > 0) active.Add(new WarningArea { Code = areaCode, Name = areaName, Kinds = on });
                if (off.Count > 0) released.Add(new WarningArea { Code = areaCode, Name = areaName, Kinds = off });
            }
            if (!readable)
            {
                unknown++;
                continue;
            }
            warnings.Add(new WarningEntry($"{code}_{officeCode}_{controlAt}", controlAt, JsJson.Stringify(v), new WeatherWarning
            {
                Id = $"{code}-{officeCode}",
                Code = code,
                Office = new CodeName { Code = officeCode, Name = officeName },
                // 気象庁ホームページには訓練・試験の報は載らない
                Status = "normal",
                InfoType = Str(JsJson.Get(v, "infoType")) == "訂正" ? "訂正" : "発表",
                ReportedAt = reportedAt,
                // JSON に電文の表題は無い。表題は画面に出していないので、府県予報区と現象の名前で置く
                Title = $"{officeName}の{Phenomenon[code]}の警報・注意報",
                Headline = Str(JsJson.Get(v, "headlineText")) ?? "",
                Areas = active,
                Released = released,
                Source = "jma-bosai",
                UpdatedAt = "",
            }));
        }
        return (warnings, unknown);
    }

    /// <summary>気象情報の一覧のうち、府県気象防災速報 (VPBS50) の 1 項目。Name は本文の名前、ControlAt は電文の時刻 (UTC)</summary>
    public sealed record InfoEntry(string Name, string ControlAt);

    [GeneratedRegex(@"^[0-9]{14}_[0-9]+_VPBS50_[0-9]{6}\z")]
    private static partial Regex DenbunName();

    /// <summary>気象情報の一覧 (information.json) から、府県気象防災速報を新しい順に。配列でなければ例外</summary>
    public static List<InfoEntry> ParseInformation(string text)
    {
        var all = ForeignJs.ParseJson(text);
        if (all.ValueKind != JsonValueKind.Array) throw new JmaFormatException("気象情報の一覧が配列ではありません");
        var items = new List<InfoEntry>();
        foreach (var v in all.EnumerateArray())
        {
            if (!IsObject(v) || Str(JsJson.Get(v, "header")) != "VPBS50") continue;
            var name = Str(JsJson.Get(v, "jsonName"));
            var controlAt = Str(JsJson.Get(v, "datetime"));
            if (string.IsNullOrEmpty(name) || !DenbunName().IsMatch(name) || string.IsNullOrEmpty(controlAt)) continue;
            if (!double.IsFinite(Time.Parse(controlAt))) continue;
            items.Add(new InfoEntry(name, controlAt));
        }
        return [.. items.OrderByDescending(i => Time.Parse(i.ControlAt))];
    }

    [GeneratedRegex("[^0-9]")]
    private static partial Regex NotDigit();

    /// <summary>
    /// 府県気象防災速報の本文 (denbun/&lt;名前&gt;.json) を、気象庁 XML の VPBS50 と同じ気象の報にする
    /// (JmaWeather.ParseWeatherXml と同じ id・一連の情報の鍵・情報タグ・地域)。
    /// 記録雨だけの速報と、情報タグの無い速報 (取消を除く) は、XML と同じく採らない (null)。形が違えば例外
    /// </summary>
    public static WeatherInfo? ParseDenbun(string text)
    {
        var d = ForeignJs.ParseJson(text);
        if (!IsObject(d)) throw new JmaFormatException("気象防災速報の形が違います");
        var reportedAt = Str(JsJson.Get(d, "reportDatetime"));
        if (string.IsNullOrEmpty(reportedAt) || !double.IsFinite(Time.Parse(reportedAt))) throw new JmaFormatException("発表の時刻がありません");
        const string code = "VPBS50";
        var infoType = JmaXml.InfoTypeOf(Str(JsJson.Get(d, "infoType")));
        var tags = new List<string>();
        var areas = new List<CodeName>();
        var seen = new HashSet<string>();
        foreach (var info in JsJson.Arr(JsJson.Get(d, "headlineInfo")))
        {
            if (!IsObject(info)) continue;
            var kinds = JsJson.Arr(JsJson.Get(info, "kind")).Where(IsObject).ToList();
            if (Str(JsJson.Get(info, "type")) == "情報タグ")
                foreach (var k in kinds)
                    if (Str(JsJson.Get(k, "condition")) is { Length: > 0 } c) tags.Add(c);
            if (kinds.Exists(k => Str(JsJson.Get(k, "condition")) == "なし")) continue;
            foreach (var group in JsJson.Arr(JsJson.Get(info, "areas")))
                foreach (var a in IsObject(group) ? JsJson.Arr(JsJson.Get(group, "area")) : [])
                {
                    var ac = IsObject(a) ? Str(JsJson.Get(a, "code")) : null;
                    var an = IsObject(a) ? Str(JsJson.Get(a, "name")) : null;
                    if (!string.IsNullOrEmpty(ac) && !string.IsNullOrEmpty(an) && seen.Add(ac)) areas.Add(new CodeName { Code = ac, Name = an });
                }
        }
        var kindName = tags.Count > 0 && string.Join("・", tags) is { Length: > 0 } j ? j : null;
        if (infoType != "取消" && (kindName is null || kindName == "記録雨")) return null;
        var digits = NotDigit().Replace(reportedAt, "");
        if (digits.Length > 14) digits = digits[..14];
        var eventId = Str(JsJson.Get(d, "eventId"));
        var series = eventId?.Split('_')[0] is { Length: > 0 } e ? e : $"{code}{digits}";
        return new WeatherInfo
        {
            Id = $"{code}-{series}-{digits}",
            Kind = "bosai",
            Code = code,
            Series = $"bosai-{series}",
            // 気象庁ホームページには訓練・試験の報は載らない
            Status = "normal",
            InfoType = infoType,
            ReportedAt = reportedAt,
            Title = Str(JsJson.Get(d, "headTitle")) ?? "府県気象防災速報",
            Headline = Str(JsJson.Get(d, "headlineText")) ?? "",
            KindName = kindName,
            Areas = areas,
            Source = "jma-bosai",
            Cancelled = false,
            UpdatedAt = "",
        };
    }

    public static ISource Source(ISourceContext ctx, BosaiOptions o) => new WeatherSource(ctx, o);

    sealed class WeatherSource : ISource
    {
        const string SourceId = "jma-bosai-weather";
        const string Tag = "[jma-bosai-weather]";
        readonly ISourceContext ctx;
        readonly BosaiOptions o;
        readonly StatusTracker status;
        readonly BosaiFetcher http;
        readonly Action<string> log;
        (Areas Table, double At)? areas;
        /// <summary>本文が 404・410・413 だった速報 (一覧に載っている間は取り直さない)</summary>
        readonly HashSet<string> gone = [];
        /// <summary>全国の警報・注意報の一覧を最後に取得した時刻 (MapMinIntervalMs より短くは取らない)</summary>
        double mapAt = double.NegativeInfinity;
        /// <summary>採れなかった報のある一覧の本文 (地域の表を取り直したら、一覧を取り直さずに読み直す)</summary>
        string? pendingMap;

        public WeatherSource(ISourceContext ctx, BosaiOptions o)
        {
            this.ctx = ctx;
            this.o = o;
            status = new StatusTracker(SourceId, ctx.OnStatus, new SourceTransport { Kind = "poll", EveryMs = Standby.IntervalMs }, o.Time);
            http = new BosaiFetcher(o.Http);
            log = o.Log ?? Console.WriteLine;
        }

        public string Id => SourceId;

        double Now() => Time.NowMs(o.Time);

        public SourceStatus Status()
        {
            var s = status.Get();
            return s.State == "standby" ? s with { Reason = StandbyReason } : s;
        }

        public Task RunAsync(CancellationToken stop) => Standby.Run(new StandbyLoop
        {
            Status = status,
            Primary = o.Primary,
            // 警報の一覧が取れなくても、線状降水帯の気象防災速報は 1 分ごとに取る
            Parts = [("warnings", WarningsPart), ("information", InformationPart)],
            Now = Now,
            Wait = o.Sleep ?? Fetching.Sleep,
            Log = log,
            Tag = Tag,
        }, stop);

        async Task<Areas> AreaTable(CancellationToken stop)
        {
            if (areas is { } a) return a.Table;
            var r = await http.Get(Area, stop, false) ?? throw new JmaFormatException("地域の表が取れませんでした");
            var table = ParseAreas(r.Text);
            areas = (table, Now());
            return table;
        }

        async Task<List<string>?> WarningsPart(CancellationToken stop, double since)
        {
            var table = await AreaTable(stop);
            string text;
            BosaiValidators? fresh = null;
            if (Now() - mapAt < MapMinIntervalMs)
            {
                if (pendingMap is null) return null;
                text = pendingMap;
            }
            else
            {
                mapAt = Now();
                // 変わっていなければ 304 で本体を運ばない (落ちている間の量を抑える)
                var r = await http.Get(WarningMap, stop, true);
                if (r is not null)
                {
                    text = r.Text;
                    fresh = r.Validators;
                }
                else if (pendingMap is not null) text = pendingMap;
                else return null;
            }
            var (ws, unknown) = ParseWarnings(text, table);
            // 控えは読めた後に覚える (読めない形の一覧を覚えると、次の 304 で受信中に戻り、エラーが消える)
            if (fresh is not null) http.Remember(WarningMap, fresh);
            // 採れなかった報があっても控えは覚え (変わっていない一覧を取り直さない)、本文を手元に残して読み直す
            pendingMap = unknown > 0 ? text : null;
            if (unknown > 0)
            {
                log($"{Tag} 地域の表に無いか、名前の分からない種類の報が {unknown} あります");
                // 地域の表が古いかもしれないので、時間を置いて取り直す
                if (areas is { } a && Now() - a.At > AreaRefreshMs) areas = null;
            }
            foreach (var w in ws)
            {
                if (Time.Parse(w.ControlAt) < since || ctx.Seen(SourceId, w.Key)) continue;
                ctx.Emit(new Incoming { Source = SourceId, Key = w.Key, Code = w.Warning.Code, Body = w.Body, Items = [new WarningItem(w.Warning)] });
                status.Seen(true);
            }
            return null;
        }

        async Task<List<string>?> InformationPart(CancellationToken stop, double since)
        {
            var r = await http.Get(Information, stop, true);
            if (r is null) return null;
            var items = ParseInformation(r.Text);
            var listed = items.Select(i => i.Name).ToHashSet();
            gone.RemoveWhere(n => !listed.Contains(n));
            var todo = items.Where(i => Time.Parse(i.ControlAt) >= since && !gone.Contains(i.Name) && !ctx.Seen(SourceId, i.Name)).Reverse().ToList();
            var left = todo.Count > MaxDenbun;
            foreach (var i in todo.Take(MaxDenbun))
            {
                if (stop.IsCancellationRequested) return null;
                string body;
                try
                {
                    var res = await http.Get(DenbunUrl(i.Name), stop, false);
                    if (res is null) continue;
                    body = res.Text;
                }
                catch (Exception err)
                {
                    log($"{Tag} {Fetching.Describe(err)}");
                    // 無い・大きすぎる本文 (404・410・413) は、一覧に載っている間は取り直さない。ほかの失敗 (5xx・WAF や CDN の
                    // 一時の 403 など) は次の回に取り直す
                    if (err is BosaiHttpException { Status: 404 or 410 or 413 }) gone.Add(i.Name);
                    else left = true;
                    continue;
                }
                Incoming incoming;
                try
                {
                    var info = ParseDenbun(body);
                    incoming = new Incoming
                    {
                        Source = SourceId,
                        Key = i.Name,
                        Code = "VPBS50",
                        Body = body,
                        Items = info is not null ? [new WeatherItem(info)] : [new OtherItem("VPBS50")],
                    };
                }
                catch (Exception err)
                {
                    // 読めない本文も原文は残す (読み方を直したら流し直す)
                    var why = Fetching.Describe(err);
                    log($"{Tag} {i.Name} を読めませんでした: {why}");
                    incoming = new Incoming { Source = SourceId, Key = i.Name, Code = "VPBS50", Body = body, Items = [], Error = why };
                }
                ctx.Emit(incoming);
                status.Seen(true);
            }
            // 取り残しがあれば、次の回も一覧を 304 にせず読み直す
            if (!left) http.Remember(Information, r.Validators);
            return null;
        }
    }
}
