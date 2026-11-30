/**
 * AXIS (合同会社プリオリス) の WebSocket で受けるものを読む。読むのは緊急地震速報のチャンネル (`eew`) と、気象庁の電文のチャンネル (`jmx-*`。読み方は axis-jmx.ts)。
 *
 * 仕様: AXIS の文書 (https://axis.prioris.jp/docs/stream/subscriber/ と https://axis.prioris.jp/docs/message/format/)。
 * - つながると、まず文字の `hello` が来る。JSON はその後から読む
 * - 1 アカウントの同時接続の上限を超えると、`error: Connection limit exceeded. max=2` のような文字が来る
 * - ほかは `{ "channel": "<チャンネル>", "message": { … } }` の JSON。どのメッセージも `channel` と `message` を持つ
 *
 * `eew` の `message` の中身の形は、ログインしないと見られない文書にあり、確かめられていない。読み方は、公開されている
 * 受信の例 (tests/fixtures/axis/README.md) の形に合わせた。知らない形のものは読まずに、訳をログに出し、原文と訳を残す (axis.ts)。
 *
 * - 最大予測震度 (`Intensity`) と地域ごとの予測震度 (`Forecast[].Intensity` の `From` が下限、`To` が上限) は、
 *   気象庁の値をそのまま読む。到達予測時刻は形に無く、出さない (docs/design.md の 5 章)
 * - 警報の電文 (`Title` が「緊急地震速報（警報）」) の報数 (`Serial`) は警報だけの数え方で、予報の報数と比べられない
 *   (2 つが同じ時刻に別に来る)。そのため `warningTelegram` の印を付け、merge.ts は報数で新旧を決めない
 * - 地域ごとに警報か予報かの区別が形に無いので、警報の地域 (`warnAreas`) は持たない。地域の名前は `areas` に並べ、
 *   警報の地域は同じ地震を Wolfx・P2P から受けたときに埋まる
 */

import { type Intensity, isIntensity, type PredictedArea } from "#lib/model.ts";

import { JMX_CHANNELS, type JmxMessage, parseAxisJmx } from "./axis-jmx.ts";
import type { EewReport } from "./types.ts";
import { wolfxShindo } from "./wolfx-json.ts";

type Json = Record<string, unknown>;
const obj = (v: unknown): Json =>
  typeof v === "object" && v !== null && !Array.isArray(v) ? (v as Json) : {};
const str = (v: unknown) =>
  typeof v === "string" && v.trim() !== "" ? v.trim() : undefined;
/** 数か、数の文字列 (「5.5」) を数に。読めなければ undefined */
const num = (v: unknown) => {
  if (typeof v === "number") return Number.isFinite(v) ? v : undefined;
  const s = str(v)?.normalize("NFKC");
  return s !== undefined && /^-?\d+(\.\d+)?$/.test(s) ? Number(s) : undefined;
};
/** ISO 8601 の時刻 (時差つき) だけを通す */
const time = (v: unknown) => {
  const s = str(v);
  return s !== undefined &&
    /(?:[zZ]|[+-]\d{2}:\d{2})$/.test(s) &&
    Number.isFinite(Date.parse(s))
    ? s
    : undefined;
};

/** つながったときにサーバーが送る文字。これを受けるまで JSON を読まない */
const AXIS_HELLO = "hello";
/** 接続を保つために送る文字 (中身の決まりは無く、文書の受信の例が `hb` を送る) */
export const AXIS_HEARTBEAT = "hb";

export type AxisMessage =
  | { type: "hello" }
  /** こちらが送る heartbeat (`hb`) が返ってきたもの (返さないこともある。何もしない) */
  | { type: "heartbeat" }
  /** サーバーが送るエラーの文字 (`error: Connection limit exceeded. max=2` など) */
  | { type: "error"; text: string }
  | { type: "eew"; report: EewReport; key: string }
  /** 気象庁の電文のチャンネル (`jmx-*`。axis-jmx.ts) */
  | { type: "jmx"; channel: string; message: JmxMessage }
  /** 読まないチャンネル (`channel` の名前だけを持つ) */
  | { type: "other"; channel: string }
  /** 形が違って読めなかった (`why` はログに出し、原文と一緒に残す訳) */
  | { type: "unknown"; why: string };

/**
 * 予測震度の 1 つの値 (「5弱」「5-」「４」)。「不明」や読めない値は undefined。
 * 「〜程度以上」は `To` が `over` か、値に「以上」が付いて来ると見て `over` にする (形が確かめられていないため両方を受ける)
 */
function predicted(v: unknown): { int: Intensity; over: boolean } | undefined {
  const s = str(v)?.normalize("NFKC");
  if (s === undefined) return undefined;
  const over = s.endsWith("以上");
  const int = wolfxShindo(over ? s.slice(0, -2) : s);
  return int !== undefined && isIntensity(int) ? { int, over } : undefined;
}

/** `Forecast[]` の地域ごとの予測震度。上限 (`To`) が読めない地域は除く (`over` なら下限 `From` を上限にする) */
function predictedAreas(list: unknown[]): PredictedArea[] {
  const out: PredictedArea[] = [];
  for (const a of list.map(obj)) {
    const name = str(a.Name);
    const i = obj(a.Intensity);
    const from = predicted(i.From);
    const toOver = str(i.To)?.toLowerCase() === "over";
    const to = toOver ? from : predicted(i.To);
    if (!name || !to) continue;
    const over = toOver || to.over;
    const lower = from?.int;
    out.push({
      name,
      upper: to.int,
      ...(lower !== undefined && lower !== to.int ? { lower } : {}),
      ...(over ? { over: true } : {}),
    });
  }
  return out;
}

/** 「40km」「ごく浅い」。読めなければ undefined */
function depthOf(v: unknown) {
  const s = str(v)?.normalize("NFKC");
  if (s === "ごく浅い") return 0;
  const m = s === undefined ? null : /^(\d+(?:\.\d+)?)\s*km$/i.exec(s);
  return m ? Number(m[1]) : undefined;
}

/** `eew` チャンネルの `message` を読む */
export function parseAxisEew(value: unknown): AxisMessage {
  const o = obj(value);
  const title = str(o.Title) ?? "";
  const kind = title.includes("警報")
    ? "warning"
    : title.includes("予報")
      ? "forecast"
      : undefined;
  const eventId = str(o.EventID);
  const serial = num(o.Serial);
  const issuedAt = time(o.ReportDateTime);
  if (!kind || !eventId || serial === undefined || !issuedAt)
    return {
      type: "unknown",
      why: "緊急地震速報の形が違います (タイトル・地震識別番号・報数・発表の時刻のどれかが読めません)",
    };
  const flag = obj(o.Flag);
  const h = obj(o.Hypocenter);
  const name = str(h.Name);
  const coord = Array.isArray(h.Coordinate) ? h.Coordinate : [];
  // 並びは [経度, 緯度] (受信の例で、説明の文「北緯35度 東経137.7度」と並びが逆なことを確かめた)
  const lon = num(coord[0]);
  const lat = num(coord[1]);
  const located =
    lat !== undefined &&
    lon !== undefined &&
    Math.abs(lat) <= 90 &&
    Math.abs(lon) <= 180;
  const depth = depthOf(h.Depth);
  const magnitude = num(o.Magnitude);
  // 仮定震源要素 (PLUM 法・レベル法) を示す項目が形に無い。気象庁は仮定震源要素を M1.0・深さ 10km の決まった値で
  // 出すので、その組を仮定震源とみなす。M が 0 なのも値が無いときの値とみなす (どれも実際の値ではないので持たない)。
  // 形の文書を読めていないための仮の決め方。本物の `eew` の形と照らして確かめたら、見直す
  const assumed = magnitude === 1 && depth === 10;
  const placeholder = assumed || magnitude === 0;
  const forecast = Array.isArray(o.Forecast) ? o.Forecast : [];
  const report: EewReport = {
    source: "axis",
    eventId,
    serial,
    issuedAt,
    kind,
    final: flag.is_final === true,
    cancelled: flag.is_cancel === true,
    status: flag.is_training === true ? "training" : "normal",
    assumed,
    originTime: time(o.OriginDateTime),
    hypocenter: name
      ? {
          name,
          lat: located ? lat : undefined,
          lon: located ? lon : undefined,
          depthKm:
            !placeholder && depth !== undefined && depth >= 0
              ? depth
              : undefined,
        }
      : undefined,
    magnitude: placeholder ? undefined : magnitude,
    warnAreas: [],
    areas: forecast
      .map((a) => str(obj(a).Name))
      .filter((n): n is string => n !== undefined),
  };
  if (kind === "warning") report.warningTelegram = true;
  const max = predicted(o.Intensity);
  if (max) {
    report.maxInt = max.int;
    if (max.over) report.maxIntOver = true;
  }
  const areaInts = predictedAreas(forecast);
  if (areaInts.length > 0) report.areaInts = areaInts;
  return {
    type: "eew",
    report,
    key: `${eventId}-${kind}-${serial}${report.cancelled ? "-cancel" : ""}`,
  };
}

/** WebSocket の 1 通を読む。`hello` の前かどうかは呼ぶ側 (axis.ts) が見る */
export function parseAxis(text: string): AxisMessage {
  const t = text.trim();
  if (t === AXIS_HELLO) return { type: "hello" };
  if (t === AXIS_HEARTBEAT) return { type: "heartbeat" };
  if (/^error\b/i.test(t)) return { type: "error", text: t.slice(0, 200) };
  let value: unknown;
  try {
    value = JSON.parse(t);
  } catch {
    return { type: "unknown", why: "JSON ではないものを受けました" };
  }
  const o = obj(value);
  const channel = str(o.channel);
  if (!channel || !("message" in o))
    return {
      type: "unknown",
      why: "channel と message の無いメッセージを受けました",
    };
  if (JMX_CHANNELS.has(channel))
    return { type: "jmx", channel, message: parseAxisJmx(o.message) };
  if (channel !== "eew") return { type: "other", channel };
  return parseAxisEew(o.message);
}
