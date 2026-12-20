/**
 * 条件が真の間だけ描く (Svelte の `{#if}` の代わり)。返すのは目印のコメント 1 つを入れた DocumentFragment で、
 * `h()` の子にそのまま渡せる。描いた中身は条件が偽になるか、いまの持ち主が止まるときに止めて外す
 */
import { computed, effect, onCleanup, root } from "../signal.ts";

export function when(
  cond: () => unknown,
  render: () => Node,
): DocumentFragment {
  const anchor = document.createComment("");
  const frag = document.createDocumentFragment();
  frag.append(anchor);
  const on = computed(() => Boolean(cond()));
  let shown: { nodes: Node[]; dispose: () => void } | null = null;
  const hide = () => {
    if (!shown) return;
    shown.dispose();
    for (const n of shown.nodes) n.parentNode?.removeChild(n);
    shown = null;
  };
  effect(() => {
    if (!on.value) return hide();
    if (shown) return;
    shown = root((dispose) => {
      const node = render();
      const nodes =
        node instanceof DocumentFragment ? [...node.childNodes] : [node];
      anchor.parentNode?.insertBefore(node, anchor);
      return { nodes, dispose };
    });
  });
  onCleanup(hide);
  return frag;
}
