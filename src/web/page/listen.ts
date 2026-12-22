/**
 * 詳しい内容の「読み上げを聞く」(docs/ui.md)。上の 1 行に置き、読んでいる間は同じボタンが「止める」になる。
 * 読む文は `#lib/listen.ts`、鳴らすのは `alerter.listen`。サーバーが描いた HTML の中に TS が足すボタンなので、
 * 差し替えるとき (`setDetail`) は `place` で入れ直す
 */
import { listenNotices } from "#lib/listen.ts";
import { readoutOfAll } from "#lib/readout.ts";
import { selectHref } from "#lib/view.ts";

import { h } from "../h.ts";
import { icon } from "../icon.ts";
import { computed, effect, untrack } from "../signal.ts";
import { swap } from "../when.ts";
import type { Page } from "./state.ts";

export interface Listen {
  button: HTMLButtonElement;
  /** `root` (詳しい内容の箱) の上の 1 行に `node` を置く。1 行が無ければ何もしない */
  place: (root: ParentNode, node: Node) => void;
}

const back = (root: ParentNode) =>
  root.querySelector<HTMLElement>('.detail-bar [data-testid="back"]');

/** ボタンを作る。箱に置く・外すのは `mountListen` */
export function createListen(p: Page): Listen {
  const a = p.alerter;
  const state = () =>
    !p.readingShown.value ? "listen" : a.waiting ? "waiting" : "stop";
  const button = h(
    "button",
    {
      type: "button",
      class: "ghost small",
      "data-testid": "listen",
      // 「止める」だけでは何を止めるか分からないので、読み上げソフトには名前を足す
      "aria-label": () =>
        ({
          listen: "読み上げを聞く",
          waiting: "準備中 (読み上げを止める)",
          stop: "読み上げを止める",
        })[state()],
      onclick: () => {
        const s = p.target.peek().selected;
        if (p.readingShown.peek()) a.stopReading();
        else if (s)
          a.listen(
            noticesOf(p),
            selectHref(new URLSearchParams(), s.kind, s.id),
          );
      },
    },
    swap(state, (s) => [
      icon(s === "listen" ? "volume-2" : "square", 1),
      { listen: "読み上げを聞く", waiting: "準備中…", stop: "止める" }[s],
    ]),
  );
  return { button, place: (root, node) => back(root)?.after(node) };
}

const noticesOf = (p: Page) =>
  listenNotices(
    p.selEvents.value,
    p.snap.value,
    p.alerter.conditions,
    p.alerter.here,
    p.live.now,
  );

/** `box` は詳しい内容の箱、`data` は箱の HTML が替わったかもしれない合図 */
export function mountListen(
  box: HTMLElement,
  p: Page,
  { button, place }: Listen,
  data: () => unknown,
): void {
  const a = p.alerter;
  // 読む文があり、VOICEVOX か端末の読み上げで読めるときだけ出す
  const can = computed(
    () => a.canSpeak && readoutOfAll(noticesOf(p)).length > 0,
  );
  effect(() => {
    void data();
    if (can.value) {
      if (!box.contains(button)) place(box, button);
      return;
    }
    if (document.activeElement === button) back(box)?.focus();
    button.remove();
  });
  // 押して聞いているものは、詳しい内容を閉じた・替えたときと、取り消された・解除されたときに止める
  effect(() => {
    if (a.listening && !(p.readingShown.value && can.value))
      untrack(() => a.stopReading());
  });
  // このボタンが見えている間は、浮かせた「読み上げ中断」を出さない (巻いて見えなくなったら、そちらを出す)
  effect(() => {
    const on =
      p.readingShown.value &&
      can.value &&
      !(p.phone.value && p.tab.value === "map");
    p.stopInView.value = on;
    if (!on || typeof IntersectionObserver === "undefined") return;
    // スマホの形の一覧のタブでは、上に貼り付いた地図の下に隠れる
    const map = p.phone.value ? document.querySelector(".map-pane") : null;
    const top = Math.round(map?.getBoundingClientRect().height ?? 0);
    const io = new IntersectionObserver(
      (es) => (p.stopInView.value = es.at(-1)?.isIntersecting ?? true),
      { rootMargin: `-${top}px 0px 0px 0px` },
    );
    io.observe(button);
    return () => io.disconnect();
  });
}
