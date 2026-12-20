/**
 * 1 つの府県予報区に、いま出ている気象警報・注意報 (Svelte 版の `WarningDetail`)。種類ごとに対象の市町村等を並べ、
 * 現象ごとの見出しは電文の文のまま出す (警報を自分で作らない。docs/design.md の 5 章)
 */
import { jstFull, kindText } from "#lib/format.ts";
import {
  type OfficeWarnings,
  WARNING_PHENOMENON,
  type WarningOutlook,
} from "#lib/model.ts";
import { BOSAI_NOTE } from "#lib/notice.ts";

import { type Child, h } from "../h.ts";
import { warningLevel } from "../parts/labels.ts";

import { outlookSection } from "./outlook.ts";
import { memo, region } from "./region.ts";

export interface WarningDetailProps {
  o: OfficeWarnings;
  /** この府県予報区の早期注意情報 (警報級の可能性)。あれば最後に出す */
  outlooks?: WarningOutlook[];
  now?: number;
  /** 住んでいる地域の一次細分区域 */
  home?: string | null;
}

function body(o: OfficeWarnings): Child[] {
  return [
    h(
      "header",
      null,
      h("h1", { id: "detail-title" }, `${o.office.name}の警報・注意報`),
      h("p", { class: "small muted" }, `${jstFull(o.reportedAt)} 更新`),
    ),
    o.bosai && h("p", { class: "small" }, BOSAI_NOTE),
    h(
      "section",
      null,
      h("h2", null, "出ている警報・注意報"),
      h(
        "ul",
        { class: "plain small stack" },
        o.kinds.map((k) =>
          h(
            "li",
            { class: "kind" },
            warningLevel({ level: k.level, label: kindText(k.name) }),
            h(
              "span",
              { class: "muted" },
              k.areas.map((a) => a.name).join("、"),
            ),
          ),
        ),
      ),
    ),
    o.headlines.map((x) =>
      h(
        "section",
        null,
        h("h2", null, WARNING_PHENOMENON[x.code]),
        h("p", { class: "small muted" }, `${jstFull(x.reportedAt)} 発表`),
        h("p", { class: "small pre-line" }, x.text),
      ),
    ),
  ];
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ */
export function warningDetail(props: () => WarningDetailProps): HTMLDivElement {
  const o = memo(() => props().o);
  const hasOutlooks = memo(() => (props().outlooks ?? []).length > 0);
  return h(
    "div",
    { class: "detail stack c-warning" },
    region(() => body(o.value)),
    region(() =>
      hasOutlooks.value
        ? outlookSection(() => {
            const p = props();
            return {
              outlooks: p.outlooks ?? [],
              now: p.now ?? 0,
              home: p.home ?? null,
            };
          })
        : null,
    ),
  );
}
