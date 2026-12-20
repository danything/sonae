/**
 * 本文の `[data-mount="<名前>"]` の要素に描く部品の表。サーバー (Razor) は枠だけを描き、中身はここの部品が描く。
 * 部品を足すときは、`parts/<名前>.ts` に `mount(el, props)` を書き、ここで App から props を組んで並べる
 */
import type { App } from "../app.ts";
import { mount as dialogs } from "../dialogs/index.ts";
import { mount as page } from "../page/index.ts";
import { mount as theme } from "./theme.ts";

export const parts: Record<string, (el: HTMLElement, app: App) => () => void> =
  {
    page: (el, app) => page(el, app),
    theme: (el) => theme(el, {}),
    dialogs: (el, app) => dialogs(el, app),
  };
