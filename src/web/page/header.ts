/**
 * 広い形のヘッダー (サーバーが描いた枠) に足すもの: 地名で絞る欄・受信の注意の印・「出典と注意」のリンクの query・通知の窓と
 * 強震モニタの窓を開くボタン・利用者のメニューの避難情報。ヘッダーの下には、ブラウザが音を止めているときの帯と、読み上げ中断を出す
 */
import { mutedText } from "#lib/alert.ts";

import { h } from "../h.ts";
import { icon } from "../icon.ts";
import { searchField } from "../parts/search-field.ts";
import { effect, onCleanup, signal } from "../signal.ts";
import { evacItem, troubleMenu } from "./bits.ts";
import { show } from "./dom.ts";
import type { Page } from "./state.ts";

/** `shell` は外枠 (`.shell`) */
export function mountHeader(shell: HTMLElement, p: Page): void {
  const header = shell.querySelector<HTMLElement>(".navbar");
  const search = shell.querySelector<HTMLElement>('[data-slot="search"]');
  if (search)
    search.append(
      searchField({ value: p.query, onplace: (place) => p.pickPlace(place) }),
    );

  const actions = header?.querySelector<HTMLElement>(".actions");
  if (actions) {
    // 受信に問題があるときだけの注意の印。押すと情報源ごとの受信をメニューの箱で出す
    const statusMenu = signal(false);
    show(
      actions,
      () => p.trouble.value,
      () => troubleMenu(p, statusMenu, true),
      actions.firstChild,
    );
    const about = actions.querySelector<HTMLAnchorElement>(
      'a[href^="/?about"], a[href*="about="]',
    );
    if (about)
      effect(() => {
        about.setAttribute("href", p.aboutHref.value);
      });
    on(actions.querySelector('[data-testid="push-open"]'), () => {
      p.pushOpen.value = true;
    });
  }

  const userMenu = shell.querySelector<HTMLElement>("#menu-user");
  if (userMenu) {
    on(userMenu.querySelector('[data-testid="kmoni"]'), () => {
      p.kmoniOpen.value = true;
    });
    // 避難情報は強震モニタの次 (仕切りの前)
    evacItem(p, true, userMenu, userMenu.querySelector(".menu-gap"));
  }

  // ヘッダーのすぐ下 (スマホの形は画面の上の端) の帯。音か読み上げがオンなのに、ブラウザが音を止めている
  const after = header?.nextSibling ?? shell.querySelector("main");
  const a = p.alerter;
  show(
    shell,
    () => a.blocked,
    () => {
      const m = () =>
        mutedText(
          { sound: a.settings.sound, speech: a.settings.speech && a.canSpeak },
          a.notifying,
        );
      return h(
        "button",
        {
          type: "button",
          class: "mute-band",
          onclick: () => a.unlock(),
          "data-testid": "sound-blocked",
        },
        icon("volume-x", 1.25),
        h(
          "span",
          { class: "mute-text" },
          h("span", { class: "mute-head" }, () => m().head),
          h("span", { class: "mute-body" }, () => m().body),
        ),
        h("span", { class: "mute-action" }, "音を出す"),
      );
    },
    after ?? null,
  );
  // 読み上げている間だけ浮かせる。押すといまの読み上げを止める (Esc でも止まる)
  show(
    shell,
    () => a.reading,
    () =>
      h(
        "button",
        {
          type: "button",
          class: "small speech-stop",
          onclick: () => a.stopReading(),
          "aria-keyshortcuts": "Escape",
          title: "読み上げ中断 (Esc)",
          "data-testid": "speech-stop",
        },
        icon("square", 1),
        " 読み上げ中断",
      ),
    shell.querySelector("main"),
  );
}

/** サーバーが描いたボタンに押したときの動きを付ける */
function on(el: Element | null, fn: () => void): void {
  if (!el) return;
  el.addEventListener("click", fn);
  onCleanup(() => el.removeEventListener("click", fn));
}
