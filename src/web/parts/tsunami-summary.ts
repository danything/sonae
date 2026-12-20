/**
 * いま出ている津波の警報・注意報・予報 (Svelte 版の `TsunamiSummary`)。一覧の上と津波の詳しい内容に、ページの中の通知の形
 * (淡い面・先頭に ⚠) で出す。区分ごとに予報区の名前を並べる (色だけに頼らず、区分の名前も出す)。
 * `href` があれば押すとその津波を選ぶリンクにする。props を受けて要素を返す (替えるときは描き直す)
 */
import { jst } from "#lib/format.ts";
import {
  type Tsunami,
  TSUNAMI_ORDER,
  tsunamiAreasSource,
  type TsunamiGrade,
  tsunamiGradeLabel,
} from "#lib/model.ts";

import { h } from "../h.ts";
import { icon } from "../icon.ts";

import { grade } from "./labels.ts";

export interface TsunamiSummaryProps {
  tsunami: Tsunami;
  href?: string;
}

export function tsunamiSummary(props: TsunamiSummaryProps): HTMLElement {
  const { tsunami, href } = props;
  const groups = TSUNAMI_ORDER.filter((g) => g !== "none")
    .map((g) => ({
      grade: g,
      areas: tsunami.areas.filter((a) => a.grade === g),
    }))
    .filter((x) => x.areas.length > 0);
  const top: TsunamiGrade = groups[0]?.grade ?? "none";
  const title = tsunami.cancelled
    ? "津波の情報は取り消されました"
    : tsunami.ended
      ? "津波の警報・注意報・予報は解除されました"
      : `${tsunamiGradeLabel(top)}${top === "major" || top === "warning" ? "。ただちに避難してください" : ""}`;
  // 気象庁の XML をまだ受けていない間の、範囲の出どころ (詳細と同じ tsunamiAreasSource で読む)
  const early = !tsunami.provisional
    ? ""
    : tsunamiAreasSource(tsunami) === "wolfx"
      ? "・Wolfx Project の速報 (気象庁の XML はまだ)"
      : "・P2P地震情報の速報 (気象庁の XML はまだ)";
  return h(
    href ? "a" : "section",
    {
      class: "notice warning tsunami c-tsunami-summary",
      href,
      "aria-label": "津波",
    },
    icon("triangle-alert"),
    " ",
    h(
      "div",
      { class: "body" },
      h("p", { class: "bold" }, title),
      " ",
      h("p", { class: "small muted" }, `${jst(tsunami.issuedAt)} 発表${early}`),
      groups.map((g) => [
        " ",
        h(
          "p",
          { class: "group small" },
          grade({ grade: g.grade }),
          " ",
          h("span", null, g.areas.map((a) => a.name).join("、")),
        ),
      ]),
    ),
  );
}
