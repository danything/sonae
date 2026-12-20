/**
 * 地震の詳しい内容 (Svelte 版の `QuakeDetail`)。節は見出しと余白で分け、囲まない
 */
import {
  depthText,
  jst,
  jstFull,
  magnitudeText,
  quakeName,
  SOURCE_LABEL,
  STATUS_LABEL,
} from "#lib/format.ts";
import {
  type AreaIntensity,
  INTENSITIES,
  LG_CLASSES,
  lgWords,
  type LongPeriod,
  type ObservedIntensity,
  type Quake,
  type StationIntensity,
  UNRECEIVED,
} from "#lib/model.ts";

import { type Child, h } from "../h.ts";
import { icon } from "../icon.ts";
import { intensity, lgClass } from "../parts/labels.ts";

import { memo, region } from "./region.ts";

export interface QuakeDetailProps {
  q: Quake;
  lp?: LongPeriod | null;
  /** 地図に置けなかった (位置の表に無い) 観測点の名前。地図がまだ置いていなければ無し */
  unplaced?: string[];
}

/** 震度の大きい順 (震度5弱以上未入電は震度5強と震度5弱の間) に、地域 (または観測点) の名前を束ねる */
function byIntensity<T extends AreaIntensity | StationIntensity>(items: T[]) {
  const order: ObservedIntensity[] = [...INTENSITIES].reverse();
  order.splice(order.indexOf("5-"), 0, UNRECEIVED);
  return order
    .map((int) => ({ int, items: items.filter((x) => x.int === int) }))
    .filter((g) => g.items.length > 0);
}

/** 長周期地震動階級の大きい順 (階級 1 以上だけ) に、地域・観測点を束ねる */
function byLg<T extends { lg: string }>(items: T[]) {
  return [...LG_CLASSES]
    .reverse()
    .filter((c) => c !== "0")
    .map((lg) => ({ lg, items: items.filter((x) => x.lg === lg) }))
    .filter((g) => g.items.length > 0);
}

const KIND: Record<string, string> = {
  scale: "震度速報",
  hypocenter: "震源に関する情報",
  detail: "震源・震度に関する情報",
  update: "震源要素更新のお知らせ",
  foreign: "遠地地震に関する情報",
  other: "その他の情報",
};

function longPeriod(lp: LongPeriod): HTMLElement {
  const lgAreas = byLg(lp.areas);
  const lgStations = byLg(lp.stations);
  // 長周期地震動に関する観測情報 (VXSE62)。震度とは別の尺度で、高層ビルの高い階の揺れ
  return h(
    "section",
    { "data-testid": "long-period" },
    h("h2", null, "長周期地震動"),
    h(
      "p",
      { class: "small muted" },
      `${
        lp.maxLg === "0"
          ? "階級 1 以上の観測はありません"
          : `最大 長周期地震動階級${lp.maxLg} (${lgWords(lp.maxLg)})`
      }・${jst(lp.reportedAt)} 発表${lp.serial ? `・第 ${lp.serial} 報` : ""}`,
    ),
    lp.cancelled &&
      h("p", { class: "tags" }, h("span", { class: "tag error" }, "取消")),
    lp.headline && h("p", { class: "small" }, lp.headline),
    lgAreas.length > 0 &&
      h(
        "dl",
        { class: "ints" },
        lgAreas.map((g) => [
          h("dt", null, lgClass({ lg: g.lg })),
          h("dd", { class: "small" }, g.items.map((a) => a.name).join("、")),
        ]),
      ),
    // 畳まない (観測点の震度と同じ。スクロールすれば読める)
    lgStations.length > 0 && [
      h(
        "h3",
        { class: "sub" },
        `観測点の長周期地震動階級 (${lp.stations.length} 点)`,
      ),
      h(
        "dl",
        { class: "ints" },
        lgStations.map((g) => [
          h("dt", null, lgClass({ lg: g.lg })),
          h(
            "dd",
            { class: "small" },
            g.items
              .map((s) =>
                s.sva === undefined ? s.name : `${s.name} (${s.sva} cm/s)`,
              )
              .join("、"),
          ),
        ]),
      ),
      h(
        "p",
        { class: "tiny muted" },
        "括弧は絶対速度応答スペクトルの最大値 (周期 1.6〜7.8 秒)",
      ),
    ],
    lp.url &&
      h(
        "p",
        { class: "small lp-link" },
        h(
          "a",
          {
            class: "ext",
            href: lp.url,
            target: "_blank",
            rel: "noopener noreferrer",
          },
          "気象庁の観測情報のページ (波形・スペクトル)",
          icon("external-link", 0.875),
        ),
      ),
  );
}

function body(
  q: Quake,
  lp: LongPeriod | null | undefined,
  unplaced: string[] | undefined,
): Child[] {
  const areas = byIntensity(q.areas);
  const stations = byIntensity(q.stations);
  // 事実は控えた字を「・」でつなぐ (バッジにしない)
  const facts = [
    `${jstFull(q.originTime)} 頃 発生`,
    magnitudeText(q),
    `深さ ${depthText(q.hypocenter)}`,
    q.foreign ? "遠地地震" : "",
    STATUS_LABEL[q.status],
  ].filter(Boolean);
  return [
    h(
      "header",
      { class: "head" },
      intensity({ int: q.maxInt, size: "lg" }),
      h(
        "div",
        { class: "grow" },
        h("h1", { id: "detail-title" }, quakeName(q)),
        h("p", { class: "small muted" }, facts.join("・")),
        // 震度とは別の情報源から震源を補ったとき (気象庁の XML が来るまで)
        q.hypocenterSource &&
          h(
            "p",
            { class: "small muted", "data-testid": "hypocenter-source" },
            `震源・M・深さは ${SOURCE_LABEL[q.hypocenterSource]}、震度は ${SOURCE_LABEL.p2p}の速報です`,
          ),
        (q.cancelled || q.provisional) &&
          h(
            "p",
            { class: "tags" },
            q.cancelled && h("span", { class: "tag error" }, "取消"),
            q.provisional && [
              " ",
              h("span", { class: "tag info" }, "速報 (気象庁の XML はまだ)"),
            ],
          ),
      ),
    ),
    q.comments.map((c) => h("p", { class: "small" }, c)),
    areas.length > 0 &&
      h(
        "section",
        null,
        h("h2", null, "各地域の震度"),
        h(
          "dl",
          { class: "ints" },
          areas.map((g) => [
            h("dt", null, intensity({ int: g.int, size: "sm" })),
            h("dd", { class: "small" }, g.items.map((a) => a.name).join("、")),
          ]),
        ),
      ),
    lp && longPeriod(lp),
    // 畳まない。多くてもスクロールすれば読める (畳むと押す手間が増えるだけ)
    stations.length > 0 &&
      h(
        "section",
        null,
        h("h2", null, `観測点の震度 (${q.stations.length} 点)`),
        h(
          "dl",
          { class: "ints" },
          stations.map((g) => [
            h("dt", null, intensity({ int: g.int, size: "sm" })),
            h("dd", { class: "small" }, g.items.map((s) => s.name).join("、")),
          ]),
        ),
        unplaced &&
          unplaced.length > 0 &&
          h(
            "p",
            { class: "small muted" },
            `地図に出していない観測点 (${unplaced.length} 点。位置の表にありません): ${unplaced.join("、")}`,
          ),
      ),
    h(
      "section",
      null,
      h("h2", null, "発表された情報"),
      h(
        "ol",
        { class: "reports small" },
        q.reports
          .toReversed()
          .map((r) =>
            h(
              "li",
              { class: r.cancelled ? "gone" : undefined },
              `${jst(r.reportedAt)}・${KIND[r.kind] ?? r.kind}${r.infoType === "発表" ? "" : ` (${r.infoType})`}`,
              " ",
              h("span", { class: "muted" }, `・${SOURCE_LABEL[r.source]}`),
              " ",
              r.cancelled && h("span", { class: "tag" }, "取消済み"),
            ),
          ),
      ),
    ),
  ];
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ */
export function quakeDetail(props: () => QuakeDetailProps): HTMLDivElement {
  const q = memo(() => props().q);
  const lp = memo(() => props().lp);
  const unplaced = memo(() => props().unplaced);
  return h(
    "div",
    { class: "detail stack c-quake" },
    region(() => body(q.value, lp.value, unplaced.value)),
  );
}
