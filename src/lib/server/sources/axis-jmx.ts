/**
 * AXIS (合同会社プリオリス) の気象庁の電文のチャンネル (`jmx-seismology`・`jmx-volcanology`・`jmx-meteorology`) を、
 * 気象庁 XML に戻して、気象庁のフィードと同じ読み方 (`parseJmaXml`・`parseWeatherXml`) で読む (docs/design.md の 2.1)。
 *
 * 形 (AXIS の文書 https://axis.prioris.jp/docs/message/format/ の例と、公開されている受信の例
 * Kiriyashiki/WebQuake の `test/samples/` (MIT。AXIS の JSON と、同じ電文の気象庁の XML の組) で確かめた):
 * - `message` は電文の `Report` の中身。`Control`・`Head`・`Body` と、AXIS が足す `uuid_`
 * - `uuid_` は気象庁のフィードの電文のファイル名から `.xml` を除いたもの (`20261107160721_0_VXSE52_010000`)。
 *   フィードの Atom の `id` (電文の URL) と同じものを作れるので、源をまたいだ重複の除去の鍵にする。
 *   文書の例 (2017 年) は UUID の形で、そのときは鍵が作れないので読まない (気象庁のフィードから受ける)
 * - 要素は子の名前をキーにしたオブジェクト。属性も同じ並びのキーになり、名前の頭が小文字 (`codeType`・`xpath`・
 *   `description`。`type` は `type_`)。気象庁 XML の要素の名前は頭が大文字なので、これで見分ける
 * - 属性のある要素の文字は `valueOf_`。属性も子も無い要素は文字列。幾つも来うる要素はいつも並び (無ければ `[]`)
 * - 名前空間の前置き (`jmx_eb:`) は落ちている。`jmx_eb:` の要素の名前の表で戻す (下の `EB`。同じ名前が両方にある
 *   `Coordinate`・`Direction`・`Text`・`DateTime` は、親の名前で決める)
 * - 兄弟の要素の並び (名前の違うものどうし) は落ちている。読み方は名前で引くので響かない
 *
 * 戻した XML を読んで出したものは、気象庁のフィードから受けたものと同じ源 (`jma`・`jma-weather`) と鍵 (電文の URL) で入れる。
 * 先に着いたほうだけが入り、後のものは入らない (store の raw_messages の鍵。気象庁のフィードは、もう受けた電文を取りに行かない)。
 * 読むのは、本物の組で確かめた種別だけ (`JMX_CODES`)。ほかは読まずに捨てる (気象庁のフィードから受ける)。
 */

import { WEATHER_CODES } from "./jma-weather.ts";
import { WANTED_CODES } from "./jma-xml.ts";

/** 気象庁の電文のチャンネル */
export const JMX_CHANNELS: ReadonlySet<string> = new Set([
  "jmx-seismology",
  "jmx-volcanology",
  "jmx-meteorology",
]);

/** 気象庁のフィードの電文の置き場 (Atom の `id` とリンクの頭) */
const DATA_BASE = "https://www.data.jma.go.jp/developer/xml/data/";

/**
 * AXIS で受けて読む種別。AXIS の JSON と同じ電文の気象庁の XML の組 (公開されている受信の例) で、戻した XML を読んだ結果が
 * 気象庁の XML を読んだ結果と同じになると確かめたものだけ (震度速報・震源に関する情報・震源・震度に関する情報・
 * 顕著な地震の震源要素更新のお知らせ)。
 *
 * AXIS の JSON は、AXIS が知らない要素を黙って落とす。長周期地震動に関する観測情報 (VXSE62) は、長周期地震動の
 * 階級 (`MaxLgInt`・`LgCategory`)・観測点 (`IntensityStation`)・`Comments/URI` が落ちていた。落ちた形で先に入れると、
 * 気象庁のフィードは同じ電文を取りに行かないので、欠けたままになる。そのため確かめていない種別 (津波・火山・気象を含む) は
 * 読まず、気象庁のフィードだけから受ける。本物の組で確かめたら、ここに足す
 */
export const JMX_CODES: ReadonlySet<string> = new Set([
  "VXSE51",
  "VXSE52",
  "VXSE53",
  "VXSE61",
]);

/**
 * `jmx_eb:` (気象庁防災情報 XML の基本要素) の要素の名前。読み方が `jmx_eb:` を付けて引く名前と、試験の電文に出る名前。
 * 表に無い名前は前置きなしで戻す (読み方が引かないので響かない)
 */
const EB: ReadonlySet<string> = new Set([
  "AreaClass",
  "Axes",
  "Axis",
  "BasePoint",
  "Circle",
  "Comparison",
  "Coordinate",
  "DateTime",
  "Direction",
  "Humidity",
  "IntensityClass",
  "Line",
  "Magnitude",
  "PlumeDirection",
  "PlumeHeightAboveCrater",
  "PlumeHeightAboveSeaLevel",
  "Polygon",
  "PossibilityRankOfWarning",
  "Precipitation",
  "Pressure",
  "ProbabilityOfSignificantlyAboveNormal",
  "Radius",
  "SignificantClimateElement",
  "SnowfallDepth",
  "Speed",
  "Temperature",
  "Text",
  "ThresholdOfSignificantlyAboveNormal",
  "TidalLevel",
  "TidalPeriod",
  "TsunamiHeight",
  "TyphoonClass",
  "Visibility",
  "WaterLevel",
  "WaveHeight",
  "WindDegree",
  "WindDirection",
  "WindHeightAboveSeaLevel",
  "WindSpeed",
]);

/**
 * 要素の名前に前置きを戻す。`path` は根 (`Report`) からの祖先の名前 (前置きなし)。
 * 同じ名前が両方の名前空間にあるものは、気象庁 XML の形で決める
 */
function elementName(local: string, path: readonly string[], code: string) {
  if (!EB.has(local)) return local;
  const parent = path.at(-1) ?? "";
  const eb = `jmx_eb:${local}`;
  switch (local) {
    // 火山の電文の Body の地域 (`Areas/Area/Coordinate`) は火山の名前空間。地震の震源 (`Hypocenter/Area`)・台風の中心・
    // Head の地域は jmx_eb
    case "Coordinate":
      return code.startsWith("VF") && path.includes("Body") && parent === "Area"
        ? local
        : eb;
    // 地震の震源の方向 (`Hypocenter/Area/Direction`) は地震の名前空間。台風の進む方向・軸の方向は jmx_eb
    case "Direction":
      return parent === "Area" && path.at(-2) === "Hypocenter" ? local : eb;
    // jmx_eb:Text は天候の電文の `SignificantClimateElement` の中だけ。ほか (Headline・Comment など) は前置きなし
    case "Text":
      return parent === "SignificantClimateElement" ? eb : local;
    // jmx_eb:DateTime は火山の観測の火口上の風 (`WindAboveCrater`) の中だけ。ほか (Control・TimeDefine など) は前置きなし
    case "DateTime":
      return parent.startsWith("WindAboveCrater") ? eb : local;
    default:
      return eb;
  }
}

const escape = (s: string) =>
  s
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");

/** 属性か (名前の頭が小文字)。`valueOf_` は文字 */
const isAttr = (k: string) => k !== "valueOf_" && /^[a-z]/.test(k);
/** 名前を変えた属性を戻す。AXIS の JSON は Python の予約の名前と重なる `type` を `type_` にしている (ほかの属性は名前のまま) */
const attrName = (k: string) => (k === "type_" ? "type" : k);

type Json = Record<string, unknown>;
const isObj = (v: unknown): v is Json =>
  typeof v === "object" && v !== null && !Array.isArray(v);
const scalar = (v: unknown) =>
  typeof v === "string"
    ? v
    : typeof v === "number" || typeof v === "boolean"
      ? String(v)
      : undefined;

/** 1 つの要素を XML に。null・undefined は要素を出さない */
function element(
  local: string,
  value: unknown,
  path: readonly string[],
  code: string,
  out: string[],
): void {
  if (Array.isArray(value)) {
    for (const v of value) element(local, v, path, code, out);
    return;
  }
  if (value === null || value === undefined) return;
  const name = elementName(local, path, code);
  const s = scalar(value);
  if (s !== undefined) {
    out.push(`<${name}>${escape(s)}</${name}>`);
    return;
  }
  if (!isObj(value)) return;
  const attrs: string[] = [];
  for (const [k, v] of Object.entries(value)) {
    if (!isAttr(k)) continue;
    const a = scalar(v);
    if (a !== undefined) attrs.push(` ${attrName(k)}="${escape(a)}"`);
  }
  out.push(`<${name}${attrs.join("")}>`);
  const text = scalar(value.valueOf_);
  if (text !== undefined) out.push(escape(text));
  const inner = [...path, local];
  for (const [k, v] of Object.entries(value))
    if (k !== "valueOf_" && !isAttr(k)) element(k, v, inner, code, out);
  out.push(`</${name}>`);
}

/** `message` を気象庁 XML (`Report`) に戻す。code は種別 (名前空間の決め方に使う) */
export function jmxToXml(message: Json, code: string): string {
  const out: string[] = [
    '<?xml version="1.0" encoding="UTF-8"?>',
    '<Report xmlns="http://xml.kishou.go.jp/jmaxml1/" xmlns:jmx_eb="http://xml.kishou.go.jp/jmaxml1/elementBasis1/">',
  ];
  for (const k of ["Control", "Head", "Body"])
    element(k, message[k], ["Report"], code, out);
  out.push("</Report>");
  return out.join("");
}

export type JmxMessage =
  | {
      type: "jmx";
      /** 気象庁のフィードの源 (同じ源と鍵で入れて、重複を除く) */
      source: "jma" | "jma-weather";
      /** 電文の URL (気象庁のフィードの Atom の `id` と同じ) */
      key: string;
      code: string;
      xml: string;
    }
  /** 読まない電文 (sonae が取らない種別、鍵の作れないもの)。`why` はログに出す訳 */
  | {
      type: "skip";
      why: string;
      /** 読まない種別と決めてあるもの (ログに出さない。気象の電文は多い) */
      quiet?: true;
    };

/** 気象庁の電文のチャンネルの `message` を読む */
export function parseAxisJmx(message: unknown): JmxMessage {
  if (!isObj(message))
    return { type: "skip", why: "気象庁の電文の形ではありません" };
  const uuid = typeof message.uuid_ === "string" ? message.uuid_.trim() : "";
  // フィードの電文のファイル名 (`<時刻14桁>_<番号>_<種別>_<編集官署>`) と同じ形のときだけ鍵が作れる
  const m = /^\d{14}_\d+_([A-Z]{4}\d{2})_\d{6}$/.exec(uuid);
  if (!m?.[1])
    return {
      type: "skip",
      why: "電文の名前 (uuid_) が気象庁のフィードのファイル名の形でないので、読みません",
    };
  const code = m[1];
  const source = WANTED_CODES.has(code)
    ? "jma"
    : WEATHER_CODES.has(code)
      ? "jma-weather"
      : undefined;
  if (!source || !JMX_CODES.has(code))
    return {
      type: "skip",
      why: `${code} は AXIS では読まない種別です (気象庁のフィードから受けます)`,
      quiet: true,
    };
  if (!isObj(message.Head) || !isObj(message.Control))
    return { type: "skip", why: `${code} に Control か Head がありません` };
  return {
    type: "jmx",
    source,
    key: `${DATA_BASE}${uuid}.xml`,
    code,
    xml: jmxToXml(message, code),
  };
}
