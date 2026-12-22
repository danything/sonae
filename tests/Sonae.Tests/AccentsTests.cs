using System.Text;
using System.Text.Json.Nodes;

namespace Sonae.Tests;

/// <summary>読み上げのアクセント (Accents)。「'」は核、「/」は句の切れ目、「、」は間</summary>
[TestClass]
public sealed class AccentsTests
{
    /// <summary>エンジンの書き方 (平板は最後の拍に「'」) を accent_phrases にする</summary>
    internal static JsonArray Phrases(string kana)
    {
        var o = new JsonArray();
        var moras = new JsonArray();
        var accent = 0;
        foreach (var c in kana + "/")
        {
            if (c == '\'') accent = moras.Count;
            else if (c is '/' or '、')
            {
                o.Add(new JsonObject
                {
                    ["moras"] = moras,
                    ["accent"] = accent,
                    ["pause_mora"] = c == '、' ? new JsonObject { ["text"] = "、" } : null,
                    ["is_interrogative"] = false,
                });
                moras = [];
            }
            else if ("ァィゥェォャュョ".Contains(c)) moras[^1]!["text"] = (string)moras[^1]!["text"]! + c;
            else moras.Add(new JsonObject { ["text"] = c.ToString() });
        }
        return o;
    }

    static string Kana(JsonArray phrases)
    {
        var s = new StringBuilder();
        foreach (var p in phrases)
        {
            if (s.Length > 0 && s[^1] != '、') s.Append('/');
            var i = 0;
            foreach (var m in p!["moras"]!.AsArray())
            {
                s.Append((string)m!["text"]!);
                if (++i == (int)p["accent"]!) s.Append('\'');
            }
            if (p["pause_mora"] is not null) s.Append('、');
        }
        return s.ToString();
    }

    [TestMethod]
    // 句の切れ目と核を直し、後ろの助詞は同じ句に残す
    [DataRow("コオチ'シニワ、レベルヨンドシャサ'イガイ/キケン'/ケエホオガ'/デテ'/イマ'ス", "コオチ'シニワ、レベルヨ'ン/ドシャサ'イガイ/キケンケ'エホオガ/デ'テイマス")]
    // 前の拍と同じ句のまま、核だけを替える
    [DataRow("ヨ'ンジュウ/サンプン'ゴロ、ミヤギ'ケン", "ヨ'ンジュウ/サンプンゴ'ロ、ミヤギ'ケン")]
    [DataRow("サイダイシンド'ナナオ/カンソク'", "サイダイシンドナ'ナオ/カンソク'")]
    // 長い形を先に当てる
    [DataRow("ニ'ッコオシラネサンデス", "ニッコオシラネサンデス'")]
    [DataRow("ニッコオ'シニワ", "ニッコ'オシニワ")]
    public void 句の切れ目と核を直す(string engine, string want)
    {
        var phrases = Phrases(engine);
        Assert.IsTrue(Accents.Apply(phrases));
        Assert.AreEqual(want, Kana(phrases));
        // もう直すところは無い
        Assert.IsFalse(Accents.Apply(phrases));
    }

    [TestMethod]
    [DataRow("アツギ'シニワ、カミナリチュウイ'ホオ")]
    // 間 (読点) をまたいでは当てない
    [DataRow("トクベツ'、ケエホオ'")]
    public void 直すところが無ければ変えない(string engine)
    {
        var phrases = Phrases(engine);
        Assert.IsFalse(Accents.Apply(phrases));
        Assert.AreEqual(engine, Kana(phrases));
    }
}
