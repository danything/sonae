/**
 * 要素を作る (Svelte のテンプレートの代わり)。字はいつも text で入れる (innerHTML は使わない。中身が決まったアイコンだけ `icon.ts` が使う)。
 *
 * - `h("button", { type: "button", class: "ghost", onclick: f }, "字")`
 * - 属性の値が `true` なら空の属性、`false`・`null`・`undefined` なら付けない。`on` で始まる名前は出来事を受ける関数
 * - 属性の値と子に関数を渡すと、effect でその値を追い続ける (いまの持ち主 (root・effect) が止まると止まる)
 * - SVG の要素は `svg()` で作る
 */
import { effect } from "./signal.ts";

type Value = string | number | boolean | null | undefined;
export type Props = Record<string, Value | (() => Value) | EventListener>;
export type Child =
  Node | string | number | null | undefined | false | (() => Value) | Child[];

const SVG_NS = "http://www.w3.org/2000/svg";

function setAttr(el: Element, name: string, v: Value): void {
  if (v === false || v === null || v === undefined) el.removeAttribute(name);
  else el.setAttribute(name, v === true ? "" : String(v));
}

function apply(el: Element, props: Props | null | undefined): void {
  if (!props) return;
  for (const [name, v] of Object.entries(props)) {
    if (name.startsWith("on") && typeof v === "function") {
      el.addEventListener(name.slice(2), v as EventListener);
    } else if (typeof v === "function") {
      const read = v as () => Value;
      effect(() => setAttr(el, name, read()));
    } else setAttr(el, name, v);
  }
}

/** 子を足す (配列は平らにし、関数は追い続ける字にする) */
export function append(parent: Node, children: Child[]): void {
  for (const c of children) {
    if (c === null || c === undefined || c === false) continue;
    if (Array.isArray(c)) append(parent, c);
    else if (typeof c === "function") parent.appendChild(text(c));
    else if (typeof c === "string" || typeof c === "number")
      parent.appendChild(document.createTextNode(String(c)));
    else parent.appendChild(c);
  }
}

/** 追い続ける字 */
export function text(read: () => Value): Text {
  const t = document.createTextNode("");
  effect(() => {
    const v = read();
    t.data = v === null || v === undefined || v === false ? "" : String(v);
  });
  return t;
}

export function h<K extends keyof HTMLElementTagNameMap>(
  tag: K,
  props?: Props | null,
  ...children: Child[]
): HTMLElementTagNameMap[K] {
  const el = document.createElement(tag);
  apply(el, props);
  append(el, children);
  return el;
}

export function svg<K extends keyof SVGElementTagNameMap>(
  tag: K,
  props?: Props | null,
  ...children: Child[]
): SVGElementTagNameMap[K] {
  const el = document.createElementNS(SVG_NS, tag);
  apply(el, props);
  append(el, children);
  return el;
}

/** 中身を入れ替える (前の中身は外す) */
export function replace(parent: Element, ...children: Child[]): void {
  parent.replaceChildren();
  append(parent, children);
}

/**
 * サーバー (Razor) が描いた要素に、h() と同じ形で属性と出来事を付ける (作り直さない)。子を渡したときだけ中身をそれに替える
 */
export function take<E extends Element>(
  el: E,
  props?: Props | null,
  ...children: Child[]
): E {
  apply(el, props);
  if (children.length > 0) {
    el.replaceChildren();
    append(el, children);
  }
  return el;
}
