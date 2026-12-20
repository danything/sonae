/**
 * 津波の詳しい内容 (Svelte 版の `TsunamiDetail`)。予報区ごとの表と、沿岸・沖合の観測
 */
import { jst } from "#lib/format.ts";
import {
  isTsunamiActive,
  type Tsunami,
  TSUNAMI_ORDER,
  tsunamiAreasSource,
  type TsunamiObservation,
} from "#lib/model.ts";
import { BOSAI_NOTE } from "#lib/notice.ts";

import { type Child, h } from "../h.ts";
import { grade } from "../parts/labels.ts";
import { tsunamiSummary } from "../parts/tsunami-summary.ts";

import { memo, region } from "./region.ts";

export interface TsunamiDetailProps {
  t: Tsunami;
  now: number;
}

function observations(title: string, list: TsunamiObservation[]): Child {
  if (list.length === 0) return null;
  return h(
    "section",
    null,
    h("h2", null, title),
    h(
      "table",
      { class: "small" },
      h(
        "thead",
        null,
        h(
          "tr",
          null,
          h("th", null, "観測点"),
          h("th", null, "第 1 波"),
          h("th", null, "これまでの最大波"),
        ),
      ),
      h(
        "tbody",
        null,
        list.map((o) =>
          h(
            "tr",
            null,
            h("td", null, `${o.station}${o.area ? ` (${o.area})` : ""}`),
            h(
              "td",
              null,
              `${o.arrivalTime ? jst(o.arrivalTime) : "—"} ${o.initial ?? ""}`,
            ),
            h("td", null, o.maxHeightText ?? o.condition ?? "—"),
          ),
        ),
      ),
    ),
  );
}

function rest(t: Tsunami): Child[] {
  const areas = [...t.areas].sort(
    (a, b) => TSUNAMI_ORDER.indexOf(a.grade) - TSUNAMI_ORDER.indexOf(b.grade),
  );
  return [
    // いまの予報区の並びを、地震火山 XML が取れない間に気象庁ホームページの JSON (予備) から受けた津波 (docs/design.md の 2.1)。
    // 前の報を XML で受けていても、いまの状態が予備から来ていれば出す
    tsunamiAreasSource(t) === "jma-bosai-eqvol" &&
      h("p", { class: "small" }, BOSAI_NOTE),
    t.headline && h("p", { class: "small pre-line" }, t.headline),
    areas.length > 0 &&
      h(
        "section",
        null,
        h("h2", null, "津波予報区ごと"),
        h(
          "table",
          { class: "small" },
          h(
            "thead",
            null,
            h(
              "tr",
              null,
              h("th", null, "予報区"),
              h("th", null, "区分"),
              h("th", null, "第 1 波"),
              h("th", null, "予想の高さ"),
            ),
          ),
          h(
            "tbody",
            null,
            areas.map((a) =>
              h(
                "tr",
                null,
                h("td", null, a.name),
                h(
                  "td",
                  null,
                  grade({
                    grade: a.grade,
                    label: a.grade === "none" ? a.kindName : undefined,
                  }),
                ),
                h(
                  "td",
                  null,
                  a.condition ??
                    (a.arrivalTime ? `${jst(a.arrivalTime)} 頃` : "—"),
                ),
                h("td", null, a.maxHeightText ?? "—"),
              ),
            ),
          ),
        ),
      ),
    observations(
      "沿岸の観測",
      t.observations.filter((o) => !o.offshore),
    ),
    observations(
      "沖合の観測",
      t.observations.filter((o) => o.offshore),
    ),
  ];
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ */
export function tsunamiDetail(props: () => TsunamiDetailProps): HTMLDivElement {
  const t = memo(() => props().t);
  // 毎分替わる now からは、出すかどうかだけを読む (替わらなければ描き直さない)
  const shown = memo(() => {
    const x = props().t;
    return isTsunamiActive(x, props().now) || x.cancelled || x.ended;
  });
  return h(
    "div",
    { class: "detail stack c-tsunami" },
    region(() =>
      h("h1", { id: "detail-title" }, `津波 ${jst(t.value.issuedAt)} 発表`),
    ),
    region(() =>
      shown.value
        ? tsunamiSummary({ tsunami: t.value })
        : h("p", { class: "small muted" }, "この津波予報は終わりました。"),
    ),
    region(() => rest(t.value)),
  );
}
