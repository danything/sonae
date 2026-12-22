/** 画面の書き方。時刻はいつも日本時間で出す (気象庁の発表に合わせる) */

import {
  type Eew,
  type Hypocenter,
  intensityLabel,
  type PredictedArea,
  type Quake,
  type WeatherInfo,
} from "./model.ts";

const dateTime = new Intl.DateTimeFormat("ja-JP", {
  timeZone: "Asia/Tokyo",
  month: "numeric",
  day: "numeric",
  hour: "2-digit",
  minute: "2-digit",
});
const dateTimeSeconds = new Intl.DateTimeFormat("ja-JP", {
  timeZone: "Asia/Tokyo",
  month: "numeric",
  day: "numeric",
  hour: "2-digit",
  minute: "2-digit",
  second: "2-digit",
});
const fullDateTime = new Intl.DateTimeFormat("ja-JP", {
  timeZone: "Asia/Tokyo",
  year: "numeric",
  month: "numeric",
  day: "numeric",
  hour: "2-digit",
  minute: "2-digit",
  second: "2-digit",
});
const clock = new Intl.DateTimeFormat("ja-JP", {
  timeZone: "Asia/Tokyo",
  hour: "2-digit",
  minute: "2-digit",
  second: "2-digit",
});

const valid = (iso: string | undefined): iso is string =>
  iso !== undefined && Number.isFinite(Date.parse(iso));

/** 「11/13 08:43」 */
export const jst = (iso: string | undefined) =>
  valid(iso) ? dateTime.format(new Date(iso)) : "—";
/** 「11/13 08:43:12」(受信の状態の時刻。一覧と地図の時刻は秒を出さない `jst`) */
export const jstSeconds = (iso: string | undefined) =>
  valid(iso) ? dateTimeSeconds.format(new Date(iso)) : "—";
/** 「2026/11/13 08:43:12」 */
export const jstFull = (iso: string | undefined) =>
  valid(iso) ? fullDateTime.format(new Date(iso)) : "—";
/** 「08:43」(一覧の行の時刻) */
export const jstTime = (iso: string | undefined) => jstClock(iso).slice(0, 5);
/** 「08:43:12」 */
export const jstClock = (iso: string | undefined) =>
  valid(iso) ? clock.format(new Date(iso)) : "—";

export function depthText(h: Hypocenter | undefined): string {
  if (h?.depthKm === undefined) return "不明";
  return h.depthKm === 0 ? "ごく浅い" : `約 ${h.depthKm} km`;
}

/** 震源の名前。まだ決まっていなければ「震源は調査中」 */
export const placeName = (h: Hypocenter | undefined) =>
  h?.name ?? "震源は調査中";

/** 地震の名前。震源が決まる前 (震度速報だけ) は、震度を観測した最初の地域で「〜 など」 */
export const quakeName = (q: Pick<Quake, "hypocenter" | "areas">) =>
  q.hypocenter?.name ??
  (q.areas[0] ? `${q.areas[0].name} など` : placeName(undefined));

/** M の書き方 (「M3.5」)。M が無ければ電文の文のまま、それも無ければ「—」 */
export function magnitudeText(
  q: Pick<Quake, "magnitude" | "magnitudeText">,
): string {
  if (typeof q.magnitude === "number") return `M${q.magnitude.toFixed(1)}`;
  // 「Ｍ不明」「Ｍ８を超える巨大地震」は電文の文のまま
  return q.magnitudeText ?? "—";
}

/**
 * 緊急地震速報の予測震度の範囲 (気象庁の書き方)。
 * 「震度5弱程度」・「震度4から5弱程度」・「震度5弱程度以上」
 */
export function predictedText(
  p: Pick<PredictedArea, "upper" | "lower" | "over">,
): string {
  if (p.over) return `震度${intensityLabel(p.upper)}程度以上`;
  if (p.lower !== undefined && p.lower !== p.upper)
    return `震度${intensityLabel(p.lower)}から${intensityLabel(p.upper)}程度`;
  return `震度${intensityLabel(p.upper)}程度`;
}

/** 最大予測震度 (「5弱程度」「5弱程度以上」)。無ければ空 */
export function eewMaxIntText(e: Pick<Eew, "maxInt" | "maxIntOver">): string {
  if (e.maxInt === undefined) return "";
  return `${intensityLabel(e.maxInt)}程度${e.maxIntOver ? "以上" : ""}`;
}

/** 一覧の行・通知の本文に書く「最大予測震度 5弱程度」。無ければ空 */
export function eewMaxIntLine(e: Pick<Eew, "maxInt" | "maxIntOver">): string {
  const t = eewMaxIntText(e);
  return t === "" ? "" : `最大予測震度 ${t}`;
}

/** 気象庁の「震度の色」(配色の指針 表 2-2) と、その上に置く字の色 */
export const INTENSITY_COLORS: Record<string, { bg: string; fg: string }> = {
  "7": { bg: "rgb(180 0 104)", fg: "#fff" },
  "6+": { bg: "rgb(165 0 33)", fg: "#fff" },
  "6-": { bg: "rgb(255 40 0)", fg: "#fff" },
  "5+": { bg: "rgb(255 153 0)", fg: "#000" },
  "5-": { bg: "rgb(255 230 0)", fg: "#000" },
  "5-?": { bg: "rgb(255 230 0)", fg: "#000" },
  "4": { bg: "rgb(250 230 150)", fg: "#000" },
  "3": { bg: "rgb(0 65 255)", fg: "#fff" },
  "2": { bg: "rgb(0 170 255)", fg: "#000" },
  "1": { bg: "rgb(242 242 255)", fg: "#000" },
};

/**
 * 長周期地震動階級の色。気象庁の配色の指針に長周期地震動階級の表は無いので、表 2-1 (数値が高くなるほど
 * 危険度が増す情報) の基本配色の上から 4 つを、階級 4 から順に当てた (自分で決めた割り当て)
 */
export const LG_COLORS: Record<string, { bg: string; fg: string }> = {
  "4": { bg: "rgb(180 0 104)", fg: "#fff" },
  "3": { bg: "rgb(255 40 0)", fg: "#fff" },
  "2": { bg: "rgb(255 153 0)", fg: "#000" },
  "1": { bg: "rgb(250 245 0)", fg: "#000" },
};

/** 気象庁の「津波の色」(同じ指針の表 1-2)。津波予報は指針に無いので自分で決めた青系 */
export const TSUNAMI_COLORS: Record<string, { bg: string; fg: string }> = {
  major: { bg: "rgb(200 0 255)", fg: "#fff" },
  warning: { bg: "rgb(255 40 0)", fg: "#fff" },
  watch: { bg: "rgb(250 245 0)", fg: "#000" },
  forecast: { bg: "rgb(120 160 220)", fg: "#000" },
  none: { bg: "rgb(200 200 203)", fg: "#000" },
};

/**
 * 噴火警報・予報の色 (同じ指針の表 1-2)。段 (`volcanoLevel`) ごとに、5 は 200,0,255、4 は 255,40,0、
 * 3 は 255,170,0、2 は 250,245,0、1 は 242,242,255
 */
export const VOLCANO_COLORS: Record<number, { bg: string; fg: string }> = {
  5: { bg: "rgb(200 0 255)", fg: "#fff" },
  4: { bg: "rgb(255 40 0)", fg: "#fff" },
  3: { bg: "rgb(255 170 0)", fg: "#000" },
  2: { bg: "rgb(250 245 0)", fg: "#000" },
  1: { bg: "rgb(242 242 255)", fg: "#000" },
};

/**
 * 気象警報・注意報の段の色。配色の指針 (令和 2 年 7 月の一部改訂) の表 1-1 の警戒レベルの列
 * (5 相当 特別警報 12,0,12・4 相当 土砂災害警戒情報 170,0,170・3 相当 警報 255,40,0・2 注意報 242,231,0・
 * 発表なし 200,200,203)。指針は危険警報の名前でまだ書き直されていないので、レベル 4 の色を危険警報に当てた。
 * 気象庁ホームページの警報の地図も同じ色 (2026-11-14 に確かめた)。指定河川洪水予報も同じ表で同じ 4 色
 */
export const WARNING_COLORS: Record<number, { bg: string; fg: string }> = {
  5: { bg: "rgb(12 0 12)", fg: "#fff" },
  4: { bg: "rgb(170 0 170)", fg: "#fff" },
  3: { bg: "rgb(255 40 0)", fg: "#fff" },
  2: { bg: "rgb(242 231 0)", fg: "#000" },
  0: { bg: "rgb(200 200 203)", fg: "#000" },
};

/** 「レベル３大雨警報」の全角の数字を半角に (画面の字の幅をそろえる。名前はそのまま) */
export const kindText = (name: string) =>
  name.replace(/[０-９]/g, (c) =>
    String.fromCharCode(c.charCodeAt(0) - 0xfee0),
  );

/** 水位 (m)。電文と同じ小数 2 桁。値の無いもの (欠測など) は「—」 */
export const waterLevelText = (m: number | undefined) =>
  m === undefined ? "—" : `${m.toFixed(2)} m`;

/**
 * 気象の報のタイトル。台風は電文のタイトルがどれも「台風解析・予報情報」なので、台風番号と名前にする
 * (「台風第 32 号 CEMPAKA」。番号の上 2 桁は年)
 */
export function weatherTitle(
  w: Pick<WeatherInfo, "title" | "typhoon">,
): string {
  const t = w.typhoon;
  if (!t?.number && !t?.name) return w.title;
  const no = t.number ? `台風第 ${Number(t.number.slice(2))} 号` : "台風";
  return t.name ? `${no} ${t.name}` : no;
}

/**
 * 火山の種類の名前を短くする (「レベル３（入山規制）」→「レベル3 入山規制」)。
 * 全角の数字を半角に、終わりの全角の括弧を空白に替える
 */
export const volcanoKindText = (kind: string) =>
  kindText(kind)
    .replace(/（([^（）]*)）$/, " $1")
    .trim();

/** 日本時間の暦日 (`YYYY-MM-DD`) */
export const jstDate = (ms: number) =>
  new Date(ms + 9 * 60 * 60_000).toISOString().slice(0, 10);
