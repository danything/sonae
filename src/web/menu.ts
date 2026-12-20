/**
 * **開いたり閉じたりするメニュー** (`Menu.svelte` を写したもの。振る舞いの説明はそちら)。部品の書き方の見本でもある。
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
 * TS からは `mount(el, { open, … })` (`open` は開け閉めを双方向に写す signal。Svelte の `bind:open`)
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

/** CSS anchor positioning が使えるか。使えないブラウザでは位置を JS で決める */
const anchorSupported = () =>
  typeof CSS !== "undefined" && CSS.supports("position-area", "top");

/** 外を押した押下を、閉じるだけにして下へ渡さない (Menu.svelte の swallowPress) */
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
const GAP = 4;
const PADDING = 4;
const sizeOf = (el: HTMLElement) => `${el.offsetWidth}x${el.offsetHeight}`;

/** `el` はメニューの枠 (`popover`)。引き金は `popovertarget` がこの id のボタン。止める関数を返す */
export function mount(el: HTMLElement, props: MenuProps = {}): () => void {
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
    let placed = "";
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

    function place(): void {
      if (!el.matches(":popover-open")) return;
      const style = el.style;
      if (anchorSupported()) {
        for (const name of [
          "position-area",
          "position-try-fallbacks",
          "inset",
          "margin",
          "top",
          "left",
          "min-width",
          "max-height",
        ])
          style.removeProperty(name);
        placed = sizeOf(el);
        return;
      }
      const button = trigger();
      if (!button) return;
      const scrolled = el.scrollTop;
      const at = button.getBoundingClientRect();
      const r = document.documentElement;
      const box = new DOMRect(0, 0, r.clientWidth, r.clientHeight);
      style.setProperty("position-area", "none");
      style.setProperty("position-try-fallbacks", "none");
      style.setProperty("inset", "auto");
      style.setProperty("margin", "0");
      style.setProperty("top", "0");
      style.setProperty("left", "0");
      style.setProperty("min-width", `${at.width}px`);
      style.removeProperty("max-height");
      const width = el.offsetWidth;
      const height = el.offsetHeight;
      const above = at.top - GAP - (box.top + PADDING);
      const below = box.bottom - PADDING - (at.bottom + GAP);
      let up = side === "top";
      if (up && height > above && below > above) up = false;
      else if (!up && height > below && above > below) up = true;
      const room = Math.max(0, up ? above : below);
      const top = up ? at.top - GAP - Math.min(height, room) : at.bottom + GAP;
      const wanted = align === "start" ? at.left : at.right - width;
      const left = Math.max(
        box.left + PADDING,
        Math.min(wanted, box.right - PADDING - width),
      );
      style.setProperty("max-height", `${room}px`);
      style.setProperty("top", `${top}px`);
      style.setProperty("left", `${left}px`);
      el.scrollTop = scrolled;
      placed = sizeOf(el);
    }

    // 枠の開け閉めを open に写す (beforetoggle で。Menu.svelte の説明)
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
        place();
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

    // 開いている間: 外を押したら閉じる・Esc で閉じる・画面が動いたら置き直す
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
      const update = (event: Event) => {
        if (event.target instanceof Node && el.contains(event.target)) return;
        place();
      };
      const resized =
        typeof ResizeObserver === "undefined"
          ? undefined
          : new ResizeObserver(() => {
              if (sizeOf(el) !== placed) place();
            });
      resized?.observe(el);
      window.addEventListener("pointerdown", ondown, true);
      document.addEventListener("keydown", onkey);
      window.addEventListener("resize", update);
      window.addEventListener("scroll", update, true);
      return () => {
        resized?.disconnect();
        window.removeEventListener("pointerdown", ondown, true);
        document.removeEventListener("keydown", onkey);
        window.removeEventListener("resize", update);
        window.removeEventListener("scroll", update, true);
      };
    });
    return dispose;
  });
}

/** `[data-menu]` を全部動かす (HTML だけで書いたメニュー)。止める関数を返す */
export function mountMenus(scope: ParentNode = document): () => void {
  const stops = [...scope.querySelectorAll<HTMLElement>("[data-menu]")].map(
    (el) => mount(el),
  );
  return () => {
    for (const s of stops) s();
  };
}
