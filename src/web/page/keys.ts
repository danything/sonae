/**
 * ページの題と、キーボードの近道 (`/`・Ctrl+K で絞り込みの欄へ、読み上げている間の Esc で読み上げを止める)
 */
import { effect, onCleanup } from "../signal.ts";
import type { Page } from "./state.ts";

/** キーを受けたのが、打つ欄か窓の中か (そこでは画面の近道を使わない) */
export function typingIn(target: EventTarget | null): boolean {
  return (
    target instanceof HTMLElement &&
    (target.isContentEditable ||
      target.closest("input, textarea, select, dialog") !== null)
  );
}

export function mountKeys(p: Page): void {
  effect(() => {
    document.title = p.title.value;
  });

  /** `/` か Ctrl+K で、見えている絞り込みの欄へ */
  function searchShortcut(event: KeyboardEvent): void {
    if (event.defaultPrevented || event.isComposing) return;
    const slash =
      event.key === "/" && !event.ctrlKey && !event.metaKey && !event.altKey;
    const k =
      event.key.toLowerCase() === "k" &&
      (event.ctrlKey || event.metaKey) &&
      !event.altKey;
    if (!slash && !k) return;
    if (typingIn(event.target)) return;
    const field = [
      ...document.querySelectorAll<HTMLInputElement>("[data-search-field]"),
    ].find((input) => input.getClientRects().length > 0);
    if (!field) return;
    event.preventDefault();
    if (p.phone.peek()) p.tab.value = "list";
    field.focus();
    field.select();
  }

  /**
   * 読み上げている間の Esc で、読み上げを止める。Esc を先に使うもの (メニュー・検索の候補・窓) が使ったときと、
   * 欄に打っている間・窓を開いている間は止めない
   */
  function stopShortcut(event: KeyboardEvent): void {
    if (
      event.key !== "Escape" ||
      event.defaultPrevented ||
      event.isComposing ||
      !p.alerter.reading
    )
      return;
    if (typingIn(event.target)) return;
    if (document.querySelector("dialog[open]") !== null) return;
    event.preventDefault();
    p.alerter.stopReading();
  }

  const onkeydown = (event: KeyboardEvent) => {
    searchShortcut(event);
    stopShortcut(event);
  };
  addEventListener("keydown", onkeydown);
  onCleanup(() => removeEventListener("keydown", onkeydown));
}
