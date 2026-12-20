/**
 * 詳しい内容の上の 1 行 (Svelte 版の `DetailBar`)。左に一覧へ戻るリンク、スマホの形では右に「地図で見る」(地図のタブへ移る)。
 * どちらも字だけのボタン (平ら)
 */
import { h } from "../h.ts";
import { icon } from "../icon.ts";
import { untrack } from "../signal.ts";

export interface DetailBarProps {
  backHref: string;
  onmap: () => void;
}

/** `props` は読むたびにいまの値を返す関数 (戻る先は追い続ける) */
export function detailBar(props: () => DetailBarProps): HTMLDivElement {
  return h(
    "div",
    { class: "detail-bar c-detail-bar" },
    h(
      "a",
      {
        class: "button ghost small",
        href: () => props().backHref,
        "data-testid": "back",
      },
      icon("chevron-left", 1),
      "一覧",
    ),
    " ",
    h(
      "button",
      {
        type: "button",
        class: "ghost small to-map",
        onclick: () => untrack(props).onmap(),
      },
      icon("map", 1),
      "地図で見る",
    ),
  );
}
