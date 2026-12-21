/**
 * **開いたり閉じたりするメニュー。** 画面のメニューはどれもこれ 1 つで作る。部品の書き方の見本でもある。
 *
 * - 枠はブラウザの `popover` (`manual`)。最前面 (top layer) に出るので、ほかの重なりに隠れない。位置は CSS の
 *   anchor positioning (`app.css` の `.menu`)
 * - 外を押したら閉じるだけで、その押下は下へ渡さない (`swallowPress`)。`auto` の light dismiss に任せると、
 *   閉じると同時に下のボタンや地図にも届く。引き金は外に数えない
 * - Esc はこちらで受けて `preventDefault` する。popover に任せると、外側で Esc を受けるもの (開いている `<dialog>`) まで閉じる
 * - キーボード: 引き金で Enter / Space / ↓ (↑ なら末尾から)、中は ↑↓・Home・End で動き、Esc で閉じて引き金へ戻る。
 *   キーボードで開いたときだけ先頭の項目に入る (WAI-ARIA の menu button)。項目には `menu-item` の class を付ける
 *
 * HTML だけで書ける (Razor からも使える):
 *
 * ```html
 * <button type="button" class="ghost small" popovertarget="user-menu">メニュー</button>
 * <div id="user-menu" class="menu" popover="manual" data-menu data-align="end">
 *   <button type="button" role="menuitem" class="menu-item">…</button>
 * </div>
 * <script type="module">import { mountMenus } from "…/menu.js"; mountMenus();</script>
 * ```
 *
 * 引き金は `popovertarget` で結ぶので、スクリプトが動く前でも開く。`data-side` (top / bottom)・`data-align` (start / end)・
 * `data-nav` (リンクを並べるだけのナビ。role を付けない)・`data-focus-on-open="false"` で形を決める。
 * TS からは `mount(el, { open, … })` (`open` は開け閉めを双方向に写す signal)
 */
import {
  effect,
  onCleanup,
  root,
  type Signal,
  signal,
  untrack,
} from "./signal.ts";

export interface MenuProps {
  open?: Signal<boolean>;
  side?: "top" | "bottom";
  align?: "start" | "end";
  nav?: boolean;
  /** 開いたときに中へフォーカスを移すか。関数なら開くたびに聞く (地図の「重ねる」は乗せて開いたときだけ移さない) */
  focusOnOpen?: boolean | (() => boolean);
  /** 閉じ終えたとき (引っ込む動きが済んで、枠が消えてから) */
  onclosed?: () => void;
}

/**
 * 外を押した押下を、閉じるだけにして下へ渡さない。同じ押下の mousedown (フォーカスの移動・文字の選択)・pointerup・
 * mouseup・click も止め、click (か押下の取り消し・次の押下・キー入力) で外す
 */
function swallowPress(first: PointerEvent): void {
  first.preventDefault();
  first.stopPropagation();
  const types = ["mousedown", "pointerup", "mouseup", "click"] as const;
  const stop = (event: Event) => {
    event.preventDefault();
    event.stopPropagation();
    if (event.type === "click") done();
  };
  const done = () => {
    for (const type of types) window.removeEventListener(type, stop, true);
    window.removeEventListener("pointercancel", done, true);
    window.removeEventListener("pointerdown", done, true);
    window.removeEventListener("keydown", done, true);
  };
  for (const type of types) window.addEventListener(type, stop, true);
  window.addEventListener("pointercancel", done, true);
  window.addEventListener("pointerdown", done, true);
  window.addEventListener("keydown", done, true);
}

let uid = 0;
/** 動かしているメニューの枠 (mountMenus が 2 度動かさないため) */
const mounted = new WeakSet<HTMLElement>();

/** `el` はメニューの枠 (`popover`)。引き金は `popovertarget` がこの id のボタン。止める関数を返す */
export function mount(el: HTMLElement, props: MenuProps = {}): () => void {
  mounted.add(el);
  return root((dispose) => {
    const d = el.dataset;
    const side = props.side ?? (d.side === "top" ? "top" : "bottom");
    const align = props.align ?? (d.align === "end" ? "end" : "start");
    const nav = props.nav ?? d.nav !== undefined;
    const focusOnOpen = () =>
      typeof props.focusOnOpen === "function"
        ? props.focusOnOpen()
        : (props.focusOnOpen ?? d.focusOnOpen !== "false");
    const open = props.open ?? signal(false);
    if (!el.id) el.id = `menu-w${++uid}`;
    const triggerId = `${el.id}-trigger`;
    const anchor = `--${el.id}`;
    const trigger = () =>
      document.getElementById(triggerId) ??
      document.querySelector<HTMLElement>(
        `[popovertarget="${CSS.escape(el.id)}"]`,
      );
    const t0 = trigger();
    if (t0) {
      t0.id ||= triggerId;
      if (!nav) t0.setAttribute("aria-haspopup", "menu");
      t0.setAttribute("aria-controls", el.id);
      t0.style.setProperty("anchor-name", anchor);
    }
    el.setAttribute("popover", "manual");
    if (!nav) {
      el.setAttribute("role", "menu");
      el.setAttribute("aria-labelledby", t0?.id ?? triggerId);
    }
    el.tabIndex = -1;
    el.classList.add("menu");
    el.style.setProperty("position-anchor", anchor);
    el.dataset.side = side;
    el.dataset.align = align;

    let byPointer = false;
    let fromEnd = false;
    let shown = false;
    const items = () => [...el.querySelectorAll<HTMLElement>(".menu-item")];

    effect(() => {
      const t = trigger();
      if (t) t.setAttribute("aria-expanded", String(open.value));
    });
    effect(() => {
      const want = open.value;
      if (want === shown) return;
      if (want) el.showPopover();
      else el.hidePopover();
    });

    // 枠の開け閉めを open に写す。toggle は後のタスクで届くので、beforetoggle で写す (待つと、その間に押した Esc を
    // 受けられず、閉じた後に遅れてフォーカスを引き金へ戻して横取りする)
    const onbefore = (event: Event) => {
      shown = (event as ToggleEvent).newState === "open";
      if (!shown && el.contains(document.activeElement))
        trigger()?.focus({ preventScroll: true });
      open.value = shown;
    };
    const ontoggle = () => {
      shown = el.matches(":popover-open");
      open.value = shown;
      if (shown) {
        const list = items();
        if (focusOnOpen() && !el.contains(document.activeElement)) {
          const target = byPointer ? el : fromEnd ? list.at(-1) : list[0];
          (target ?? el).focus({ preventScroll: true });
        }
      } else {
        void Promise.allSettled(el.getAnimations().map((a) => a.finished)).then(
          () => {
            if (!el.matches(":popover-open")) props.onclosed?.();
          },
        );
      }
      byPointer = false;
      fromEnd = false;
    };
    const onTriggerDown = () => {
      byPointer = true;
    };
    const onTriggerKey = (event: KeyboardEvent) => {
      if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
      event.preventDefault();
      fromEnd = event.key === "ArrowUp";
      if (untrack(() => open.value)) {
        const list = items();
        (fromEnd ? list.at(-1) : list[0])?.focus();
        fromEnd = false;
      } else open.value = true;
    };
    const onkeydown = (event: KeyboardEvent) => {
      const list = items();
      if (list.length === 0) return;
      const at = list.indexOf(document.activeElement as HTMLElement);
      let next: HTMLElement | undefined;
      switch (event.key) {
        case "ArrowDown":
          next = list[(at + 1) % list.length];
          break;
        case "ArrowUp":
          next = list[at <= 0 ? list.length - 1 : at - 1];
          break;
        case "Home":
          next = list[0];
          break;
        case "End":
          next = list.at(-1);
          break;
        case "Tab":
          if (!nav) event.preventDefault();
          return;
        default:
          return;
      }
      event.preventDefault();
      next?.focus();
    };
    const onclick = (event: MouseEvent) => {
      if ((event.target as Element).closest(".menu-item") !== null)
        open.value = false;
    };
    const onpointermove = (event: PointerEvent) => {
      if (event.pointerType !== "mouse") return;
      const item = (event.target as Element).closest<HTMLElement>(".menu-item");
      if (item !== null && item !== document.activeElement)
        item.focus({ preventScroll: true });
    };
    const onpointerleave = (event: PointerEvent) => {
      if (event.pointerType === "mouse" && el.contains(document.activeElement))
        el.focus({ preventScroll: true });
    };
    el.addEventListener("beforetoggle", onbefore);
    el.addEventListener("toggle", ontoggle);
    el.addEventListener("keydown", onkeydown);
    el.addEventListener("click", onclick);
    el.addEventListener("pointermove", onpointermove);
    el.addEventListener("pointerleave", onpointerleave);
    t0?.addEventListener("pointerdown", onTriggerDown);
    t0?.addEventListener("keydown", onTriggerKey);
    onCleanup(() => {
      el.removeEventListener("beforetoggle", onbefore);
      el.removeEventListener("toggle", ontoggle);
      el.removeEventListener("keydown", onkeydown);
      el.removeEventListener("click", onclick);
      el.removeEventListener("pointermove", onpointermove);
      el.removeEventListener("pointerleave", onpointerleave);
      t0?.removeEventListener("pointerdown", onTriggerDown);
      t0?.removeEventListener("keydown", onTriggerKey);
    });

    // 開いている間: 外を押したら閉じる・Esc で閉じる
    effect(() => {
      if (!open.value) return;
      const ondown = (event: PointerEvent) => {
        const target = event.target;
        if (
          target instanceof Node &&
          (el.contains(target) || trigger()?.contains(target))
        )
          return;
        swallowPress(event);
        open.value = false;
      };
      const onkey = (event: KeyboardEvent) => {
        if (event.key !== "Escape" || event.defaultPrevented) return;
        event.preventDefault();
        open.value = false;
      };
      window.addEventListener("pointerdown", ondown, true);
      document.addEventListener("keydown", onkey);
      return () => {
        window.removeEventListener("pointerdown", ondown, true);
        document.removeEventListener("keydown", onkey);
      };
    });
    return dispose;
  });
}

/**
 * `[data-menu]` のうち、まだ動かしていないものを全部動かす (HTML だけで書いたメニューと、bind が型から写したもの)。止める関数を返す
 */
export function mountMenus(scope: ParentNode = document): () => void {
  const stops = [...scope.querySelectorAll<HTMLElement>("[data-menu]")]
    .filter((el) => !mounted.has(el))
    .map((el) => mount(el));
  return () => {
    for (const s of stops) s();
  };
}
