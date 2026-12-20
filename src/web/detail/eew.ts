/**
 * 緊急地震速報の詳しい内容 (Svelte 版の `EewDetail`。振る舞いの説明はそちら)。最大予測震度と地域ごとの予測震度は、
 * 気象庁が電文に載せた値をそのまま出す (docs/design.md の 5 章)。
 *
 * いま出ているもの (`active`) は先頭の箱 (`role="alert"`) に出す。箱は active の間そのまま残し、続報では中身だけ替える
 * (出るときの動きは一度だけ。読み上げソフトには中身が替わるたびに伝わる)
 */
import {
  depthText,
  EEW_DRILL_NOTE,
  eewMaxIntText,
  eewSourceLine,
  jstClock,
  jstFull,
  magnitudeText,
  placeName,
  predictedGroups,
  SOURCE_LABEL,
  STATUS_LABEL,
} from "#lib/format.ts";
import type { Eew } from "#lib/model.ts";
import {
  AXIS_EEW_NOTICE,
  EEW_INT_NOTE,
  EEW_JMA_URL,
  EEW_NOTICE,
} from "#lib/notice.ts";

import { type Child, h } from "../h.ts";
import { icon } from "../icon.ts";
import { type ReadSignal, untrack } from "../signal.ts";

import { memo, region } from "./region.ts";

export interface EewDetailProps {
  e: Eew;
  active?: boolean;
  /** 「強震モニタ」の窓を開く */
  onkmoni: () => void;
}

const sourcesText = (e: Eew) =>
  e.sources.map((s) => SOURCE_LABEL[s]).join("、");

// 訓練・試験は先頭に大きく出すので、ここには並べない (1 つの意味に印は 1 つ)
const factsOf = (e: Eew) =>
  [
    `${jstFull(e.issuedAt)} 発表`,
    `第 ${e.serial} 報${e.final ? " (最終報)" : ""}`,
    sourcesText(e),
  ].filter(Boolean);

function predictedList(e: Eew): HTMLUListElement {
  return h(
    "ul",
    { class: "predicted", "data-testid": "eew-predicted" },
    predictedGroups(e.areaInts ?? []).map((g) =>
      h("li", null, h("span", { class: "label" }, g.text), g.names.join("、")),
    ),
  );
}

/** 訓練・試験の印。?e= のリンクで開いたときも本物と取り違えないよう、先頭に大きく出す */
function drill(e: Eew): Child {
  if (e.status === "normal") return null;
  return h(
    "div",
    { class: "notice drill", "data-testid": "eew-drill" },
    icon("triangle-alert", 1.5),
    " ",
    h(
      "div",
      null,
      h("p", { class: "drill-label" }, STATUS_LABEL[e.status]),
      " ",
      h("p", { class: "small" }, EEW_DRILL_NOTE[e.status]),
    ),
  );
}

/** 箱の中身 */
function nowBody(e: Eew, onkmoni: () => void): Child[] {
  const maxText = eewMaxIntText(e);
  const groups = predictedGroups(e.areaInts ?? []);
  const sourceLine = eewSourceLine(e);
  return [
    h(
      "h1",
      { class: "now-title", id: "detail-title" },
      e.cancelled
        ? "緊急地震速報は取り消されました"
        : e.kind === "warning"
          ? "緊急地震速報 (警報) 強い揺れに警戒"
          : "緊急地震速報 (予報)",
    ),
    !e.cancelled && [
      maxText &&
        h(
          "p",
          { class: "max", "data-testid": "eew-max" },
          h("span", { class: "label" }, "最大予測震度"),
          maxText,
        ),
      e.kind === "warning" &&
        e.warnAreas.length > 0 &&
        h(
          "p",
          { class: "areas" },
          h("span", { class: "label" }, "警報の地域"),
          " ",
          e.warnAreas.join("、"),
        ),
      groups.length > 0 && predictedList(e),
      (sourceLine || e.assumed) &&
        h(
          "p",
          { class: "small" },
          sourceLine,
          e.assumed && [
            " ",
            h(
              "span",
              { class: "tag" },
              "仮定震源 (震源は目安。M と深さは不明)",
            ),
          ],
        ),
    ],
    h(
      "p",
      { class: "tiny" },
      `第 ${e.serial} 報${e.final ? " (最終報)" : ""}・${jstClock(e.issuedAt)} 発表・${sourcesText(e)}`,
    ),
    // 揺れの広がりは、防災科研のリアルタイム震度の画像をそのまま出す「強震モニタ」の窓で見てもらう (docs/design.md 1 章)
    !e.cancelled &&
      h(
        "p",
        { class: "small" },
        h(
          "button",
          {
            type: "button",
            class: "kmoni",
            "aria-haspopup": "dialog",
            onclick: () => onkmoni(),
            "data-testid": "eew-kmoni",
          },
          "強震モニタを開く",
        ),
      ),
  ];
}

/** いま出ている緊急地震速報の箱。active の間は同じ要素のまま、続報で中身と塗りだけ替える */
function nowBox(e: ReadSignal<Eew>, onkmoni: () => void): HTMLElement {
  return h(
    "section",
    {
      class: () => {
        const v = e.value;
        const tone = v.cancelled
          ? "cancelled"
          : v.kind === "warning"
            ? "warning"
            : "forecast";
        return `eew-now ${tone}`;
      },
      role: "alert",
      "aria-live": "assertive",
      "data-testid": "eew-now",
    },
    region(() => nowBody(e.value, onkmoni)),
  );
}

function header(e: Eew): HTMLElement {
  return h(
    "header",
    null,
    h(
      "h1",
      { id: "detail-title" },
      e.cancelled
        ? "緊急地震速報 (取消)"
        : e.kind === "warning"
          ? "緊急地震速報 (警報)"
          : "緊急地震速報 (予報)",
    ),
    " ",
    h("p", { class: "small muted" }, factsOf(e).join("・")),
  );
}

function rest(e: Eew, active: boolean): Child[] {
  const maxText = eewMaxIntText(e);
  const groups = predictedGroups(e.areaInts ?? []);
  const predicted = maxText !== "" || groups.length > 0;
  return [
    h(
      "dl",
      { class: "facts" },
      h("dt", null, "震源"),
      h(
        "dd",
        null,
        `${placeName(e.hypocenter)}${e.assumed ? " (仮定震源。震源は目安)" : ""}`,
      ),
      h("dt", null, "M"),
      h("dd", null, magnitudeText(e)),
      h("dt", null, "深さ"),
      h("dd", null, depthText(e.hypocenter)),
      h("dt", null, "最大予測震度"),
      h("dd", { "data-testid": "eew-fact-max" }, maxText || "—"),
      h("dt", null, "警報の地域"),
      h("dd", null, e.warnAreas.length > 0 ? e.warnAreas.join("、") : "—"),
      !active &&
        groups.length > 0 && [
          h("dt", null, "予測震度"),
          h("dd", null, predictedList(e)),
        ],
      active && [h("dt", null, "発表"), h("dd", null, factsOf(e).join("・"))],
    ),
    predicted &&
      h(
        "p",
        { class: "small muted", "data-testid": "eew-int-note" },
        `${EEW_INT_NOTE} (`,
        h(
          "a",
          { href: EEW_JMA_URL, target: "_blank", rel: "noopener noreferrer" },
          "気象庁の説明",
        ),
        ")",
      ),
    h("p", { class: "small muted" }, EEW_NOTICE),
    // AXIS から受けた速報には、AXIS が実験のためのサービスであることを添える (docs/design.md の 5 章)
    e.sources.includes("axis") &&
      h(
        "p",
        { class: "small muted", "data-testid": "eew-axis-notice" },
        AXIS_EEW_NOTICE,
      ),
  ];
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ */
export function eewDetail(props: () => EewDetailProps): HTMLDivElement {
  const e = memo(() => props().e);
  const active = memo(() => props().active ?? false);
  const onkmoni = () => untrack(props).onkmoni();
  return h(
    "div",
    { class: "detail stack c-eew" },
    region(() => drill(e.value)),
    region(() => (active.value ? nowBox(e, onkmoni) : header(e.value))),
    region(() => rest(e.value, active.value)),
  );
}
