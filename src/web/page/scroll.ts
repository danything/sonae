/**
 * 巻いた位置と dock の引っ込み。
 *
 * - 低い画面で一覧を下へ読んでいる間は、dock を引っ込める (`#lib/retract.ts`)。JS は印 (`data-retract`) を付け外しするだけで、動きは CSS
 * - スマホの形の一覧のタブで巻いていた位置を、地図のタブから戻ったときに返す
 * - 選び直したら、一覧を先頭へ戻す (開いたときと、戻る・進むでは動かさない)
 * - 戻る・進むで、その画面で見ていた位置へ帰す (router の snapshot)
 */
import {
  listTop,
  nextRetract,
  RETRACT_SHORT,
  touchedInside,
} from "#lib/retract.ts";

import { computed, effect, onCleanup, signal, untrack } from "../signal.ts";
import type { Page } from "./state.ts";

export function mountScroll(
  shell: HTMLElement,
  box: HTMLElement,
  p: Page,
  view: () => void,
): void {
  const { router, phone, tab } = p;
  const retract = signal(false);
  effect(() => {
    if (retract.value) shell.setAttribute("data-retract", "");
    else shell.removeAttribute("data-retract");
  });
  let lastTop = 0;
  /** 最後に人が触った所 (ホイール・指・押す・キー)。一覧の箱の中なら、その巻き取りを見る */
  let touched: EventTarget | null = null;
  const short =
    typeof matchMedia === "function"
      ? matchMedia(RETRACT_SHORT)
      : ({ matches: false } as Pick<MediaQueryList, "matches">);
  const own = (event: Event) => (touched = event.target);
  const onShort = () => {
    if (!short.matches) retract.value = false;
  };
  const onScroll = () => {
    // 広い形の窓は巻けない (一覧は列の箱の中で巻く。dock も無い)
    if (!phone.peek()) return;
    const y = scrollY;
    if (touchedInside(box, touched))
      retract.value = nextRetract(retract.peek(), y, lastTop, short.matches);
    lastTop = y;
  };
  const OWN = ["wheel", "touchstart", "pointerdown", "keydown"] as const;
  for (const type of OWN)
    addEventListener(type, own, { capture: true, passive: true });
  addEventListener("scroll", onScroll, { passive: true });
  (short as MediaQueryList).addEventListener?.("change", onShort);
  onCleanup(() => {
    for (const type of OWN) removeEventListener(type, own, { capture: true });
    removeEventListener("scroll", onScroll);
    (short as MediaQueryList).removeEventListener?.("change", onShort);
  });

  /** いまの移動が戻る・進むか。そのときは見ていた位置へ帰す (下の snapshot) ので、先頭へ戻さない */
  let popped = false;
  onCleanup(
    router.onNavigate((nav) => {
      popped = nav.type === "popstate";
    }),
  );
  // 画面を移ったら (選ぶ・戻る) 出し、触った所も忘れる
  onCleanup(
    router.afterNavigate(() => {
      retract.value = false;
      touched = null;
      lastTop = scrollY;
    }),
  );
  effect(() => {
    if (tab.value === "map") retract.value = false;
  });

  /**
   * スマホの形の一覧のタブで巻いていた位置。地図のタブへ移る直前 (外枠の data-view を替える前) に控え、
   * 一覧のタブへ戻ったとき (替えた後) にここへ帰す。間で `view()` が data-view を追う effect を作る
   */
  let listY = 0;
  let before = tab.peek();
  effect(() => {
    const now = tab.value;
    if (now === "map" && before === "list") listY = scrollY;
    before = now;
  });
  view();
  let after = tab.peek();
  effect(() => {
    const now = tab.value;
    const from = after;
    after = now;
    if (untrack(() => phone.value) && now === "list" && from === "map")
      scrollTo({ top: listY, behavior: "instant" });
  });

  // 選び直したら、一覧を先頭へ戻す。窓 (`?about=1`) を開いただけでは替わらないよう、選んだものの種類と id だけを見る
  let opened = false;
  const selectedKey = computed(() => {
    const s = p.v.value.selected;
    return s ? `${s.kind}:${s.id}` : "";
  });
  effect(() => {
    void selectedKey.value;
    untrack(() => {
      const first = !opened;
      const back = popped;
      opened = true;
      popped = false;
      if (first || back) return;
      if (!phone.peek()) {
        box.scrollTo({ top: 0, behavior: "instant" });
        return;
      }
      listY = 0;
      scrollTo({ top: 0, behavior: "instant" });
    });
  });

  const restore = (y: number) => {
    if (!phone.peek()) {
      box.scrollTo({ top: y, behavior: "instant" });
      return;
    }
    listY = y;
    if (tab.peek() === "list") scrollTo({ top: y, behavior: "instant" });
  };
  /** 一覧を離れたときの位置と、フォーカスのあった所 */
  let left = 0;
  let focused: Element | null = null;
  router.snapshot<number>({
    capture: () => {
      const y =
        phone.peek() && tab.peek() === "map"
          ? listY
          : listTop(phone.peek(), window, box);
      if (!p.peeking.peek()) {
        left = y;
        focused = document.activeElement;
      }
      return y;
    },
    restore,
  });
  // 先出しを出したら先頭へ。読めなかった・読み終える前に戻ったときは、一覧を離れた位置へ帰す
  let shown = false;
  effect(() => {
    if (p.peeking.value === shown) return;
    shown = p.peeking.value;
    untrack(() => {
      if (shown) restore(0);
      else if (!box.querySelector('[data-html="detail"]')?.hasChildNodes()) {
        restore(left);
        if (document.activeElement === document.body)
          (focused as HTMLElement | null)?.focus({ preventScroll: true });
      }
    });
  });
}
