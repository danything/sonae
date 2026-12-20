/**
 * テーマを選ぶ項目 (メニューの `[data-theme-mode]` のボタン)。押したら当てて覚え、いまのテーマに印を付ける
 * (`role="menuitemradio"` なら aria-checked、ほかは aria-pressed)。`el` は項目を囲む要素 (メニューの枠など)
 */
import { applyTheme, type ThemeMode } from "#lib/prefs.ts";

import { effect, onCleanup, root, signal } from "../signal.ts";

const read = (): ThemeMode => {
  const m = document.documentElement.dataset.themeMode;
  return m === "light" || m === "dark" ? m : "system";
};

export function mount(
  el: HTMLElement,
  _props: Record<string, never> = {},
): () => void {
  return root((dispose) => {
    const theme = signal(read());
    const buttons = [...el.querySelectorAll<HTMLElement>("[data-theme-mode]")];
    effect(() => {
      for (const b of buttons) {
        const on = String(b.dataset.themeMode === theme.value);
        b.setAttribute(
          b.getAttribute("role") === "menuitemradio"
            ? "aria-checked"
            : "aria-pressed",
          on,
        );
      }
    });
    const onclick = (event: MouseEvent) => {
      const b = (event.target as Element).closest<HTMLElement>(
        "[data-theme-mode]",
      );
      const mode = b?.dataset.themeMode;
      if (mode !== "light" && mode !== "dark" && mode !== "system") return;
      applyTheme(mode);
      theme.value = mode;
    };
    el.addEventListener("click", onclick);
    onCleanup(() => el.removeEventListener("click", onclick));
    return dispose;
  });
}
