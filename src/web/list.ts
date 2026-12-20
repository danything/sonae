/**
 * 一覧をキーで使い回して描く (Svelte の `{#each items as item (key)}` の代わり)。
 * 同じキーの行は要素をそのまま残し、中身は `item` の signal で替える (行の中の effect が追う)。
 * 消えた行は止めて外し、並びが替わった行だけ動かす (フォーカスと巻いた位置を崩さない)
 */
import {
  effect,
  onCleanup,
  root,
  type Signal,
  signal,
  untrack,
} from "./signal.ts";
import type { ReadSignal } from "./signal.ts";

interface Row<T> {
  node: Node;
  item: Signal<T>;
  index: Signal<number>;
  dispose: () => void;
}

/**
 * `parent` の中の `anchor` の前 (null なら末尾) に、`items()` の行を描く。止める関数を返す
 * (いまの持ち主が止まるときにも止まる)
 */
export function list<T>(
  parent: Node,
  items: () => readonly T[],
  key: (item: T, index: number) => string,
  render: (item: ReadSignal<T>, index: ReadSignal<number>) => Node,
  anchor: Node | null = null,
): () => void {
  let rows = new Map<string, Row<T>>();
  const stop = effect(() => {
    const next = items();
    untrack(() => {
      const kept = new Map<string, Row<T>>();
      const order: Row<T>[] = [];
      next.forEach((item, i) => {
        const k = key(item, i);
        if (kept.has(k)) return; // 同じキーが重なれば先の 1 つだけ
        let row = rows.get(k);
        if (row) {
          row.item.value = item;
          row.index.value = i;
        } else {
          const s = signal(item);
          const at = signal(i);
          row = root((dispose) => ({
            node: render(s, at),
            item: s,
            index: at,
            dispose,
          }));
        }
        kept.set(k, row);
        order.push(row);
      });
      for (const [k, row] of rows)
        if (!kept.has(k)) {
          row.dispose();
          parent.removeChild(row.node);
        }
      let after: Node | null = anchor;
      for (let i = order.length - 1; i >= 0; i--) {
        const node = (order[i] as Row<T>).node;
        if (node.parentNode !== parent || node.nextSibling !== after)
          parent.insertBefore(node, after);
        after = node;
      }
      rows = kept;
    });
  });
  const dispose = () => {
    stop();
    for (const row of rows.values()) {
      row.dispose();
      row.node.parentNode?.removeChild(row.node);
    }
    rows.clear();
  };
  onCleanup(dispose);
  return dispose;
}
