/**
 * 画面のあちこちで使う小さなかけら (+page.svelte の snippet)。メニュー・受信の状態・避難情報・テーマ・ログアウト・種類のチップ
 */
import { troubleLabel } from "#lib/connection.ts";
import { KIND_LABEL, KINDS } from "#lib/view.ts";

import { type Child, h } from "../h.ts";
import { icon } from "../icon.ts";
import { type MenuProps, mount as mountMenu } from "../menu.ts";
import { mount as mountTheme } from "../parts/theme.ts";
import { statusList } from "../dialogs/status-list.ts";
import { onCleanup, type Signal } from "../signal.ts";
import { bool, show } from "./dom.ts";
import type { Page } from "./state.ts";

let uid = 0;

/**
 * メニュー 1 つ (Menu.svelte の引き金と枠)。`trigger` は引き金のボタン (ここで `popovertarget` を付ける)、`children` は中身。
 * 枠の動き (menu.ts) は、2 つが文書に入った後 (次の microtask) に付ける。返すのは並べる 2 つ
 */
export function menu(
  trigger: HTMLElement,
  props: MenuProps & { class?: string },
  ...children: Child[]
): [HTMLElement, HTMLElement] {
  const id = `menu-p${++uid}`;
  trigger.setAttribute("popovertarget", id);
  const el = h(
    "div",
    {
      id,
      class: props.class ? `menu ${props.class}` : "menu",
      popover: "manual",
    },
    ...children,
  );
  afterInsert(() => mountMenu(el, props));
  return [trigger, el];
}

/** 受信の状態の見出しと並び (statusBody) */
export function statusBody(p: Page): Child[] {
  return [
    h("p", { class: "menu-head" }, () => troubleLabel(p.live.connected)),
    statusList({
      connected: () => p.live.connected,
      statuses: () => p.snap.value.statuses,
      relay: () => p.snap.value.relay,
    }),
  ];
}

/** 避難情報 (県のポータルへのリンク)。`menuRole` は置く先が `role="menu"` のメニューか */
export function evacItem(
  p: Page,
  menuRole: boolean,
  parent: Node,
  anchor: Node | null = null,
): void {
  show(
    parent,
    () => p.evacPortal.value !== null,
    () =>
      h(
        "a",
        {
          role: menuRole ? "menuitem" : undefined,
          class: "menu-item evac",
          href: () => p.evacPortal.value?.href,
          target: "_blank",
          rel: "noopener noreferrer",
          "data-testid": "evac-portal",
        },
        () => `避難情報 (${p.evacPortal.value?.name ?? ""}) `,
        icon("external-link", 0.875),
      ),
    anchor,
  );
}

const THEMES = [
  { mode: "dark", label: "暗い" },
  { mode: "light", label: "明るい" },
  { mode: "system", label: "端末に合わせる" },
] as const;

/** テーマの項目 (ナビのメニュー用。押した印は aria-pressed。`parts/theme.ts` が動かす) */
export function themeItems(host: HTMLElement): Child[] {
  const items = [
    h("p", { class: "menu-head" }, "テーマ"),
    ...THEMES.map((t) =>
      h(
        "button",
        { type: "button", class: "menu-item", "data-theme-mode": t.mode },
        t.label,
      ),
    ),
  ];
  afterInsert(() => mountTheme(host, {}));
  return items;
}

/** 文書に入った後 (次の microtask) に `fn` を動かし、持ち主が止まるときに止める */
export function afterInsert(fn: () => () => void): void {
  let stop: (() => void) | undefined;
  let done = false;
  queueMicrotask(() => {
    if (!done) stop = fn();
  });
  onCleanup(() => {
    done = true;
    stop?.();
  });
}

/** ログアウト (開発の利用者と信頼した網からのときは出さない) */
export function accountItems(p: Page, menuRole: boolean): Child {
  const u = p.user.peek();
  if (!u || u.subject === "dev" || u.subject === "trusted-network") return null;
  return [
    h("div", { class: "menu-gap" }),
    h(
      "form",
      { method: "POST", action: "/auth/logout", class: "menu-form" },
      h(
        "button",
        {
          type: "submit",
          role: menuRole ? "menuitem" : undefined,
          class: "menu-item",
          "data-testid": "logout",
        },
        "ログアウト",
      ),
    ),
  ];
}

/**
 * 種類で絞るチップ。「すべて」か 1 つの種類を出す。押すとその種類だけにし、出している種類をもう一度押すと全部に戻す
 */
export function kindChips(p: Page, where: string): HTMLDivElement {
  return h(
    "div",
    { class: `chips ${where}`, role: "group", "aria-label": "出す種類" },
    h(
      "button",
      {
        type: "button",
        class: "chip",
        "aria-pressed": () => bool(p.only.value === null),
        onclick: () => p.pickKind(null),
        "data-testid": "filter-all",
      },
      "すべて ",
      h("span", { class: "num" }, () => p.allCount.value),
    ),
    KINDS.map((k) =>
      h(
        "button",
        {
          type: "button",
          class: "chip",
          "aria-pressed": () => bool(p.only.value === k),
          onclick: () => p.pickKind(k),
          "data-testid": `filter-${k}`,
        },
        `${KIND_LABEL[k]} `,
        h("span", { class: "num" }, () => p.counts.value[k]),
      ),
    ),
  );
}

/** 受信に問題があるときだけの注意の印 (広い形のヘッダーと dock の右端) */
export function troubleMenu(
  p: Page,
  open: Signal<boolean>,
  wide: boolean,
): Child {
  const trigger = wide
    ? h(
        "button",
        {
          type: "button",
          class: "ghost small trouble",
          "data-testid": "trouble",
        },
        icon("triangle-alert", 1),
        () => ` ${troubleLabel(p.live.connected)}`,
      )
    : h(
        "button",
        {
          type: "button",
          class: "ghost icon small dock-more warn",
          "aria-label": () => troubleLabel(p.live.connected, true),
          "data-testid": "dock-trouble",
        },
        icon("triangle-alert"),
      );
  return menu(
    trigger,
    wide
      ? { open, align: "end", class: "status-menu" }
      : { open, side: "top", align: "end", class: "dock-menu" },
    ...statusBody(p),
  );
}
