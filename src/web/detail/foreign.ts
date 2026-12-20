/**
 * 海外の地震の詳しい内容 (Svelte 版の `ForeignDetail`)。まとめた地震のいまの姿と、機関ごとの発表を並べる。
 * 日本への津波は気象庁の情報が正なので、そのことを書く
 */
import { jst, jstFull, SOURCE_LABEL } from "#lib/format.ts";
import type { ForeignQuake, ForeignReport } from "#lib/model.ts";

import { type Child, h } from "../h.ts";

import { memo, region } from "./region.ts";

export interface ForeignDetailProps {
  q: ForeignQuake;
}

const mag = (r: Pick<ForeignReport, "magnitude" | "magType">) =>
  r.magnitude === undefined
    ? "M 不明"
    : `M${r.magnitude.toFixed(1)}${r.magType ? ` (${r.magType})` : ""}`;
const depth = (km: number | undefined) =>
  km === undefined ? "深さ 不明" : `深さ 約 ${Math.round(km)} km`;

function body(q: ForeignQuake): Child[] {
  const facts = [`${jstFull(q.originTime)} 頃 発生`, mag(q), depth(q.depthKm)];
  return [
    h(
      "header",
      null,
      h("h1", { id: "detail-title" }, q.place || "場所は不明"),
      h("p", { class: "small muted" }, facts.join("・")),
      h(
        "p",
        { class: "small muted" },
        `緯度 ${q.lat.toFixed(2)}・経度 ${q.lon.toFixed(2)} (日本時間で表示)`,
      ),
    ),
    h(
      "p",
      { class: "small" },
      "海外の機関が出した地震の情報です。日本への津波のおそれは、気象庁の津波の情報を確かめてください。",
    ),
    q.tsunami &&
      h(
        "p",
        { class: "small" },
        "USGS がこの地震に津波の印を付けています (津波の予報や警報ではありません)。",
      ),
    h(
      "section",
      null,
      h("h2", null, "発表した機関"),
      h(
        "ul",
        { class: "plain small stack" },
        q.reports.map((r) =>
          h(
            "li",
            null,
            h("span", { class: "bold" }, SOURCE_LABEL[r.source]),
            h(
              "span",
              { class: "muted" },
              [
                mag(r),
                depth(r.depthKm),
                r.updatedAt ? `${jst(r.updatedAt)} 更新` : "",
              ]
                .filter(Boolean)
                .join("・"),
            ),
            h("span", null, r.place),
            r.url &&
              h(
                "a",
                { href: r.url, target: "_blank", rel: "noopener noreferrer" },
                "機関のページ",
              ),
          ),
        ),
      ),
    ),
  ];
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ */
export function foreignDetail(props: () => ForeignDetailProps): HTMLDivElement {
  const q = memo(() => props().q);
  return h(
    "div",
    { class: "detail stack c-foreign" },
    region(() => body(q.value)),
  );
}
