/**
 * 本文の `[data-mount="<名前>"]` の要素に描く部品の表。サーバー (Razor) は枠だけを描き、中身はここの部品が描く。
 * 部品を足すときは、`parts/<名前>.ts` に `mount(el, props)` を書き、ここで App から props を組んで並べる
 */
import type { App } from "../app.ts";
import {
  mapInput,
  mount as map,
  update as updateMap,
} from "../map/quake-map.ts";
import { effect } from "../signal.ts";
import { mount as theme } from "./theme.ts";

export const parts: Record<string, (el: HTMLElement, app: App) => () => void> =
  {
    theme: (el) => theme(el, {}),
    // 地図。受けるものは一覧の組が `mapInput` に書く (+page.svelte が QuakeMap に渡していたものと同じ形)
    map: (el) => {
      const stop = map(el, mapInput.peek());
      const follow = effect(() => updateMap(el, mapInput.value));
      return () => {
        follow();
        stop();
      };
    },
  };
