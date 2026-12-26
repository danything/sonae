/**
 * マウスを `DWELL_MS` 乗せたリンクの行き先を先に読む (押したときに待たせない)。通り過ぎたものは読まない。
 * 指では、巻き始めと見分けられないので読まない。通信量の節約の設定でも読まない
 */
import { onCleanup } from "../signal.ts";

const DWELL_MS = 100;

export function mountAhead(
  shell: HTMLElement,
  ahead: (to: URL) => void,
): void {
  let on: HTMLAnchorElement | null = null;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const over = (event: PointerEvent) => {
    if (event.pointerType !== "mouse") return;
    const a =
      event.type === "pointerover"
        ? (event.target as Element).closest<HTMLAnchorElement>("a[href]")
        : null;
    if (a === on) return;
    on = a;
    clearTimeout(timer);
    const { connection } = navigator as Navigator & {
      connection?: { saveData?: boolean };
    };
    if (!a || connection?.saveData) return;
    const to = new URL(a.href);
    if (
      to.origin !== location.origin ||
      to.pathname !== location.pathname ||
      to.hash ||
      to.search === location.search
    )
      return;
    timer = setTimeout(ahead, DWELL_MS, to);
  };
  shell.addEventListener("pointerover", over);
  shell.addEventListener("pointerleave", over);
  onCleanup(() => {
    clearTimeout(timer);
    shell.removeEventListener("pointerover", over);
    shell.removeEventListener("pointerleave", over);
  });
}
