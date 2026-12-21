/**
 * 地図の部品の中で使う小さな描き方 (並びを描き直す・style を追う・サーバーの template を写す)
 */
import type { Child } from "../h.ts";
import { effect, untrack } from "../signal.ts";
import { swap, when } from "../when.ts";

/** 中身の決まった一覧を描き直す (並びが替わったら全部を描き直す。凡例の色の並びなど、短いもの) */
export function each<T>(
  items: () => readonly T[],
  render: (item: T, index: number) => Child,
): Node {
  return swap(
    () => items(),
    (list) => list.map(render),
  );
}

/** `style` の 1 つを追い続ける (undefined なら外す) */
export function styleOf(
  el: HTMLElement,
  name: string,
  read: () => string | undefined,
): void {
  effect(() => {
    const v = read();
    if (v === undefined) el.style.removeProperty(name);
    else el.style.setProperty(name, v);
  });
}

/**
 * サーバー (Razor の Slices/Map) が描いた `<template data-part>` を、`cond()` が真の間だけ写して template の直後に置く。
 * `setup` は写した中身に受け手を付ける
 */
export function part(
  tpl: HTMLTemplateElement,
  cond: () => unknown,
  setup: (frag: DocumentFragment) => void = () => {},
): void {
  tpl.after(
    when(cond, () => {
      const f = tpl.content.cloneNode(true) as DocumentFragment;
      setup(f);
      return f;
    }),
  );
}

/** サーバーが描いた並びの要素を、`cond()` が真の間だけ文書に置く (偽の間は外して持っておく) */
export function gate(nodes: readonly Node[], cond: () => unknown): void {
  const last = nodes.at(-1);
  if (!last?.parentNode) return;
  const anchor = document.createComment("");
  last.parentNode.insertBefore(anchor, last.nextSibling);
  effect(() => {
    const on = Boolean(cond());
    untrack(() => {
      if (on) anchor.before(...nodes);
      else for (const n of nodes) n.parentNode?.removeChild(n);
    });
  });
}
