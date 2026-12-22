/**
 * **強震モニタ**。防災科研の「リアルタイム震度」(地表) の画像を、公式のページと同じく
 * 背景の地図と凡例に重ねて、そのまま出す窓。地図の左下の小さな枠、広い形の利用者のメニュー、スマホの形の下のタブ、
 * 緊急地震速報の詳しい内容から開く。
 *
 * - 画像は小さな枠と同じ 1 つの仕組み (`feed`) が読み、同じ 1 枚を出す
 * - 「地図の左下に小さく出す」(`mini`) で、小さな枠を隠したのを戻せる
 * - 閉じるのは左下の「閉じる」・幕・Esc
 */
import { jstSeconds } from "#lib/format.ts";
import { KMONI_URL, LMONI_URL } from "#lib/kmoni.ts";
import { KMONI_NOTE } from "#lib/notice.ts";

import { modal } from "../dialogs/modal.ts";
import { isPublic } from "../public.ts";
import { when } from "../when.ts";
import { h } from "../h.ts";
import { icon } from "../icon.ts";
import { effect, onCleanup, root, untrack } from "../signal.ts";
import type { KmoniFeed } from "../state/kmoni-feed.ts";
import { kmoniFigure } from "./figure.ts";

export interface KmoniDialogProps {
  open: () => boolean;
  onclose: () => void;
  feed: KmoniFeed;
  /** 地図の左下に小さく出すか (端末に覚える) */
  mini: () => boolean;
  setMini: (on: boolean) => void;
}

/** 窓の下に置く公式のページ (強震モニタは HTTP だけ。開くだけで、画像は読まない) */
const OFFICIAL = [
  { name: "強震モニタ", href: KMONI_URL, testid: "kmoni-official" },
  { name: "長周期地震動モニタ", href: LMONI_URL, testid: undefined },
];

export function mount(el: HTMLElement, p: KmoniDialogProps): () => void {
  return root((dispose) => {
    const { feed } = p;
    const shown = () => feed.shown;
    const playLabel = () =>
      feed.playing ? "自動の再読み込みを止める" : "1 秒ごとに再読み込み";
    const play = h("button", {
      type: "button",
      class: "ghost small play",
      "aria-label": playLabel,
      title: playLabel,
      onclick: () => (feed.playing = !feed.playing),
      "data-testid": "kmoni-play",
    });
    effect(() => play.replaceChildren(icon(feed.playing ? "pause" : "play")));
    const mini: HTMLInputElement = h("input", {
      type: "checkbox",
      role: "switch",
      "data-testid": "kmoni-mini-pref",
      onchange: () => p.setMini(mini.checked),
    });
    effect(() => {
      mini.checked = p.mini();
    });
    const m = modal({
      open: p.open,
      onclose: p.onclose,
      labelledby: "kmoni-title",
      rootClass: "c-kmoni",
      children: () => [
        h("h1", { id: "kmoni-title" }, "強震モニタ"),
        h(
          "p",
          { class: "small muted", "data-testid": "kmoni-time" },
          "地表のリアルタイム震度",
          () => {
            const s = shown();
            return s ? `・${jstSeconds(s.at)}` : "";
          },
        ),
        when(p.open, () =>
          h("div", { class: "figure" }, kmoniFigure(shown, "kmoni")),
        ),
        h(
          "div",
          { class: "stack body" },
          when(
            () => feed.failing,
            () =>
              h(
                "p",
                { class: "tiny", "data-testid": "kmoni-fail" },
                h("span", { class: "warn-mark" }, icon("triangle-alert")),
                () => {
                  const s = shown();
                  return ` 防災科研から新しい画像を読めていません${s ? `。${jstSeconds(s.at)} の画像を出しています` : ""}。端末の時計がずれていると読めないことがあります。`;
                },
              ),
          ),
          when(
            () => feed.still && !feed.playing,
            () =>
              h(
                "p",
                { class: "tiny muted", "data-testid": "kmoni-still" },
                "この端末では自動で再読み込みしません。▶ を押すと 1 秒ごとに再読み込みします。",
              ),
          ),
          h("p", { class: "small" }, KMONI_NOTE),
          // 地図の左下の小さな枠を出すか (端末に覚える。隠していても、緊急地震速報が出ている間は出す)
          // 公開モードでは出さないので、選ばせない (防災科研への読み込みが見る人の数だけ増える)
          isPublic()
            ? null
            : h(
                "label",
                { class: "small" },
                mini,
                " 地図の左下に小さく出す (緊急地震速報が出ている間はいつも出す)",
              ),
          h(
            "p",
            { class: "tiny muted", "data-testid": "kmoni-credit" },
            "出典：防災科学技術研究所 強震モニタ・長周期地震動モニタ (K-NET・KiK-net)。画像はこのブラウザが防災科研から直接読み、そのまま出しています。",
          ),
          h(
            "ul",
            { class: "small links" },
            OFFICIAL.map((o) =>
              h(
                "li",
                null,
                h(
                  "a",
                  {
                    href: o.href,
                    target: "_blank",
                    rel: "noopener noreferrer",
                    "data-testid": o.testid,
                  },
                  `${o.name} (公式のページ)`,
                  icon("external-link", 0.875),
                ),
              ),
            ),
          ),
        ),
      ],
    });
    m.dialog.querySelector(".modal-foot")?.append(play);
    // 開くたびに、止まっていて自動で読まない端末なら、止めたまま 1 枚だけ読み直す
    // (小さな枠が前に読んだ古い 1 枚を出し続けない)
    effect(() => {
      if (p.open()) untrack(() => feed.opened());
    });
    el.append(m.dialog);
    m.sync();
    onCleanup(() => m.dialog.remove());
    return dispose;
  });
}
