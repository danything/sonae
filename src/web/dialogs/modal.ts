/**
 * 窓の外側 (Blades の modal)。`<dialog closedby="any">` の中に、幕のボタンと `article.modal-box` を置く。
 * 開け閉めは `open` に合わせる (dialog を文書に置いてから `sync` を呼ぶ。置く前は showModal できない)。
 * 閉じたら (左下の「閉じる」・幕・Esc) `onclose` を呼ぶ
 */
import { type Child, h } from "../h.ts";
import { effect } from "../signal.ts";

export interface Modal {
  dialog: HTMLDialogElement;
  /** 閉じる (閉じた後に onclose が呼ばれる) */
  close: () => void;
  /** `open` に合わせて開け閉めし続ける (dialog を文書に置いた後に呼ぶ) */
  sync: () => void;
}

export function modal(o: {
  open: () => boolean;
  onclose: () => void;
  labelledby: string;
  rootClass: string;
  boxClass?: string;
  children: (close: () => void) => Child[];
}): Modal {
  const close = () => dialog.close();
  const dialog: HTMLDialogElement = h(
    "dialog",
    {
      class: o.rootClass,
      closedby: "any",
      "aria-labelledby": o.labelledby,
      onclose: () => o.onclose(),
    },
    // 枠の外を押したら閉じる。dialog が画面いっぱいに広がっているので、closedby="any" だけでは
    // 外を押しても dialog の中を押した扱いになり閉じない
    h("button", {
      type: "button",
      class: "modal-backdrop",
      tabindex: "-1",
      "aria-label": "閉じる",
      onclick: close,
    }),
    h(
      "article",
      { class: o.boxClass ?? "modal-box" },
      ...o.children(close),
      h(
        "div",
        { class: "modal-foot" },
        h(
          "button",
          { type: "button", class: "secondary", onclick: close },
          "閉じる",
        ),
      ),
    ),
  );
  const sync = () => {
    effect(() => {
      const open = o.open();
      if (open && !dialog.open) dialog.showModal();
      else if (!open && dialog.open) dialog.close();
    });
  };
  return { dialog, close, sync };
}

/** 窓の左下の足 (`.modal-foot`)。「閉じる」の後に足すものがあるとき */
export const foot = (box: HTMLDialogElement): HTMLElement =>
  box.querySelector(".modal-foot") as HTMLElement;

/**
 * サーバー (Razor) が描いた閉じた窓 (`<dialog>`) を、`modal` と同じに動かす (作り直さない)。
 * 幕のボタンと左下の「閉じる」(`.modal-foot` の最初のボタン) で閉じる
 */
export function adopt(
  dialog: HTMLDialogElement,
  o: { open: () => boolean; onclose: () => void },
): Modal {
  const close = () => dialog.close();
  dialog.addEventListener("close", () => o.onclose());
  dialog.querySelector(".modal-backdrop")?.addEventListener("click", close);
  dialog
    .querySelector(".modal-foot > button")
    ?.addEventListener("click", close);
  const sync = () => {
    effect(() => {
      const open = o.open();
      if (open && !dialog.open) dialog.showModal();
      else if (!open && dialog.open) dialog.close();
    });
  };
  return { dialog, close, sync };
}
