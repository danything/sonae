using System.Text.Json.Nodes;

namespace Sonae;

/// <summary>
/// 読み上げのアクセントを直す (docs/design.md の 2.4 の「アクセント」)。CORE の辞書では、いくつもの語にまたがる
/// 句の切れ目と核を決められない (「レベル4土砂災害危険警報」「出ています」) ので、文を読みにした答えを、読みの並びで見つけて直す。
/// 高さと長さは、直した後に CORE に計算し直してもらう (replace_mora_data)。市町村等の核は辞書で直す (Readings.gen.cs)
/// </summary>
public static class Accents
{
    /// <summary>
    /// 直した後の形。「'」の前の拍に核、「/」で句を切る。核の無い句は平板。
    /// 頭の「~」は、句の途中から当てる (前の拍と 1 つの句のまま、核だけを替える)
    /// </summary>
    static readonly string[] Forms =
    [
        // 気象警報・注意報の種類 (BosaiWeather.KindNames の 33)。「〜警報」は「ケ'エホオ」、「〜注意報」は「チュウイ'ホオ」
        "レベルゴ/オオアメトクベツケ'エホオ",
        "レベルヨ'ン/オオアメキケンケ'エホオ",
        "レベルサン/オオアメケ'エホオ",
        "レベルニ/オオアメチュウイ'ホオ",
        "レベルゴ/ドシャサ'イガイ/トクベツケ'エホオ",
        "レベルヨ'ン/ドシャサ'イガイ/キケンケ'エホオ",
        "レベルサン/ドシャサイガイケ'エホオ",
        "レベルニ/ドシャサイガイチュウイ'ホオ",
        "レベルゴ/タカシオトクベツケ'エホオ",
        "レベルヨ'ン/タカシオキケンケ'エホオ",
        "レベルサン/タカシオケ'エホオ",
        "レベルニ/タカシオチュウイ'ホオ",
        "ボオフウトクベツケ'エホオ",
        "ボオフウケ'エホオ",
        "キョオフウチュウイ'ホオ",
        "ボオフウセツトクベツケ'エホオ",
        "ボオフウセツケ'エホオ",
        "フウセツチュウイ'ホオ",
        "ハロオトクベツケ'エホオ",
        "ハロオケ'エホオ",
        "ハロオチュウイ'ホオ",
        "オオユキトクベツケ'エホオ",
        "オオユキケ'エホオ",
        "オオユキチュウイ'ホオ",
        "カミナリチュウイ'ホオ",
        "ユウセツチュウイ'ホオ",
        "ノオムチュウイ'ホオ",
        "カンソオチュウイ'ホオ",
        "ナダレチュウイ'ホオ",
        "テエオンチュウイ'ホオ",
        "シモチュウイ'ホオ",
        "チャクヒョオチュウイ'ホオ",
        "チャクセツチュウイ'ホオ",
        // 警報の文
        "トクベツケ'エホオ",
        "キケンケ'エホオ",
        "デ'テイマス",
        "デ'テイル",
        "センジョオコオスイタイ",
        "ナンカイトラフジ'シン/リンジジョ'オホオ",
        "サンリクオキ/コオハツジシンチュウイジョ'オホオ",
        // 時刻と震度
        "~プンゴ'ロ",
        "~フンゴ'ロ",
        "サ'ンジ",
        "サンジ'カン",
        "サンジカ'ンゴ",
        "~ジュ'ウジ",
        "~ジュウジ'カン",
        "~ジュウジカ'ンゴ",
        "~シンドイチ'オ/カンソク",
        "~シンドニ'オ/カンソク",
        "~シンドサンオ/カンソク",
        "~シンドナ'ナ",
        // 地域
        "トオキョ'オト",
        "ホッカ'イドオ/タイヘエヨオエンガン/ト'オブ",
        "ホッカ'イドオ/タイヘエヨオエンガン/チュ'ウブ",
        "ホッカ'イドオ/タイヘエヨオエンガン/セ'エブ",
        "ホッカ'イドオ/タイヘエヨオエ'ンガン",
        "ホッカ'イドオ/ニホンカイエンガン/ホ'クブ",
        "ホッカ'イドオ/ニホンカイエンガン/ナ'ンブ",
        "ホッカ'イドオ/ニホンカイエ'ンガン",
        "トオホクチホ'オ/タイヘエヨオエ'ンガン",
        "トオホクチホ'オ/ニホンカイエ'ンガン",
        // 市町村の中を分けた区域
        "センダ'イシ",
        "ニッコ'オシ",
        "ニッコ'オシ/フジハラ",
        // 「日光市」に当てないため
        "ニッコオシラネサン",
        "チュウオ'オク",
        "テンエ'エムラ",
        "テンエ'エムラ/ユモト",
        "サツマセンダ'イシ",
        "サツマセンダ'イシ/コシキシマ",
        "タイワ'チョオ/ト'オブ",
        "タイワ'チョオ/セ'エブ",
        "ヤクモ'チョオ/ヤ'クモ",
        "ヤクモ'チョオ/クマイシ",
        "ヒダカ'チョオ/ヒダカ",
        "ヒダカ'チョオ/モンベツ",
        "トヨタ'シ/ト'オブ",
        "トヨタ'シ/セ'エブ",
        "ヤツシロ'シ/ト'オブ",
        "ヤツシロ'シ/セ'エブ",
        "トヤマ'シ/ヘエチ",
        "カツラギ'チョオ/カツラギ",
        "カツラギ'チョオ/ハナゾノ",
        "アリダガワ'チョオ/キビカナヤ",
        "アリダガワ'チョオ/シミズ",
        "ヒダカガワ'チョオ/カワベ",
        "ヒダカガワ'チョオ/ナカツ",
        "ヒダカガワ'チョオ/ミヤマ",
        "ツルギ'チョオ/ハンダ",
        "ツルギ'チョオ/イチウ",
    ];

    /// <summary>表の中身 (部品を作り直すかを見るのに使う)</summary>
    internal static string Source => string.Join('\n', Forms);

    /// <summary>1 つの拍を、句の頭か・核かと一緒に持つ</summary>
    readonly record struct Beat(string Text, bool Head, bool Peak);

    sealed record Form(bool Inside, Beat[] Beats);

    static readonly Form[] Rules = [.. Forms.Select(Parse).OrderByDescending(f => f.Beats.Length)];

    static bool IsSmall(char c) => c is 'ァ' or 'ィ' or 'ゥ' or 'ェ' or 'ォ' or 'ャ' or 'ュ' or 'ョ';

    static Form Parse(string form)
    {
        var inside = form[0] == '~';
        var beats = new List<Beat>();
        var head = true;
        foreach (var c in inside ? form[1..] : form)
        {
            if (c == '/') head = true;
            else if (c == '\'') beats[^1] = beats[^1] with { Peak = true };
            else if (IsSmall(c)) beats[^1] = beats[^1] with { Text = beats[^1].Text + c };
            else
            {
                beats.Add(new(c.ToString(), head, false));
                head = false;
            }
        }
        return new(inside, [.. beats]);
    }

    /// <summary>accent_phrases を直す。直したものがあれば true (/mora_data で高さと長さを計算し直す)</summary>
    public static bool Apply(JsonArray phrases)
    {
        var changed = false;
        var from = 0;
        while (from < phrases.Count)
        {
            // 読点 (pause_mora) までを 1 つの並びとして見る
            var to = from;
            while (to < phrases.Count - 1 && phrases[to]!["pause_mora"] is null) to++;
            var fixedPhrases = Fix([.. phrases.Skip(from).Take(to - from + 1).Select(p => p!.AsObject())]);
            if (fixedPhrases is null)
            {
                from = to + 1;
                continue;
            }
            changed = true;
            for (var i = to; i >= from; i--) phrases.RemoveAt(i);
            foreach (var p in fixedPhrases) phrases.Insert(from++, p);
        }
        return changed;
    }

    static List<JsonNode>? Fix(List<JsonObject> phrases)
    {
        var moras = new List<JsonNode>();
        var beats = new List<Beat>();
        foreach (var p in phrases)
        {
            var list = p["moras"]!.AsArray();
            var accent = (int)p["accent"]!;
            for (var i = 0; i < list.Count; i++)
            {
                moras.Add(list[i]!);
                // 句の終わりの核は平板と同じ
                beats.Add(new((string)list[i]!["text"]!, i == 0, i == accent - 1 && i < list.Count - 1));
            }
        }
        var before = beats.ToArray();
        var done = new bool[beats.Count];
        foreach (var (inside, form) in Rules)
            for (var at = 0; at + form.Length <= beats.Count; at++)
            {
                if (!Matches(beats, at, form)) continue;
                var end = at + form.Length;
                if (Array.IndexOf(done, true, at, form.Length) >= 0) continue;
                for (var i = 0; i < form.Length; i++)
                {
                    beats[at + i] = i == 0 && inside ? form[0] with { Head = beats[at].Head } : form[i];
                    done[at + i] = true;
                }
                // 同じ句に残る前と後ろ (助詞など) の核は消す
                for (var i = end; i < beats.Count && !beats[i].Head; i++) beats[i] = beats[i] with { Peak = false };
                if (inside)
                    for (var i = at; !beats[i].Head; i--) beats[i - 1] = beats[i - 1] with { Peak = false };
            }
        if (beats.SequenceEqual(before)) return null;
        var o = new List<JsonNode>();
        for (var i = 0; i < beats.Count;)
        {
            var end = i + 1;
            while (end < beats.Count && !beats[end].Head) end++;
            var peak = beats.FindIndex(i, end - i, b => b.Peak);
            o.Add(new JsonObject
            {
                ["moras"] = new JsonArray([.. moras.Skip(i).Take(end - i).Select(m => m.DeepClone())]),
                // 平板は、句の終わりに核があるのと同じ書き方
                ["accent"] = (peak < 0 ? end - 1 : peak) - i + 1,
                ["pause_mora"] = end == beats.Count ? phrases[^1]["pause_mora"]?.DeepClone() : null,
                ["is_interrogative"] = end == beats.Count && (bool)phrases[^1]["is_interrogative"]!,
            });
            i = end;
        }
        return o;
    }

    static bool Matches(List<Beat> beats, int at, Beat[] form)
    {
        for (var i = 0; i < form.Length; i++)
            if (beats[at + i].Text != form[i].Text) return false;
        return true;
    }
}
