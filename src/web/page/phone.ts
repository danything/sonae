/**
 * スマホの形の下のタブと、そのすぐ上の操作の 1 行 (dock)。dock は一覧のタブでは種類で絞るチップ、地図のタブでは選んでいるもの
 * (無ければ命に関わるいま出ているもの、それも無ければ選び方の案内)。受信に問題があるときは右端に注意の印
 */
import { jst, quakeName } from "#lib/format.ts";

import { h } from "../h.ts";
import { icon } from "../icon.ts";
import { intensity } from "../parts/labels.ts";
import { signal, untrack } from "../signal.ts";
import {
  accountItems,
  evacItem,
  kindChips,
  menu,
  themeItems,
  troubleMenu,
} from "./bits.ts";
import { show, when } from "./dom.ts";
import { quakeTime, type Page } from "./state.ts";

type DockBranch = "chips" | "selected" | "quake" | "pin" | "hint";

function dockBranch(p: Page): DockBranch {
  if (p.tab.value === "list") return "chips";
  if (p.v.value.selected && !p.selQuake.value) return "selected";
  if (p.mapQuake.value) return "quake";
  if (p.dockPin.value) return "pin";
  return "hint";
}

const toList = (p: Page) => () => {
  p.tab.value = "list";
};

/** `dock` は `[data-slot="dock"]` (サーバーが描いた枠) */
export function mountDock(dock: HTMLElement, p: Page): void {
  // サーバー (Dock.cshtml) が開いたときの形を描いている。TS が描き直すので外す (配線の組が bind に移すまで)
  dock.replaceChildren();
  const eewTone = (red: boolean) => (red ? " eew-warning" : " eew-forecast");
  when(
    dock,
    () => {
      const b = dockBranch(p);
      // 地震は種類ごとに震度のラベルを作り直す (ラベルは中身を追わない)
      return b === "quake" ? `quake|${p.mapQuake.value?.maxInt}` : b;
    },
    (key) => {
      const b = key.split("|")[0] as DockBranch;
      switch (b) {
        case "chips":
          return kindChips(p, "scroll");
        case "selected": {
          // 地震でないものを選んでいる。押すと一覧のタブの詳しい内容へ。いま出ている緊急地震速報 (警報) は状態の赤で塗る
          const cls = () => {
            const e = p.selEew.value;
            const live = p.selEewLive.value;
            const tone =
              live && e ? eewTone(!e.cancelled && e.kind === "warning") : "";
            return `dock-quake dock-selected${tone}`;
          };
          const button = h("button", {
            type: "button",
            class: cls,
            onclick: toList(p),
            "data-testid": "dock-selected",
          });
          show(
            button,
            () => p.selEew.value !== null,
            () => icon("triangle-alert", 1),
          );
          button.append(
            h("span", { class: "truncate" }, () => p.dockText.value),
          );
          return button;
        }
        case "quake": {
          const q = untrack(() => p.mapQuake.value);
          return h(
            "a",
            {
              class: "dock-quake",
              href: () => {
                const m = p.mapQuake.value;
                return m ? p.hrefOf("quake", m.id) : undefined;
              },
              onclick: toList(p),
            },
            intensity({ int: q?.maxInt, size: "sm" }),
            h("span", { class: "truncate" }, () => {
              const m = p.mapQuake.value;
              return m ? `${quakeName(m)}・${jst(quakeTime(m))}` : "";
            }),
          );
        }
        case "pin":
          // 何も選んでいないが、命に関わるものが出ている。押すとその詳しい内容へ
          return h(
            "a",
            {
              class: () =>
                `dock-quake dock-selected${eewTone(p.dockPin.value?.red ?? false)}`,
              href: () => {
                const pin = p.dockPin.value;
                return pin ? p.hrefOf(pin.kind, pin.id) : undefined;
              },
              onclick: toList(p),
              "data-testid": "dock-pin",
            },
            icon("triangle-alert", 1),
            h(
              "span",
              { class: "truncate" },
              () => p.dockPin.value?.label ?? "",
            ),
          );
        case "hint":
          // 何も選んでいない。地図に地震は出さないので、選び方を言う (dock の高さは変えない)
          return h(
            "span",
            { class: "dock-quake muted small", "data-testid": "dock-hint" },
            "一覧から選ぶと、地図とここに出ます",
          );
      }
    },
  );
  const dockMenu = signal(false);
  show(
    dock,
    () => p.trouble.value,
    () => troubleMenu(p, dockMenu, false),
  );
}

/** `bar` は `[data-slot="tabbar"]` (サーバーが描いた `<nav class="tabbar">`) */
export function mountTabbar(bar: HTMLElement, p: Page): void {
  // サーバー (Tabbar.cshtml) が開いたときの形を描いている。TS が描き直すので外す (配線の組が bind に移すまで)
  bar.replaceChildren();
  const tab = (name: "map" | "list", label: string, ic: "map" | "list") =>
    h(
      "button",
      {
        type: "button",
        class: "tab",
        "aria-current": () => (p.tab.value === name ? "page" : undefined),
        onclick: () => {
          p.tab.value = name;
        },
        "data-testid": `tab-${name}`,
      },
      icon(ic),
      h("span", null, label),
    );
  bar.append(tab("map", "地図", "map"), tab("list", "一覧", "list"));
  // よく使うもの (通知・強震モニタ) はタブに出す。タブに出したものは「その他」に入れない
  const user = untrack(() => p.user.value);
  if (user)
    bar.append(
      h(
        "button",
        {
          type: "button",
          class: "tab",
          "aria-haspopup": "dialog",
          "data-dialog-open": "push",
          "data-testid": "tab-push",
        },
        icon("bell"),
        h("span", null, "通知"),
      ),
    );
  bar.append(
    h(
      "button",
      {
        type: "button",
        class: "tab",
        "aria-haspopup": "dialog",
        "data-dialog-open": "kmoni",
        "data-testid": "tab-kmoni",
      },
      icon("activity"),
      h("span", null, "強震モニタ"),
    ),
  );
  const more = signal(false);
  const [trigger, el] = menu(
    h(
      "button",
      { type: "button", class: "tab", "data-testid": "tab-more" },
      icon("ellipsis"),
      h("span", null, "その他"),
    ),
    { open: more, side: "top", align: "end", nav: true },
  );
  if (user) el.append(h("p", { class: "menu-head" }, user.name));
  const evacAt = document.createTextNode("");
  el.append(evacAt);
  evacItem(p, false, el, evacAt);
  el.append(
    h("a", { class: "menu-item", href: () => p.aboutHref.value }, "出典と注意"),
    h("div", { class: "menu-gap" }),
  );
  for (const n of themeItems(el)) if (n instanceof Node) el.append(n);
  const account = accountItems(p, false);
  if (Array.isArray(account))
    for (const n of account) if (n instanceof Node) el.append(n);
  bar.append(h("div", { class: "tab-more" }, trigger, el));
}
