/**
 * 詳しい内容の部品が使う、描き直す場所 (Svelte の `{#if}`・`{#key}` の代わり) と、替わったときだけ知らせる値。
 * どちらも、いまの持ち主 (root・effect) が止まると止まる
 */
import { append, type Child } from "../h.ts";
import { effect, type ReadSignal, signal } from "../signal.ts";

/**
 * `render` が読んだ値が替わるたびに、中身を描き直す場所。印は空の字 1 つ (HTML には何も出ない) で、
 * その前に中身を置く。中で作った effect は、描き直すたびに止まる
 */
export function region(render: () => Child): DocumentFragment {
  const out = document.createDocumentFragment();
  const end = document.createTextNode("");
  out.appendChild(end);
  effect(() => {
    const made = document.createDocumentFragment();
    append(made, [render()]);
    const nodes = [...made.childNodes];
    end.parentNode?.insertBefore(made, end);
    return () => {
      for (const n of nodes) n.parentNode?.removeChild(n);
    };
  });
  return out;
}

/**
 * `fn` の値を、替わったとき (Object.is で違うとき) だけ知らせる (Svelte の `$derived`)。computed と違い、
 * 持ち主が止まると読むのもやめる (毎秒替わる `now` から作っても、止めた後に残らない)
 */
export function memo<T>(fn: () => T): ReadSignal<T> {
  const s = signal(undefined as T);
  effect(() => {
    s.value = fn();
  });
  return s;
}
