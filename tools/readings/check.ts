/**
 * VOICEVOX のエンジンに辞書 (src/Sonae/Readings*.cs) を入れて地名を読ませ、気象庁の「ふりがな」と比べる
 * (docs/design.md の 2.4 の「地名の読み」)。違うものがあれば書き出して 1 で終わる。
 *
 *   bun tools/readings/check.ts http://127.0.0.1:50021           比べる (CI の readings.yml)
 *   bun tools/readings/check.ts http://127.0.0.1:50021 --write   市町村等の読み (Readings.gen.cs) を作り直してから比べる
 *
 * エンジンは起動したばかりのもの (辞書が空) を使う。市町村等は、エンジンが読みか核を間違えるものだけを Readings.gen.cs に書く。
 * ほかの地名と、市町村の中を分けた区域は Readings.cs に手で書く
 */

import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const [url, mode] = process.argv.slice(2);
if (!url) throw new Error("エンジンの URL を渡してください");
const ROOT = join(import.meta.dirname, "../..");
const HAND = join(ROOT, "src/Sonae/Readings.cs");
const GENERATED = join(ROOT, "src/Sonae/Readings.gen.cs");
const read = (path: string) => readFileSync(path, "utf8");

/** 表記・発音 (カタカナ)・核の位置 */
type Word = [surface: string, pronunciation: string, accent: number];
interface Phrase {
  accent: number;
  moras: { text: string }[];
}

async function call(path: string, body?: unknown): Promise<Response> {
  const res = await fetch(`${url}${path}`, {
    method: "POST",
    headers: { "content-type": "application/json" },
    ...(body === undefined ? {} : { body: JSON.stringify(body) }),
  });
  if (!res.ok) throw new Error(`${path} ${res.status} ${await res.text()}`);
  return res;
}

const katakana = (s: string) =>
  s.replace(/[ぁ-ゖ]/g, (c) => String.fromCharCode(c.charCodeAt(0) + 0x60));

const VOWELS = {
  ア: "アカガサザタダナハバパマヤラワァャ",
  イ: "イキギシジチニヒビピミリィ",
  ウ: "ウクグスズツヌフブプムユルゥュヴ",
  エ: "エケゲセゼテデネヘベペメレェ",
  オ: "オコゴソゾトドノホボポモヨロォョ",
};
const vowelOf = (c: string) =>
  Object.entries(VOWELS).find(([, list]) => list.includes(c))?.[0] ?? "";

/** 比べるための形: 記号を外し、ヂ・ヅと長音の書き方の違い (コウ・コオ・コー) をそろえる */
function plain(s: string): string {
  let out = "";
  let vowel = "";
  const text = katakana(s)
    .replaceAll("ヂ", "ジ")
    .replaceAll("ヅ", "ズ")
    .replaceAll("ヲ", "オ");
  for (const c of text.replace(/[^ァ-ヴー]/g, "")) {
    const long =
      c === "ー" ||
      (c === "ウ" && vowel === "オ") ||
      (c === "イ" && vowel === "エ");
    if (!long) vowel = vowelOf(c);
    out += long ? vowel : c;
  }
  return out;
}

/** 辞書の発音: 「おう」「えい」を長音にする。長音の後ろのウは別の音 (おおうち → オーウチ) */
function pronunciation(kana: string): string {
  let out = "";
  let vowel = "";
  for (const c of katakana(kana)) {
    if (
      (vowel === "オ" && (c === "ウ" || c === "オ")) ||
      (vowel === "エ" && c === "イ")
    ) {
      out += "ー";
      vowel = "";
    } else {
      out += c;
      vowel = vowelOf(c);
    }
  }
  return out;
}

const morasOf = (s: string) => s.match(/.[ァィゥェォャュョ]?/g) ?? [];

/**
 * 市・区・町・村の直前に核を置く。その拍が特殊拍 (撥音・促音・長音・母音の後ろのイ・ウの後ろのウ) なら 1 つ前へずらす。
 * 「井」「居」のイは前の字と切れているので、ずらさない (福井県は「フクイ'ケン」。NHK の辞典)
 */
function cityWord(name: string, kana: string): Word {
  const text = pronunciation(kana);
  const suffix = /(シ|ク|マチ|チョー|ムラ|ソン)$/.exec(text)?.[1];
  if (!suffix)
    throw new Error(`${name} (${kana}) の読みが市区町村で終わらない`);
  const stem = morasOf(text.slice(0, -suffix.length));
  let accent = stem.length;
  const last = stem[accent - 1] ?? "";
  const before = vowelOf((stem[accent - 2] ?? "").slice(-1));
  const apart = last === "イ" && /(?:[井居]|^おおい)[市区町村]$/.test(name);
  if (
    accent > 1 &&
    !apart &&
    (/^[ンッーイ]$/.test(last) || (last === "ウ" && before === "ウ"))
  )
    accent--;
  return [name, text, accent];
}

const wordsIn = (path: string): Word[] =>
  [...read(path).matchAll(/new\("([^"]+)", "([^"]+)", (\d+)\)/g)].map((m) => [
    m[1] ?? "",
    m[2] ?? "",
    Number(m[3]),
  ]);

/** src/Sonae/Voicevox.cs の SyncDictionary と同じ形で、まとめて入れる */
const load = (words: Word[]) =>
  call(
    "/import_user_dict?override=true",
    Object.fromEntries(
      words.map(([surface, text, accent]) => [
        crypto.randomUUID(),
        {
          surface,
          priority: 10,
          context_id: 1348,
          part_of_speech: "名詞",
          part_of_speech_detail_1: "固有名詞",
          part_of_speech_detail_2: "一般",
          part_of_speech_detail_3: "*",
          inflectional_type: "*",
          inflectional_form: "*",
          stem: "*",
          yomi: text,
          pronunciation: text,
          accent_type: accent,
          accent_associative_rule: "*",
        },
      ]),
    ),
  );

/** エンジンの読み (カタカナ) と、1 つの句で読んだときの核の位置 */
async function engineReads(text: string): Promise<[string, number?]> {
  const q = new URLSearchParams({ speaker: "21", text });
  const phrases = (await (
    await call(`/accent_phrases?${q}`)
  ).json()) as Phrase[];
  return [
    phrases.flatMap((p) => p.moras.map((m) => m.text)).join(""),
    phrases.length === 1 ? phrases[0]?.accent : undefined,
  ];
}

interface Name {
  kind: string;
  name: string;
  /** 読み。表に 2 つ書いてあるもの (「ざおうざん（ざおうさん）」) は両方 */
  kana: string[];
}

const table: Name[] = read(join(ROOT, "tools/readings/names.tsv"))
  .trim()
  .split("\n")
  .map((line) => {
    const [kind = "", , name = "", kana = ""] = line.split("\t");
    // 気象庁の読みの「かつかざん」は「カッカザン」と読む
    const text = kana.replace("かつかざん", "かっかざん");
    const both = /[（(]/.test(name) ? undefined : /^(.+)（(.+)）$/.exec(text);
    return { kind, name, kana: both ? [both[1] ?? "", both[2] ?? ""] : [text] };
  });

// 同じ字で読みが違う町村は、読み上げの文では府県予報区の名前を付ける (Readout の SameNames)。そちらは words.tsv で比べる
const cities = table.filter((n) => n.kind === "市町村等");
const count = Map.groupBy(cities, (n) => n.name);
const names = table.filter(
  (n) => n.kind !== "市町村等" || count.get(n.name)?.length === 1,
);
for (const line of read(join(ROOT, "tools/readings/words.tsv"))
  .trim()
  .split("\n")) {
  const [name = "", kana = ""] = line.split("\t");
  if (!name.startsWith("#")) names.push({ kind: "言葉", name, kana: [kana] });
}

/** 1 つの市区町村の名前 (市町村の中を分けた区域と、政令指定都市の区は別) */
const isCity = (n: Name) =>
  n.kind === "市町村等" &&
  /[市区町村]$/.test(n.name) &&
  !/市.+[区市]$/.test(n.name);

/** 読みの違うもの。市区町村は核の位置も比べる */
async function wrong(list: Name[]): Promise<[Name, string][]> {
  const out: [Name, string][] = [];
  for (const n of list) {
    // 読み上げの文 (Readout.Clean) と同じく、括弧は読点にする
    const [got, accent] = await engineReads(n.name.replace(/[（）]/g, "、"));
    const want = isCity(n) ? cityWord(n.name, n.kana[0] ?? "")[2] : accent;
    if (!n.kana.some((k) => plain(k) === plain(got)) || accent !== want)
      out.push([n, `${got} (核 ${accent ?? "なし"})`]);
  }
  return out;
}

const hand = wordsIn(HAND);
await load(hand);
if (mode === "--write") {
  // 短い名前が長い名前の一部に当たることがある (「三川町」と「上三川町」) ので、足すものが無くなるまで比べ直す
  const words: Word[] = [];
  for (;;) {
    const found = (await wrong(names.filter(isCity))).map(([n]) =>
      cityWord(n.name, n.kana[0] ?? ""),
    );
    if (found.length === 0) break;
    if (found.some(([name]) => words.some((w) => w[0] === name)))
      throw new Error(`足しても直らない: ${JSON.stringify(found)}`);
    words.push(...found);
    await load(found);
  }
  writeFileSync(
    GENERATED,
    `// <auto-generated/> tools/readings/check.ts --write が作る。手で直さない
namespace Sonae;

public static partial class Readings
{
    /// <summary>エンジンが読みか核を間違える市町村等 (気象庁のコード表のふりがな。核は市・区・町・村の直前)</summary>
    static Reading[] Municipalities =>
    [
${words.map(([s, p, a]) => `        new("${s}", "${p}", ${a}),`).join("\n")}
    ];
}
`,
  );
  console.log(`Readings.gen.cs: ${words.length} 語`);
} else await load(wordsIn(GENERATED));

const left = await wrong(names);
console.log(`${names.length} 件のうち、読みの違うもの ${left.length} 件`);
for (const [n, got] of left)
  console.log(`  ${n.kind}\t${n.name}\t${n.kana.join("・")} → ${got}`);
if (left.length > 0) process.exitCode = 1;
