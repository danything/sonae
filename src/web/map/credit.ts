/**
 * 地図の隅にいつも出す短い出典 (国土地理院の出典の記載の決まり。docs/map.md の「出典の出し方」)。
 * 押すと「出典と注意」の窓。映している層に合わせて文を替える
 */
import { mapCredit, showsStations } from "#lib/notice.ts";

import { h } from "../h.ts";
import { computed, onCleanup, type Signal, signal } from "../signal.ts";
import type { MapCtx } from "./context.ts";
import type { Weather } from "./layers-weather.ts";

export interface Credit {
  el: HTMLAnchorElement;
  /** 出典のいまの高さ (折り返したら 2 行。操作をその分だけ離す `--credit-h`。測れるまでは 0) */
  height: Signal<number>;
}

export function setupCredit(ctx: MapCtx, w: Weather): Credit {
  const { p } = ctx;
  const text = computed(() => {
    const view = ctx.view.value;
    return mapCredit({
      hazard: w.covered.value ? (w.chosenHazard.value?.credit ?? "") : "",
      grus: ctx.grus.value,
      // 台湾の観測点 (TREM-RTS) が見えている範囲に入っているときだけ (ExpTech の返事の条件。docs/map.md)
      trem: view !== null && showsStations(view, p.rtsStations.value),
      // 有志の観測点 (Wolfx SeisJS) も同じ (Wolfx の返事の出典。docs/map.md)
      seis: view !== null && showsStations(view, p.seisStations.value),
    });
  });
  const el = h(
    "a",
    {
      class: "map-credit",
      href: () => p.aboutHref.value,
      "data-testid": "map-credit",
    },
    () => text.value,
  );
  const height = signal(0);
  // bind:offsetHeight と同じく、大きさが替わるたびに測り直す
  if (typeof ResizeObserver !== "undefined") {
    const ro = new ResizeObserver(() => {
      height.value = el.offsetHeight;
    });
    ro.observe(el);
    onCleanup(() => ro.disconnect());
  }
  return { el, height };
}
