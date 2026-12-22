/**
 * **地図の左下の小さな強震モニタ**。「強震モニタ」の窓と同じ 3 枚重ねの図を縮めて出すだけ
 * (画像は変えない。角も切らない)。読み込みは窓と同じ 1 つの仕組み (`feed`) で、窓が開いていても同じ 1 枚を出す。押すと窓が開く。
 * 出典は短く「防災科研 強震モニタ」とし、正式な出典・公式のページへのリンク・注意文は窓に出す (注意文は枠の title にも入れる)
 *
 * - 止まっているときは、図の真ん中に ▶ を出す。押したらフォーカスを図へ移す (▶ は消えるため)。止めるのは窓の ⏸
 * - 続けて読めていないときは、図の右上に注意の三角を出し、図のボタンの名前にも足す
 * - 隠すボタン (`onhide`) は、置く側が渡したときだけ出す (緊急地震速報が出ている間は隠せない)
 * - 置き場所 (地図の左下) は置く側が決める (`mountKmoniSlot`)
 */
import { kmoniMiniShown } from "#lib/kmoni.ts";
import { KMONI_NOTE } from "#lib/notice.ts";

import {
  hideKmoniMini,
  kmoniFeed,
  kmoniMiniPref,
  kmoniOpen,
  miniShown,
} from "../dialogs/state.ts";
import { when } from "../when.ts";
import { h } from "../h.ts";
import { icon } from "../icon.ts";
import {
  computed,
  effect,
  onCleanup,
  type ReadSignal,
  root,
  signal,
} from "../signal.ts";
import type { KmoniFeed } from "../state/kmoni-feed.ts";
import { isPublic } from "../public.ts";
import { kmoniFigure } from "./figure.ts";

export interface KmoniMiniProps {
  feed: KmoniFeed;
  onopen: () => void;
  /** 渡したときだけ隠すボタンを出す (読み直す。緊急地震速報が出ている間は undefined を返す) */
  onhide?: () => (() => void) | undefined;
}

export function mount(el: HTMLElement, p: KmoniMiniProps): () => void {
  return root((dispose) => {
    const { feed } = p;
    const label = () =>
      feed.failing
        ? "強震モニタを開く (防災科研から新しい画像を読めていません)"
        : "強震モニタを開く";
    const open = h(
      "button",
      {
        type: "button",
        class: "open",
        "aria-haspopup": "dialog",
        "aria-label": label,
        title: () => `${label()}。${KMONI_NOTE}`,
        onclick: () => p.onopen(),
      },
      kmoniFigure(() => feed.shown, "kmoni-mini"),
    );
    const hide = computed(() => p.onhide?.());
    const root_ = h(
      "div",
      {
        class: "kmoni-mini c-kmoni-mini",
        role: "group",
        "aria-label": "小さな強震モニタ",
        "data-testid": "kmoni-mini",
      },
      open,
      // 続けて読めていない (止まった端末では、読み直しもやめている)。詳しくは窓に出す。名前は図のボタンに足してある
      when(
        () => feed.failing,
        () =>
          h(
            "span",
            {
              class: "fail",
              "aria-hidden": "true",
              "data-testid": "kmoni-mini-fail",
            },
            icon("triangle-alert", 0.875),
          ),
      ),
      when(
        () => !feed.playing,
        () =>
          h(
            "button",
            {
              type: "button",
              class: "play",
              "aria-label": "1 秒ごとに再読み込み",
              title: "1 秒ごとに再読み込み",
              onclick: () => {
                feed.playing = true;
                open.focus();
              },
              "data-testid": "kmoni-mini-play",
            },
            icon("play", 1),
          ),
      ),
      h(
        "div",
        { class: "foot" },
        h(
          "span",
          {
            class: "credit",
            title:
              "出典：防災科学技術研究所 強震モニタ・長周期地震動モニタ (K-NET・KiK-net)",
          },
          "防災科研 強震モニタ",
        ),
        when(
          () => hide.value,
          () =>
            h(
              "button",
              {
                type: "button",
                class: "hide",
                "aria-label": "小さな強震モニタを隠す",
                title: "隠す (「強震モニタ」の窓から戻せます)",
                onclick: () => hide.peek()?.(),
                "data-testid": "kmoni-mini-hide",
              },
              icon("x", 0.875),
            ),
        ),
      ),
    );
    el.append(root_);
    onCleanup(() => root_.remove());
    return dispose;
  });
}

export interface KmoniSlotProps {
  /** 緊急地震速報 (取消を除く) が出ているか (隠していても出し、隠すボタンを出さない) */
  eew: () => boolean;
  /** スマホの形か */
  phone: () => boolean;
  /** スマホの形で地図のタブを出しているか */
  mapTab: () => boolean;
}

/**
 * 地図の左下に `<div class="kmoni-slot">` を置き、出すときだけ小さな強震モニタを描く。
 * `parent` の末尾に足す (地図の後)。置いた枠は `slot` で読める (地図の吹き出しと寄せる範囲は、ここを避ける)
 */
export function mountKmoniSlot(
  parent: HTMLElement,
  p: KmoniSlotProps,
): { slot: ReadSignal<HTMLDivElement | null>; dispose: () => void } {
  const current = signal<HTMLDivElement | null>(null);
  const dispose = root((d) => {
    // 緊急地震速報が出ている間は、隠していても出す (公開モードでは、選んだ人にだけ出す)
    const forced = () => !isPublic() && p.eew();
    const shown = computed(() =>
      kmoniMiniShown({
        hidden: !kmoniMiniPref.value,
        eew: forced(),
        phone: p.phone(),
        mapTab: p.mapTab(),
      }),
    );
    effect(() => {
      if (!shown.value) return;
      const slot = h("div", { class: "kmoni-slot" });
      parent.append(slot);
      current.value = slot;
      miniShown.value = true;
      const stop = mount(slot, {
        feed: kmoniFeed(),
        onopen: () => (kmoniOpen.value = true),
        onhide: () => (forced() ? undefined : hideKmoniMini),
      });
      return () => {
        stop();
        slot.remove();
        current.value = null;
        miniShown.value = false;
      };
    });
    return d;
  });
  return { slot: current, dispose };
}
