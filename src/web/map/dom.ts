/**
 * 地図の部品の中で使う小さな描き方 (Svelte の `{#if}` と `{#each}` の代わり)
 */
import { append, type Child } from "../h.ts";
import { effect, onCleanup, root, untrack } from "../signal.ts";

/**
 * `key()` が替わるたびに中身を描き直す (`{#if}`・`{:else if}`)。`key()` が false・null・undefined なら何も描かない。
 * 中身の effect は描き直すときと、いまの持ち主が止まるときに止まる
 */
export function swap<K>(
  key: () => K | false | null | undefined,
  render: (key: K) => Child,
): Node {
  const anchor = document.createComment("");
  const frag = document.createDocumentFragment();
  frag.append(anchor);
  let nodes: Node[] = [];
  let stop: (() => void) | undefined;
  let last: unknown = Symbol();
  const clear = () => {
    stop?.();
    stop = undefined;
    for (const n of nodes) n.parentNode?.removeChild(n);
    nodes = [];
  };
  effect(() => {
    const k = key();
    if (Object.is(k, last)) return;
    last = k;
    untrack(() => {
      clear();
      if (k === false || k === null || k === undefined) return;
      root((dispose) => {
        stop = dispose;
        const f = document.createDocumentFragment();
        append(f, [render(k)]);
        nodes = [...f.childNodes];
        anchor.parentNode?.insertBefore(f, anchor);
      });
    });
  });
  onCleanup(clear);
  return frag;
}

/** `cond()` が真の間だけ描く */
export const when = (cond: () => unknown, render: () => Child): Node =>
  swap(
    () => Boolean(cond()),
    () => render(),
  );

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

/** `style` の 1 つを追い続ける (Svelte の `style:name={v}`。undefined なら外す) */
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
 * サーバー (Razor の Slices/Map) が描いた `<template data-part>` を、`cond()` が真の間だけ写して置く (template は外す)。
 * `setup` は写した中身に受け手を付ける
 */
export function part(
  tpl: HTMLTemplateElement,
  cond: () => unknown,
  setup: (frag: DocumentFragment) => void = () => {},
): void {
  tpl.replaceWith(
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
