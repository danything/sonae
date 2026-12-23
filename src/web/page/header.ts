/**
 * ヘッダーのすぐ下に出す、ブラウザだけで決まる帯: ブラウザが音を止めているときの帯と、読み上げ中断のボタン
 * (ヘッダーそのものはサーバーの Page.cshtml が描き、値は page の組が bind で入れる)
 */
import { mutedText } from "#lib/alert.ts";
import { writePref } from "#lib/prefs.ts";

import { h } from "../h.ts";
import { icon } from "../icon.ts";
import { effect } from "../signal.ts";
import { show } from "./dom.ts";
import type { Page } from "./state.ts";

/** `shell` は外枠 (`.shell`) */
export function mountBands(shell: HTMLElement, p: Page): void {
  // 公開モードの断り書き (サーバーが描く)。閉じたら端末に覚える (次からは Page.cshtml の頭のスクリプトが隠す)
  const note = shell.querySelector<HTMLElement>(".public-note");
  note?.querySelector("button")?.addEventListener("click", () => {
    writePref("public.note", "1");
    note.remove();
  });
  // 運営者からの知らせ (公開モード)
  const site = shell.querySelector<HTMLElement>(".site-note");
  const eew = site?.querySelector<HTMLElement>('[data-note="eew"]');
  const text = site?.querySelector<HTMLElement>('[data-note="notice"]');
  if (site && eew && text)
    effect(() => {
      const s = p.live.site;
      if (!s) return;
      eew.hidden = s.eew;
      text.hidden = s.notice === null;
      if (text.textContent !== (s.notice ?? "")) text.textContent = s.notice;
      site.hidden = eew.hidden && text.hidden;
    });
  const header = shell.querySelector<HTMLElement>(".navbar");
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
  // 読み上げている間だけ浮かせる。押すといまの読み上げを止める (Esc でも止まる)。
  // 詳しい内容の「止める」(page/listen.ts) が見えていれば、そちらに任せる
  show(
    shell,
    () => a.reading && !p.stopInView.value,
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
