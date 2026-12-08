/**
 * Wolfx Open API の気象庁の緊急地震速報 (jma_eew)・地震情報の一覧 (jma_eqlist)・南海トラフ地震臨時情報など
 * (jma_special_eq)・津波の警報・注意報・予報 (jma_tsunami) を読む。
 *
 * 仕様: Wolfx Open API 利用ガイド (https://wolfx.jp/docs/open-api) の「気象庁 緊急地震速報 JSON API」の
 * 項目の一覧と公式の応答の例 (https://wolfx.jp/examples/jma_eew/)、WebSocket の説明 (https://wolfx.jp/docs/websocket)。
 * 日本語の文書が正で、英語の文書は 2026-11-25 まで `WarnArea[].Type` を違って書いていた。
 *
 * **原文 (`OriginalText`) は読まない・残さない** (中身は気象庁の電文で、Wolfx の規約の五条で気象庁の条件に従う。配り直してよいと確かめられない。docs/design.md の 5 章)。
 * 最大予測震度 (`MaxIntensity`) と地域ごとの予測震度 (`WarnArea[].Shindo1` が上限、`Shindo2` が下限) は、
 * 気象庁の値をそのまま読む。到達予測時刻 (`Time`・`Arrive`) は読まない (docs/design.md の 5 章)。
 */

import {
  type Intensity,
  isIntensity,
  type ObservedIntensity,
  type PredictedArea,
  type QuakeKind,
  type QuakeReport,
  type Status,
  type TsunamiArea,
} from "#lib/model.ts";
import { jstToIso } from "#lib/server/time.ts";

import { STATUS, tsunamiGrade } from "./jma-xml.ts";
import type { EewReport, Normalized, QuakeIncoming } from "./types.ts";

type Json = Record<string, unknown>;
const obj = (v: unknown): Json =>
  typeof v === "object" && v !== null && !Array.isArray(v) ? (v as Json) : {};
const str = (v: unknown) => (typeof v === "string" && v !== "" ? v : undefined);
const num = (v: unknown) =>
  typeof v === "number" && Number.isFinite(v) ? v : undefined;

export type WolfxMessage =
  | { type: "heartbeat" }
  | { type: "pong" }
  | { type: "eew"; report: EewReport; key: string }
  | { type: "unknown" };

/** `WarnArea` のうち、`keep` に合う地域の名前 (`Chiiki`) */
const names = (v: unknown, keep: (a: Json) => boolean): string[] =>
  (Array.isArray(v) ? v : [])
    .map(obj)
    .filter(keep)
    .map((a) => str(a.Chiiki))
    .filter((n): n is string => n !== undefined);

/**
 * 警報の地域か (`WarnArea[].Type`)。実際の JSON と公式の例は `警報`・`予報` で来る
 * (日本語の文書もそう書く)。英語の文書は 2026-11-25 まで `Warning`・`Forecast` と書いていたので、そちらも受ける
 */
const isWarningArea = (a: Json) => a.Type === "警報" || a.Type === "Warning";

/**
 * 予測震度の 1 つの値 (「5弱」「5-」「４」)。「不明」や読めない値は undefined。文書には無いが、
 * 「5弱以上」のように「以上」が付いて来たら `over` にする (気象庁の「〜程度以上」)。AXIS も同じ読み方 (axis-json.ts)
 */
export function predicted(
  v: unknown,
): { int: Intensity; over: boolean } | undefined {
  const s = str(v)?.normalize("NFKC").trim();
  if (s === undefined) return undefined;
  const over = s.endsWith("以上");
  const int = wolfxShindo(over ? s.slice(0, -2) : s);
  return int !== undefined && isIntensity(int) ? { int, over } : undefined;
}

/** `WarnArea` の地域ごとの予測震度。上限 (`Shindo1`) が読めない地域は除く */
function predictedAreas(v: unknown): PredictedArea[] {
  const out: PredictedArea[] = [];
  for (const a of (Array.isArray(v) ? v : []).map(obj)) {
    const name = str(a.Chiiki);
    const upper = predicted(a.Shindo1);
    if (!name || !upper) continue;
    const lower = predicted(a.Shindo2)?.int;
    out.push({
      name,
      upper: upper.int,
      ...(lower !== undefined && lower !== upper.int ? { lower } : {}),
      ...(upper.over ? { over: true } : {}),
    });
  }
  return out;
}

/** WebSocket の 1 通 (または HTTP の jma_eew.json) を読む */
export function parseWolfx(value: unknown): WolfxMessage {
  const o = obj(value);
  if (o.type === "heartbeat") return { type: "heartbeat" };
  if (o.type === "pong") return { type: "pong" };
  // HTTP の jma_eew.json には type が無い
  if (o.type !== undefined && o.type !== "jma_eew") return { type: "unknown" };
  const eventId = str(o.EventID);
  const serial = num(o.Serial);
  const issuedAt = jstToIso(o.AnnouncedTime);
  if (!eventId || serial === undefined || !issuedAt) return { type: "unknown" };
  const issueStatus = STATUS[str(obj(o.Issue).Status) ?? ""] ?? "normal";
  const name = str(o.Hypocenter);
  const depth = num(o.Depth);
  // Magunitude は古い綴りで、同じ値 (いずれ無くなる)
  const magnitude = num(o.Magnitude) ?? num(o.Magunitude);
  // レベル法 (最大予測震度だけの速報) は震源が地方の名前だけで、M は 0、深さは 10 km の仮の値。
  // 仮定震源要素は M が 1.0、深さが 10 km の決まった値。M が 0 なのは値が無いときの互換の値
  // (Wolfx の文書、2026-11-15)。どれも実際の値ではないので、M と深さを持たない
  const level = str(o.CodeType)?.includes("最大予測震度のみ") === true;
  const assumed = o.isAssumption === true || level;
  const placeholder = assumed || magnitude === 0;
  const report: EewReport = {
    source: "wolfx",
    eventId,
    serial,
    issuedAt,
    kind: o.isWarn === true ? "warning" : "forecast",
    final: o.isFinal === true,
    cancelled: o.isCancel === true,
    status: o.isTraining === true ? "training" : issueStatus,
    assumed,
    originTime: jstToIso(o.OriginTime),
    hypocenter: name
      ? {
          name,
          lat: num(o.Latitude),
          lon: num(o.Longitude),
          depthKm:
            !placeholder && depth !== undefined && depth >= 0
              ? depth
              : undefined,
        }
      : undefined,
    magnitude: placeholder ? undefined : magnitude,
    warnAreas: names(o.WarnArea, isWarningArea),
    // 予報の地域も含めた全部の名前。通知の「住んでいる地域と現在地」の判定に使う
    areas: names(o.WarnArea, () => true),
  };
  const max = predicted(o.MaxIntensity);
  if (max) {
    report.maxInt = max.int;
    if (max.over) report.maxIntOver = true;
  }
  const areaInts = predictedAreas(o.WarnArea);
  if (areaInts.length > 0) report.areaInts = areaInts;
  return {
    type: "eew",
    report,
    key: `${eventId}-${serial}${report.cancelled ? "-cancel" : ""}`,
  };
}

/**
 * 地震情報の一覧 (jma_eqlist) の 1 件の見出し (`Title`)。気象庁ホームページの地震情報の一覧と
 * 同じ見出しで来る。分からない見出しは「その他」にする
 */
const EQ_KINDS: Record<string, QuakeKind> = {
  震度速報: "scale",
  震源に関する情報: "hypocenter",
  "震源・震度情報": "detail",
  "震源・震度に関する情報": "detail",
  遠地地震に関する情報: "foreign",
  顕著な地震の震源要素更新のお知らせ: "update",
};

/** 「5弱」「5-」「５－」などを気象庁の XML の書き方 (`5-`) にする。読めなければ undefined */
export function wolfxShindo(v: unknown): ObservedIntensity | undefined {
  const s = str(v)
    ?.normalize("NFKC")
    .replace(/弱|−|－|ー/g, "-")
    .replace(/強/g, "+")
    .trim();
  return isIntensity(s) ? s : undefined;
}

/** 数字の文字列 (「3.4」「-12.5」) を数に。読めなければ undefined */
const decimal = (v: unknown) => {
  const s = str(v)?.normalize("NFKC").trim();
  return s !== undefined && /^-?\d+(\.\d+)?$/.test(s) ? Number(s) : undefined;
};

/** 「40km」「ごく浅い」。読めなければ undefined */
function depthOf(v: unknown) {
  const s = str(v)?.normalize("NFKC").trim();
  if (s === "ごく浅い") return 0;
  const m = s === undefined ? null : /^(\d+)\s*km$/i.exec(s);
  return m ? Number(m[1]) : undefined;
}

export interface WolfxQuake {
  /** 情報源の中での重複の除去の鍵。地震識別番号と中身の要約 (続報で中身が変われば別の鍵になる) */
  key: string;
  item: QuakeIncoming;
}

/**
 * 地震情報の一覧 (jma_eqlist) を読む。一覧は気象庁の最新の 50 件 (`No1`〜`No50`、新しい順) を
 * 毎回まるごと持ち、1 件は 1 つの地震のいまの姿 (続報が出ると同じ地震の行が書き換わる)。
 *
 * - 発表の時刻が無いので、受けた時刻 (`receivedAt`) を報の時刻にする
 * - 地震識別番号 (`EventID`) は文書の項目の一覧に無いが、実際の JSON にある (2026-11-16 に確かめた)。
 *   あれば使い、無ければ発生の時刻で結ぶ (store.ts)
 * - 訓練・試験の印が無いので、P2P の 551 と同じく本番 (`normal`) として持つ
 *
 * 古い順に並べて返す (store に古い順に入れるため)。
 */
export function parseWolfxEqlist(
  value: unknown,
  receivedAt: string,
): WolfxQuake[] {
  const o = obj(value);
  const out: WolfxQuake[] = [];
  for (let i = 50; i >= 1; i--) {
    const e = obj(o[`No${i}`]);
    const originTime = jstToIso(e.time_full) ?? jstToIso(e.time);
    if (!originTime) continue;
    const title = str(e.Title) ?? "";
    const name = str(e.location);
    const lat = decimal(e.latitude);
    const lon = decimal(e.longitude);
    const located = lat !== undefined && lon !== undefined;
    const info = str(e.info);
    const report: QuakeReport = {
      kind: EQ_KINDS[title] ?? "other",
      source: "wolfx",
      infoType: "発表",
      reportedAt: receivedAt,
      originTime,
      hypocenter: name
        ? {
            name,
            lat: located ? lat : undefined,
            lon: located ? lon : undefined,
            depthKm: depthOf(e.depth),
          }
        : undefined,
      magnitude: decimal(e.magnitude),
      maxInt: wolfxShindo(e.shindo),
      areas: [],
      stations: [],
      comments: info ? [info] : [],
    };
    const eventId = str(e.EventID);
    // 中身が前と同じ行は鍵も同じになり、もう受けた鍵として捨てられる
    const digest = Bun.hash(
      JSON.stringify([
        title,
        originTime,
        name,
        e.magnitude,
        e.shindo,
        e.depth,
        e.latitude,
        e.longitude,
        info,
      ]),
    ).toString(16);
    out.push({
      key: `eqlist-${eventId ?? originTime}-${digest}`,
      item: { type: "quake", eventId, status: "normal", report },
    });
  }
  return out;
}

/** 南海トラフ・北海道・三陸沖の情報の電文の種別 (`jma_special_eq` の `reports[].product`) */
const SPECIAL_PRODUCTS = ["VYSE50", "VYSE51", "VYSE52", "VYSE60"] as const;
type SpecialProduct = (typeof SPECIAL_PRODUCTS)[number];
const isSpecialProduct = (v: unknown): v is SpecialProduct =>
  (SPECIAL_PRODUCTS as readonly unknown[]).includes(v);

const SPECIAL_INFO_TYPE = {
  issued: "発表",
  corrected: "訂正",
  cancelled: "取消",
} as const;
/** 報の `status` を発表・訂正・取消に。知らない値は「発表」 */
const infoTypeOf = (v: unknown) =>
  SPECIAL_INFO_TYPE[str(v) as keyof typeof SPECIAL_INFO_TYPE] ?? "発表";

/** 訓練・試験の印が無いので、タイトルに「訓練」「試験」とあるものをそう扱う */
const statusOfTitle = (title: string): Status =>
  title.includes("訓練")
    ? "training"
    : title.includes("試験")
      ? "test"
      : "normal";

/** 文字列の並び (`eventIds`)。文字列でないものは外す */
const strings = (v: unknown): string[] =>
  (Array.isArray(v) ? v : [])
    .map(str)
    .filter((s): s is string => s !== undefined);

export interface WolfxAdvisory {
  /** 情報源の中での重複の除去の鍵。電文の種別・Wolfx の報告の ID・状態 */
  key: string;
  item: Extract<Normalized, { type: "advisory" }>;
}

/**
 * 南海トラフ地震臨時情報など (jma_special_eq) を読む。気象庁 XML の VYSE50・51・52・60 の予備
 * (docs/design.md の 2.2 の「お知らせ」)。電文の種別ごとに、いちばん新しい報だけが来る。
 *
 * - お知らせの id は気象庁 XML と同じ `<種別>-<地震識別番号>` にし、XML と同じ報なら 1 つにまとめる (merge.ts)
 * - 見出し (Headline) は来ないので空にする。通知の本文は本文の最初の段落にする (notify.ts)
 * - 訓練・試験の印は無い。タイトルに「訓練」「試験」とあるものは、そう扱う (本番として知らせないため)。
 *   本文の語では決めない (本番の解説の文に「訓練」の語が出ても、知らせなくならないように)
 * - 補足 (`notice`。取消の説明など) は本文の後ろに、次の発表の予定 (`next`) はそのまま持つ。
 *   参考解説 (`appendices`) は気象庁 XML の Appendix と同じく読まない
 */
export function parseWolfxSpecialEq(value: unknown): WolfxAdvisory[] {
  const o = obj(value);
  const out: WolfxAdvisory[] = [];
  for (const r of (Array.isArray(o.reports) ? o.reports : []).map(obj)) {
    const code = r.product;
    if (!isSpecialProduct(code)) continue;
    const reportedAt = str(r.time);
    if (!reportedAt || !Number.isFinite(Date.parse(reportedAt))) continue;
    const infoType = infoTypeOf(r.status);
    const eventId = strings(r.eventIds)[0] ?? reportedAt;
    const title = str(r.title) ?? str(r.kind) ?? code;
    const text = [str(r.text), str(r.notice)].filter(Boolean).join("\n\n");
    out.push({
      key: `special-${code}-${str(r.id) ?? reportedAt}-${infoType}`,
      item: {
        type: "advisory",
        advisory: {
          id: `${code}-${eventId}`,
          code,
          source: "wolfx",
          eventId,
          title,
          serialName: str(r.label),
          status: statusOfTitle(title),
          infoType,
          reportedAt,
          headline: "",
          text,
          next: str(r.next),
        },
      },
    });
  }
  return out;
}

/**
 * 津波警報等の種類のコード (`areas[].kind`) の名前。気象庁のコード表の「津波警報等」の種類のうち、
 * Wolfx の `level` と照らせる名前だけを持つ。知らないコードは `level` の名前にする
 */
const TSUNAMI_KIND_NAMES: Record<string, string> = {
  "00": "津波なし",
  "50": "警報解除",
  "51": "津波警報",
  "52": "大津波警報",
  "53": "大津波警報：発表",
  "60": "津波注意報解除",
  "62": "津波注意報",
  "71": "津波予報（若干の海面変動）",
  "72": "津波予報（若干の海面変動）",
  "73": "津波予報（若干の海面変動）",
};
const TSUNAMI_LEVEL_NAMES: Record<string, string> = {
  major_warning: "大津波警報",
  warning: "津波警報",
  advisory: "津波注意報",
  forecast: "津波予報",
  cleared: "解除",
  none: "津波なし",
};

export interface WolfxTsunami {
  /** 情報源の中での重複の除去の鍵。Wolfx の報告の ID と、予報区の中身の要約 */
  key: string;
  item: Extract<Normalized, { type: "tsunami" }>;
}

/**
 * 気象庁の津波情報 (jma_tsunami) を読む。P2P地震情報の 552 の予備 (docs/design.md の 2.2 の「津波」)。
 * 中身はいちばん新しい VTSE41 (津波警報・注意報・予報) の全国の予報区。
 *
 * - **Wolfx が独自に決めた値 (`status`・`reason`・`trusted`・`validUntil`・`lastKnown`) は読まない・見せない。**
 *   使うのは報 (`report`) と、予報区の公式の分類 (`kind`・`level`) と高さの文 (`maxWave.text`) と第 1 波の時刻・状態だけ
 * - 予報区の並びが空の発表は捨てる。Wolfx は気象庁の有効期限が過ぎると、同じ報の予報区を空にして送る (expired)。
 *   空でも安全を意味しないので、「終わった」として取り込まない
 * - 観測 (`observations`。VTSE51・52) と本文 (`text`・`comments`) は読まない (気象庁 XML で受ける)
 * - 訓練・試験の印は無い。タイトルに「訓練」「試験」とあるものは、そう扱う
 * - `report.status` の値の一覧は、文書の津波の節に無い (2026-11-28 に確かめた)。`jma_special_eq` と同じ語 (`issued`・`corrected`・`cancelled`) と見て読み、
 *   知らない値は「発表」にする。知らない形の取消は予報区が空で届くので、上の決まりで捨てる (取消は P2P と気象庁 XML でも受ける)
 */
export function parseWolfxTsunami(value: unknown): WolfxTsunami[] {
  const o = obj(value);
  const r = obj(o.report);
  if (r.product !== "VTSE41") return [];
  const reportedAt = str(r.time);
  if (!reportedAt || !Number.isFinite(Date.parse(reportedAt))) return [];
  const infoType = infoTypeOf(r.status);
  const areas = (Array.isArray(o.areas) ? o.areas : [])
    .map(obj)
    .flatMap((a): TsunamiArea[] => {
      const name = str(a.name);
      if (!name) return [];
      const kind = str(a.kind);
      const kindName =
        (kind && TSUNAMI_KIND_NAMES[kind]) ??
        TSUNAMI_LEVEL_NAMES[str(a.level) ?? ""] ??
        "";
      const first = obj(a.firstWave);
      const max = obj(a.maxWave);
      const condition = str(first.condition);
      return [
        {
          code: str(a.code),
          name,
          grade: tsunamiGrade(kind, kindName),
          kindName,
          immediate: condition === "ただちに津波来襲と予測" || undefined,
          arrivalTime: str(first.time),
          condition,
          maxHeightText: str(max.text) ?? str(max.condition),
        },
      ];
    });
  if (infoType !== "取消" && areas.length === 0) return [];
  const title = str(r.title) ?? "";
  const digest = Bun.hash(JSON.stringify([infoType, areas])).toString(16);
  return [
    {
      key: `tsunami-${str(r.id) ?? reportedAt}-${digest}`,
      item: {
        type: "tsunami",
        report: {
          code: "VTSE41",
          source: "wolfx",
          eventIds: strings(r.eventIds),
          status: statusOfTitle(title),
          infoType,
          reportedAt,
          areas: infoType === "取消" ? [] : areas,
          observations: [],
        },
      },
    },
  ];
}
