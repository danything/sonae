/**
 * 画面の部品を組む小さな道具。
 *
 * - `getters({ a: () => x })` は、読むたびに関数を呼ぶ props を作る (受けた部品の effect が読めば、その値を追う)
 * - `show(parent, cond, render)` は、`cond` が真の間だけ `parent` に中身を置く (`when` を親に差す形)
 */
import type { Child } from "../h.ts";
import { when } from "../when.ts";

/** 読むたびに関数を呼ぶ props */
export function getters<T extends object>(src: {
  [K in keyof T]: () => T[K];
}): T {
  const out = {} as T;
  for (const [name, read] of Object.entries(src) as [string, () => unknown][])
    Object.defineProperty(out, name, { get: read, enumerable: true });
  return out;
}

/** 真のときだけ `parent` の `anchor` の前に描く */
export function show(
  parent: Node,
  cond: () => boolean,
  render: () => Child,
  anchor: Node | null = null,
): void {
  parent.insertBefore(when(cond, render), anchor);
}
