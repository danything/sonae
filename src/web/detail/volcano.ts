/**
 * 火山の情報 (噴火警報・予報、解説情報、観測報、降灰予報、噴火速報、推定噴煙流向報) の詳しい内容 (Svelte 版の `VolcanoDetail`)。
 * 電文の見出し・活動の状況・防災上の警戒事項・降灰の範囲を文のまま出す。気象庁の文を言い換えない
 * (警報を自分で作らない。docs/design.md の 5 章)
 */
import { jst, jstFull, STATUS_LABEL, volcanoKindText } from "#lib/format.ts";
import { type Volcano, VOLCANO_LABEL } from "#lib/model.ts";
import { BOSAI_NOTE } from "#lib/notice.ts";

import { type Child, h } from "../h.ts";
import { volcanoLevel } from "../parts/labels.ts";

import { memo, region } from "./region.ts";

export interface VolcanoDetailProps {
  v: Volcano;
}

function body(v: Volcano): Child[] {
  const flash = v.code === "VFVO56";
  // 噴火警報・予報 (VFVO50)・解説情報 (VFVO51)・噴火速報 (VFVO56) だけ、火山ごとの行に段を出す (ほかの種類は段を持たない)
  const leveled = v.code === "VFVO50" || v.code === "VFVO51" || flash;
  // 事実は控えた字を「・」でつなぐ (バッジにしない)
  const facts = [
    flash || v.code === "VFVO50" ? "" : VOLCANO_LABEL[v.code],
    `${jstFull(v.reportedAt)} 発表`,
    v.eventTime
      ? `${flash || v.code === "VFVO52" ? "噴火" : "発生"} ${jst(v.eventTime)} 頃`
      : "",
    v.validUntil ? `${jst(v.validUntil)} まで有効` : "",
    STATUS_LABEL[v.status],
  ].filter(Boolean);
  // 噴煙の高さと流れる向き (電文の説明の文のまま。「火口上2200m (海抜10700FT)・流向 直上」)
  const plume = [
    [v.plume?.height, v.plume?.seaLevel ? `(${v.plume.seaLevel})` : ""]
      .filter(Boolean)
      .join(" "),
    v.plume?.direction ? `流向 ${v.plume.direction}` : "",
  ]
    .filter(Boolean)
    .join("・");
  return [
    h(
      "header",
      null,
      h("h1", { id: "detail-title" }, flash ? "噴火速報" : v.title),
      h("p", { class: "small muted" }, facts.join("・")),
      v.cancelled &&
        h("p", { class: "tags" }, h("span", { class: "tag error" }, "取消")),
    ),
    // 地震火山 XML が取れない間に、気象庁ホームページの JSON (予備) から受けた報 (docs/design.md の 2.1)
    v.source === "jma-bosai" && h("p", { class: "small" }, BOSAI_NOTE),
    v.headline && h("p", { class: "small pre-line" }, v.headline),
    v.volcanoes.length > 0 &&
      h(
        "section",
        null,
        h("h2", null, "火山"),
        h(
          "ul",
          { class: "plain small stack" },
          v.volcanoes.map((a) =>
            h(
              "li",
              { class: "volcano" },
              leveled &&
                volcanoLevel({
                  level: flash ? 5 : a.level,
                  label: volcanoKindText(a.kind),
                }),
              h(
                "span",
                null,
                h("span", { class: "bold" }, a.name),
                !leveled &&
                  a.kind &&
                  h("span", { class: "muted" }, volcanoKindText(a.kind)),
                leveled &&
                  (a.condition || a.lastKind) &&
                  h(
                    "span",
                    { class: "muted" },
                    [
                      a.condition,
                      a.lastKind ? `前は ${volcanoKindText(a.lastKind)}` : "",
                    ]
                      .filter(Boolean)
                      .join("・"),
                  ),
              ),
            ),
          ),
        ),
      ),
    v.ash && v.ash.length > 0
      ? h(
          "section",
          null,
          h("h2", null, "降灰の範囲"),
          h(
            "dl",
            { class: "small facts" },
            v.ash.map((a) => [
              h("dt", null, a.name),
              h("dd", null, a.cities.join("、") || "なし"),
            ]),
          ),
        )
      : (v.warning || v.cities.length > 0) &&
        h(
          "section",
          null,
          h("h2", null, "対象の市町村"),
          v.warning &&
            h(
              "p",
              { class: "small" },
              `${v.warning.name}${v.warning.condition ? ` (${v.warning.condition})` : ""}`,
            ),
          v.cities.length > 0 &&
            h("p", { class: "small muted" }, v.cities.join("、")),
        ),
    (plume || v.observation) &&
      h(
        "section",
        null,
        h("h2", null, "噴煙と観測"),
        plume && h("p", { class: "small" }, `噴煙 ${plume}`),
        v.observation &&
          h("p", { class: "small pre-line muted" }, v.observation),
      ),
    v.activity &&
      h(
        "section",
        null,
        h("h2", null, "火山活動の状況"),
        h("p", { class: "small pre-line" }, v.activity),
      ),
    v.prevention &&
      h(
        "section",
        null,
        h("h2", null, "防災上の警戒事項等"),
        h("p", { class: "small pre-line" }, v.prevention),
      ),
    v.nextAdvisory &&
      h("p", { class: "small muted pre-line" }, v.nextAdvisory.trim()),
    v.appendix &&
      h(
        "section",
        null,
        h("h2", null, "参考"),
        h("p", { class: "small pre-line muted" }, v.appendix),
      ),
  ];
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ */
export function volcanoDetail(props: () => VolcanoDetailProps): HTMLDivElement {
  const v = memo(() => props().v);
  return h(
    "div",
    { class: "detail stack c-volcano" },
    region(() => body(v.value)),
  );
}
