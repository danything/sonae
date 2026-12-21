/**
 * 条件や鍵で中身を描き直す道具 (画面の部品が共通で使う)。返すのは目印のコメント 1 つを入れた DocumentFragment で、
 * `h()` の子にそのまま渡せる
 */
import { append, type Child } from "./h.ts";
import { effect, onCleanup, root, untrack } from "./signal.ts";

/**
 * `key()` が替わるたびに中身を描き直す。`key()` が false・null・undefined なら何も描かない。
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
