using System.Text;
using System.Text.Json;
using Sonae.Model;
using Sonae.Sources;

namespace Sonae;

// Web Push・Webhook の条件 (src/lib/push.ts のうちサーバーが使う所。docs/design.md の 2.4)

/// <summary>住んでいる地域。1 つの市町村等と、画面が表から引いて一緒に持つ地震・府県予報区・一次細分区域・津波予報区</summary>
public sealed record Home(string Code, string Name, CodeName? Quake, string? Office, string? Ichiji, List<CodeName>? Tsunami = null)
{
    /// <summary>人が付けた名前 (「実家」など。ほかの地域だけ)</summary>
    public string? Label { get; init; }
    /// <summary>お出かけ先 (WithAway が足す。覚える条件には入らない)</summary>
    public bool Away { get; init; }
    /// <summary>通知に書く名前。人が付けた名前があれば「実家 (群馬県前橋市)」の形</summary>
    public string Shown => Label is { Length: > 0 } l ? $"{l} ({Name})" : Name;
}

/// <summary>何を知らせるか。種類ごとに範囲 (everywhere / nearby / off) を 1 つ選ぶ。地震だけは震度 (quakeMin) も</summary>
public sealed record PushPrefs(Home? Home, string Eew, string Quake, string? QuakeMin, string Tsunami, string Volcano, string Weather)
{
    /// <summary>既定値。気象だけ「住んでいる地域と現在地」、ほかは「全国」</summary>
    public static readonly PushPrefs Default = new(null, "everywhere", "everywhere", null, "everywhere", "everywhere", "nearby");

    /// <summary>住んでいる地域のほかに登録した地域 (職場・実家など)。住んでいる地域と同じに知らせる</summary>
    public IReadOnlyList<Home> Places { get; init; } = [];

    /// <summary>小さい予報の緊急地震速報も知らせる (公開モードだけで選べる)</summary>
    public bool EewMinor { get; init; }

    /// <summary>登録した地域の全部 (住んでいる地域が先頭)。名前は通知に書く形</summary>
    public List<Home> Registered => [.. Home is { } h ? new[] { h } : [], .. Places.Select(p => p with { Name = p.Shown })];

    /// <summary>お出かけ先を足す。登録した地域と同じ市町村なら足さない</summary>
    public PushPrefs WithAway(Home? away) => away is null || Registered.Any(p => p.Code == away.Code)
        ? this
        : this with { Places = [.. Places, away with { Label = "お出かけ先", Away = true }] };
}

public static class PushPrefsJson
{
    static readonly string[] Scopes = ["everywhere", "nearby", "off"];

    /// <summary>住んでいる地域のほかに登録できる地域の数 (住んでいる地域と合わせて 5 つ)</summary>
    public const int PlacesMax = 4;
    const int LabelMax = 12;

    static string? Str(JsonElement? v) => v is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    static JsonElement? Prop(JsonElement? o, string name) =>
        o is { ValueKind: JsonValueKind.Object } x && x.TryGetProperty(name, out var v) ? v : null;

    static string? Code(JsonElement? v, int digits) =>
        Str(v) is { } s && s.Length == digits && s.All(char.IsAsciiDigit) ? s : null;

    static string? Label(JsonElement? v) => Str(v) is { Length: > 0 and <= 40 } s ? s : null;

    /// <summary>津波予報区の並びを読む。並びでなければ無し (前の形。分からない)</summary>
    static List<CodeName>? ReadTsunamiAreas(JsonElement? v)
    {
        if (v is not { ValueKind: JsonValueKind.Array } arr) return null;
        // 外から来た値の長さは、予報区の数 (66) までに抑える
        var list = new List<CodeName>();
        foreach (var a in arr.EnumerateArray().Take(66))
        {
            var o = a.ValueKind == JsonValueKind.Object ? a : (JsonElement?)null;
            if (Code(Prop(o, "code"), 3) is { } c && Label(Prop(o, "name")) is { } n) list.Add(new CodeName { Code = c, Name = n });
        }
        return list;
    }

    /// <summary>住んでいる地域を読む。市町村等のコードと名前が読めなければ無し</summary>
    static Home? ReadHome(JsonElement? v)
    {
        if (v is not { ValueKind: JsonValueKind.Object }) return null;
        var c = Code(Prop(v, "code"), 7);
        var name = Label(Prop(v, "name"));
        if (c is null || name is null) return null;
        var q = Prop(v, "quake");
        var qc = Code(Prop(q, "code"), 3);
        var qn = Label(Prop(q, "name"));
        return new Home(c, name, qc is not null && qn is not null ? new CodeName { Code = qc, Name = qn } : null,
            Code(Prop(v, "office"), 6), Code(Prop(v, "ichiji"), 6), ReadTsunamiAreas(Prop(v, "tsunami")));
    }

    /// <summary>お出かけ先の 1 つを読む (人が付けた名前は無い)</summary>
    public static Home? ReadPlace(JsonElement? v) => ReadHome(v);

    /// <summary>ほかの地域を読む。読めないもの・住んでいる地域と同じ市町村・重なるものは外し、上限までにする</summary>
    static List<Home> ReadPlaces(JsonElement? v, Home? home)
    {
        var list = new List<Home>();
        if (v is not { ValueKind: JsonValueKind.Array } arr) return list;
        foreach (var x in arr.EnumerateArray().Take(20))
        {
            if (ReadHome(x) is not { } p || p.Code == home?.Code || list.Any(q => q.Code == p.Code)) continue;
            // 字 (コードポイント) で数えて切る
            var label = string.Concat(ForeignJs.Trim(Str(Prop(x, "label")) ?? "").EnumerateRunes().Take(LabelMax));
            list.Add(label.Length > 0 ? p with { Label = label } : p);
        }
        return [.. list.Take(PlacesMax)];
    }

    /// <summary>範囲を読む。新しい形の値はそのまま、前の形の段は <paramref name="old"/> で読み替える。読めなければ既定値</summary>
    static string Scope(JsonElement? v, Dictionary<string, string> old, string fallback)
    {
        var s = Str(v);
        if (s is not null && Scopes.Contains(s)) return s;
        return s is not null && old.TryGetValue(s, out var o) ? o : fallback;
    }

    static string DefaultQuakeMin(string scope) => scope == "nearby" ? "3" : "4";

    /// <summary>選んだ範囲で使う震度 (選んでいなければ範囲の既定。全国 4・地域 3)</summary>
    public static string QuakeMinOf(string quake, string? quakeMin) => quakeMin ?? DefaultQuakeMin(quake);

    /// <summary>地震の震度を読む。新しい形が無ければ前の 2 つの段から。範囲の既定と同じ値は持たない。「知らせない」では選んであった値を残す</summary>
    static string? ReadQuakeMin(JsonElement? o, string quake)
    {
        var current = Str(Prop(o, "quakeMin"));
        if (quake == "off") return Intensity.Is(current) ? current : null;
        var v = Intensity.Is(current) ? current : quake == "everywhere" ? Str(Prop(o, "quakeMinInt")) : Str(Prop(o, "areaMinInt"));
        return Intensity.Is(v) && v != DefaultQuakeMin(quake) ? v : null;
    }

    /// <summary>外から来た値を決まった形に直す。読めない項目は既定値に戻し、前の形の値は読み替える</summary>
    public static PushPrefs Normalize(JsonElement? input)
    {
        var o = input is { ValueKind: JsonValueKind.Object } ? input : null;
        var oldMin = Str(Prop(o, "quakeMinInt"));
        // 地震は前の 2 つの段から読む。最大震度の条件があれば全国、「知らせない」で住んでいる地域の震度だけなら地域
        var oldQuake = oldMin == "off" ? "nearby" : Intensity.Is(oldMin) ? "everywhere" : null;
        var d = PushPrefs.Default;
        var quake = Scope(Prop(o, "quake"), [], oldQuake ?? d.Quake);
        var home = ReadHome(Prop(o, "home"));
        return new PushPrefs(
            home,
            Scope(Prop(o, "eew"), new() { ["off"] = "off", ["warning"] = "everywhere", ["all"] = "everywhere" }, d.Eew),
            quake,
            ReadQuakeMin(o, quake),
            Scope(Prop(o, "tsunami"), new() { ["off"] = "off", ["watch"] = "everywhere", ["warning"] = "everywhere", ["major"] = "everywhere" }, d.Tsunami),
            Scope(Prop(o, "volcano"), new() { ["off"] = "off", ["warning"] = "everywhere", ["all"] = "everywhere" }, d.Volcano),
            Scope(Prop(o, "weather"), new() { ["off"] = "off", ["warning"] = "nearby", ["all"] = "nearby" }, d.Weather))
        {
            Places = ReadPlaces(Prop(o, "places"), home),
            EewMinor = Prop(o, "eewMinor") is { ValueKind: JsonValueKind.True },
        };
    }

    /// <summary>JSON の文字から読む (DB の prefs の列)。読めなければ既定値</summary>
    public static PushPrefs Normalize(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Normalize(doc.RootElement.Clone());
        }
        catch (JsonException)
        {
            return Normalize((JsonElement?)null);
        }
    }

    /// <summary>地域 1 つの JSON</summary>
    public static void WritePlace(Utf8JsonWriter w, Home h)
    {
        w.WriteStartObject();
        w.WriteString("code", h.Code);
        w.WriteString("name", h.Name);
        if (h.Quake is { } q)
        {
            w.WriteStartObject("quake");
            w.WriteString("code", q.Code);
            w.WriteString("name", q.Name);
            w.WriteEndObject();
        }
        else w.WriteNull("quake");
        w.WriteString("office", h.Office);
        w.WriteString("ichiji", h.Ichiji);
        if (h.Tsunami is { } ts)
        {
            w.WriteStartArray("tsunami");
            foreach (var t in ts)
            {
                w.WriteStartObject();
                w.WriteString("code", t.Code);
                w.WriteString("name", t.Name);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (h.Label is { Length: > 0 } l) w.WriteString("label", l);
        w.WriteEndObject();
    }

    /// <summary>条件の JSON (null は null と書き、無い places・quakeMin・tsunami は書かない)</summary>
    public static void Write(Utf8JsonWriter w, PushPrefs p)
    {
        w.WriteStartObject();
        w.WritePropertyName("home");
        if (p.Home is { } h) WritePlace(w, h);
        else w.WriteNullValue();
        if (p.Places.Count > 0)
        {
            w.WriteStartArray("places");
            foreach (var x in p.Places) WritePlace(w, x);
            w.WriteEndArray();
        }
        w.WriteString("eew", p.Eew);
        if (p.EewMinor) w.WriteBoolean("eewMinor", true);
        w.WriteString("quake", p.Quake);
        if (p.QuakeMin is { } m) w.WriteString("quakeMin", m);
        w.WriteString("tsunami", p.Tsunami);
        w.WriteString("volcano", p.Volcano);
        w.WriteString("weather", p.Weather);
        w.WriteEndObject();
    }

    public static string ToJson(PushPrefs p)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = Json.Options.Encoder })) Write(w, p);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>受け付ける配信サービス (Chrome・Edge は FCM、Firefox は Mozilla、Safari は Apple、旧 Edge は WNS)</summary>
    static readonly string[] PushHosts = ["fcm.googleapis.com", "push.services.mozilla.com", "push.apple.com", "notify.windows.com"];

    /// <summary>購読の endpoint が、受け付ける配信サービスの https の URL か (ポートを書いたものは受けない)</summary>
    public static bool PushEndpointOk(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var url)) return false;
        if (url.Scheme != "https" || !url.IsDefaultPort) return false;
        var host = url.IdnHost;
        return PushHosts.Any(h => host == h || host.EndsWith($".{h}", StringComparison.Ordinal));
    }
}
