/**
 * アイコン 1 つ。形は Lucide (`icons.gen.ts`。足すときは gen-icons.ts の NAMES)。
 * 属性の並びと値はサーバーが描くもの (src/Sonae/Slices/Icons.cs) と同じ (`<svg viewBox width height style aria-hidden>`)。
 * 読み上げはボタンの `aria-label` か隣の字に任せるので、アイコンそのものは隠す
 */
import { ICONS, type IconName } from "./icons.gen.ts";

export type { IconName };

/** `size` は大きさ (rem) */
export function icon(name: IconName, size = 1.25): SVGSVGElement {
  const [viewBox, body] = ICONS[name];
  const el = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  el.setAttribute("viewBox", viewBox);
  el.setAttribute("width", `${size}rem`);
  el.setAttribute("height", `${size}rem`);
  el.setAttribute("style", "flex-shrink: 0");
  el.setAttribute("aria-hidden", "true");
  // 中身は生成した決まった字だけ (外から来た字は入れない)
  el.innerHTML = body;
  return el;
}
