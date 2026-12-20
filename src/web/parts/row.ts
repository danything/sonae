/**
 * **一覧の 1 行** (`Row.svelte` を写したもの。形の説明はそちら)。件の面に乗せた幅いっぱいの 2 段。
 * 左に `lead` (震度などのラベル)、1 段目に時刻とタイトル、右に状態のバッジ (`tags`)、2 段目に控えた字の補足。
 * props は `getters()` の形で受ける (読むたびに今の値)。`lead`・`tags` は入れ物の要素を受けて中身を描く関数で、
 * `tags` が無ければバッジの入れ物を置かない
 */
import { h } from "../h.ts";
import { show } from "../page/dom.ts";

export interface RowProps {
  href: string;
  current?: boolean;
  time: string;
  title: string;
  meta: string;
  lead?: ((el: HTMLElement) => void) | undefined;
  tags?: ((el: HTMLElement) => void) | undefined;
}

export function row(props: RowProps): HTMLAnchorElement {
  const lead = h("span", { class: "lead" });
  props.lead?.(lead);
  const a = h(
    "a",
    {
      class: "row item c-row",
      href: () => props.href,
      "aria-current": () => (props.current ? "true" : undefined),
      "data-testid": "row",
    },
    lead,
    h(
      "span",
      { class: "row-body" },
      h(
        "span",
        { class: "title-line" },
        h("span", { class: "t-time num" }, () => props.time),
        h("span", { class: "row-name" }, () => props.title),
      ),
      h("span", { class: "row-meta" }, () => props.meta),
    ),
  );
  show(
    a,
    () => props.tags !== undefined,
    () => {
      const el = h("span", { class: "tags" });
      props.tags?.(el);
      return el;
    },
  );
  return a;
}
