/**
 * 画面の部品を組む小さな道具。
 *
 * - `getters({ a: () => x })` は、読むたびに関数を呼ぶ props を作る (受けた部品の effect が読めば、その値を追う)
 * - `when(parent, key, render)` は `key` が替わったときだけ中身を描き直す。印は空の字の節
 *   (コメントは置かない。DOM を比べるときに出てこない)
 */
import { append, type Child } from "../h.ts";
import { computed, effect, onCleanup, root, untrack } from "../signal.ts";

/** 読むたびに関数を呼ぶ props */
export function getters<T extends object>(src: {
  [K in keyof T]: () => T[K];
}): T {
  const out = {} as T;
  for (const [name, read] of Object.entries(src) as [string, () => unknown][])
    Object.defineProperty(out, name, { get: read, enumerable: true });
  return out;
}

/** 空の字の節 (並びの印) */
const mark = (): Text => document.createTextNode("");

/**
 * `parent` の `anchor` の前に、`key()` が替わるたびに `render(key)` を描き直す。
 * `render` の中で作った effect は、描き直す前と持ち主が止まるときに止まる
 */
export function when<K>(
  parent: Node,
  key: () => K,
  render: (k: K) => Child,
  anchor: Node | null = null,
): void {
  const end = mark();
  parent.insertBefore(end, anchor);
  let nodes: Node[] = [];
  let stop: (() => void) | undefined;
  const clear = () => {
    stop?.();
    stop = undefined;
    for (const n of nodes) n.parentNode?.removeChild(n);
    nodes = [];
  };
  const k = computed(key);
  effect(() => {
    const v = k.value;
    untrack(() => {
      clear();
      const frag = document.createDocumentFragment();
      stop = root((dispose) => {
        append(frag, [render(v)]);
        return dispose;
      });
      nodes = [...frag.childNodes];
      end.parentNode?.insertBefore(frag, end);
    });
  });
  onCleanup(() => {
    clear();
    end.parentNode?.removeChild(end);
  });
}

/** 真のときだけ描く */
export function show(
  parent: Node,
  cond: () => boolean,
  render: () => Child,
  anchor: Node | null = null,
): void {
  when(
    parent,
    () => Boolean(cond()),
    (on) => (on ? render() : null),
    anchor,
  );
}
