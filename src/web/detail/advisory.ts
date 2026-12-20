/**
 * お知らせ (文の情報) の詳しい内容 (Svelte 版の `AdvisoryDetail`)。見出し・本文を電文の文のまま出す。
 * 地震回数に関する情報 (VXSE60) は期間ごとの回数を表にする
 */
import { jst, jstFull, STATUS_LABEL } from "#lib/format.ts";
import type { Advisory } from "#lib/model.ts";

import { type Child, h } from "../h.ts";

import { memo, region } from "./region.ts";

export interface AdvisoryDetailProps {
  a: Advisory;
}

/** 期間の書き方 (「11/13 15:00 から 11/14 09:00」) */
const span = (start?: string, end?: string) =>
  start || end ? `${jst(start)} から ${jst(end)}` : "—";

function body(a: Advisory): Child[] {
  const facts = [
    `${jstFull(a.reportedAt)} 発表`,
    STATUS_LABEL[a.status],
  ].filter(Boolean);
  return [
    h(
      "header",
      null,
      h(
        "h1",
        { id: "detail-title" },
        `${a.title}${a.serialName ? ` (${a.serialName})` : ""}`,
      ),
      h("p", { class: "small muted" }, facts.join("・")),
      a.cancelled &&
        h("p", { class: "tags" }, h("span", { class: "tag error" }, "取消")),
    ),
    (a.code === "PTWC" || a.code === "WEPA40") &&
      h(
        "p",
        { class: "small" },
        `${
          a.code === "PTWC"
            ? "米国の太平洋津波警報センター (PTWC) が出した参考の情報で、気象庁の発表ではありません。"
            : "気象庁が各国の機関に向けて出す国際津波関連情報 (北西太平洋) で、日本の沿岸の津波予報ではありません。"
        }日本の沿岸の津波の警報・注意報・予報は、気象庁の津波の情報を確かめてください。`,
      ),
    a.source === "wolfx" &&
      h(
        "p",
        { class: "small" },
        "Wolfx Project が中継した気象庁の情報です (気象庁 XML の予備)。気象庁 XML の同じ報が届いたら、そちらに置き換えます。",
      ),
    a.headline && h("p", { class: "small pre-line" }, a.headline),
    a.counts &&
      a.counts.length > 0 &&
      h(
        "section",
        null,
        h("h2", null, "地震の回数"),
        h(
          "table",
          { class: "small" },
          h(
            "thead",
            null,
            h(
              "tr",
              null,
              h("th", null, "期間"),
              h("th", null, "種類"),
              h("th", null, "回数"),
              h("th", null, "震度 1 以上"),
            ),
          ),
          h(
            "tbody",
            null,
            a.counts.map((c) =>
              h(
                "tr",
                null,
                h("td", null, span(c.start, c.end)),
                h("td", null, c.type),
                h("td", { class: "num" }, c.number ?? "—"),
                h("td", { class: "num" }, c.felt ?? "—"),
              ),
            ),
          ),
        ),
      ),
    a.text &&
      h(
        "section",
        null,
        h("h2", null, "本文"),
        h("p", { class: "small pre-line" }, a.text),
      ),
    a.next && h("p", { class: "small muted" }, a.next),
    a.url &&
      h(
        "p",
        { class: "small" },
        h(
          "a",
          { href: a.url, target: "_blank", rel: "noopener noreferrer" },
          "元の電報 (英文) を開く",
        ),
      ),
  ];
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ */
export function advisoryDetail(
  props: () => AdvisoryDetailProps,
): HTMLDivElement {
  const a = memo(() => props().a);
  return h(
    "div",
    { class: "detail stack c-advisory" },
    region(() => body(a.value)),
  );
}
