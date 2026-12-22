/**
 * 窓 (出典と注意・通知・強震モニタ) の開け閉めと、強震モニタの画像を読む 1 つの仕組み。ほかの部品はここの関数で窓を開く。HTML だけで書いたボタンは `data-dialog-open="push|kmoni"`
 * を付ければ、`dialogs` の部品が押されたときに開く。「出典と注意」は URL の `about=1` で開く (`aboutHref` のリンク)
 */
import { readPref, removePref, writePref } from "#lib/prefs.ts";
import { viewHref } from "#lib/view.ts";

import { isPublic } from "../public.ts";
import { computed, root, signal } from "../signal.ts";
import { createKmoniFeed, type KmoniFeed } from "../state/kmoni-feed.ts";

/** 通知の設定の窓 (開いているとき・Web Push・Webhook) */
export const pushOpen = signal(false);
/** 強震モニタの窓 (防災科研のリアルタイム震度) */
export const kmoniOpen = signal(false);
/** 「出典と注意」が開いているか (URL の `about`。`dialogs` の部品が router から写す) */
export const aboutOpen = signal(false);
/** 地図の左下の小さな強震モニタを描いているか (`kmoni/mini.ts` の mount の間 true) */
export const miniShown = signal(false);

/**
 * 地図の左下の小さな強震モニタを出すか (端末に覚える。既定で出す)。隠していても、緊急地震速報が出ている間は出す
 * (`kmoniMiniShown`。決めるのは置く側)
 */
// 公開モードは既定で出さない (見る人の数だけ防災科研への読み込みが増える)
const miniDefault = !isPublic();
export const kmoniMiniPref = signal(
  (readPref("kmoni.mini") ?? (miniDefault ? "on" : "off")) !== "off",
);
export function setKmoniMini(on: boolean): void {
  kmoniMiniPref.value = on;
  if (on === miniDefault) removePref("kmoni.mini");
  else writePref("kmoni.mini", on ? "on" : "off");
}

/** どれかの窓が開いているか (自動で開くときの `dialog`) */
export const dialogOpen = computed(
  () => aboutOpen.value || pushOpen.value || kmoniOpen.value,
);

export type DialogName = "push" | "kmoni";

export function openDialog(name: DialogName): void {
  (name === "push" ? pushOpen : kmoniOpen).value = true;
}

/** 自動で開くときに窓を閉じる (`plan.closeDialog`。「出典と注意」は移る先の URL で閉じる) */
export function closeDialogs(): void {
  pushOpen.value = false;
  kmoniOpen.value = false;
}

/** 「出典と注意」を開くリンク (いまの query を残す) */
export const aboutHref = (url: URL): string =>
  viewHref(url.searchParams, { about: "1" });

let feed: KmoniFeed | undefined;
/** 強震モニタの画像を読む 1 つの仕組み (窓と小さな枠が同じ 1 枚を出す)。最初に呼んだときに作る */
export function kmoniFeed(): KmoniFeed {
  feed ??= root(() =>
    createKmoniFeed(
      () => kmoniOpen.value || miniShown.value,
      // ほかの窓 (出典と注意・通知の設定) が小さな枠を覆っている間は読まない
      () => !kmoniOpen.value && (aboutOpen.value || pushOpen.value),
    ),
  );
  return feed;
}

/**
 * 押したものが消えた (小さな枠を隠した・窓で小さな枠を切って閉じた) ときに、フォーカスを地図へ移す
 * (body に落ちると、キーボードで使う人が位置を見失う)。ほかの所にフォーカスがあれば動かさない
 */
export function focusMapIfLost(): void {
  requestAnimationFrame(() => {
    const at = document.activeElement;
    if (at && at !== document.body) return;
    document
      .querySelector<HTMLElement>(".maplibregl-canvas")
      ?.focus({ preventScroll: true });
  });
}

/** 小さな枠を隠す (× を押した) */
export function hideKmoniMini(): void {
  setKmoniMini(false);
  focusMapIfLost();
}
