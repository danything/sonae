/**
 * **sonae の画面 1 枚** (+page.svelte を写したもの。作りの説明はそちら と docs/ui.md)。外枠 (`.shell`) に `data-mount="page"` を
 * 付け、サーバーが描いた枠 (`data-slot`) に、ヘッダーの足し・一覧の列・地図・dock・下のタブを描く。窓は dialogs の組
 * (`data-mount="dialogs"`) が描く
 */
import type { App } from "../app.ts";
import { mountKmoniSlot } from "../kmoni/mini.ts";
import { effect, onCleanup, root, untrack } from "../signal.ts";
import { mountAutoOpen } from "./auto-open.ts";
import { map as quakeMap, type MapProps } from "../map/quake-map.ts";
import { mountHeader } from "./header.ts";
import { mountKeys } from "./keys.ts";
import { mountList } from "./list.ts";
import { mountDock, mountTabbar } from "./phone.ts";
import { mountScroll } from "./scroll.ts";
import { createPage, type Page } from "./state.ts";

const slot = (shell: HTMLElement, name: string) =>
  shell.querySelector<HTMLElement>(`[data-slot="${name}"]`);

/** 地図 (map の組) に渡すもの */
function mapProps(p: Page, corner: HTMLElement | undefined): MapProps {
  const { live, snap } = p;
  const selWeather = p.selWeather.value;
  return {
    quake: p.mapQuake.value,
    longPeriod: p.mapLongPeriod.value ?? null,
    quakes: snap.value.quakes,
    tsunamis: p.mapTsunamis.value,
    eews: p.mapEews.value,
    volcanoes: snap.value.volcanoLevels,
    volcano: p.selVolcano.value,
    foreign: snap.value.foreignQuakes,
    foreignQuake: p.selForeign.value,
    rtsStations: live.rtsStations,
    rts: live.rts,
    seisStations: live.seisStations,
    seis: live.seis,
    warnings: snap.value.warnings,
    typhoons: p.mapTyphoons.value,
    typhoon: selWeather?.kind === "typhoon" ? selWeather : null,
    office: p.selOffice.value?.office.code ?? null,
    officeHref: (code) => p.hrefOf("weather", `office-${code}`),
    onoffice: () => {
      p.tab.value = "list";
    },
    onpick: (kind, id) => {
      // 震源の丸を押した。一覧の行を押したのと同じリンクへ移り、スマホの形は一覧のタブで詳しい内容を出す
      p.tab.value = "list";
      void p.router.goto(p.hrefOf(kind, id), { reset: false });
    },
    aboutHref: p.aboutHref.value,
    found: p.found.value,
    selected: p.v.value.selected !== null,
    relay: snap.value.relay,
    onstations: (r) => {
      p.stationMiss.value = r;
    },
    corner,
  };
}

export function mount(shell: HTMLElement, app: App): () => void {
  return root((dispose) => {
    const p = createPage(app);
    mountHeader(shell, p);

    const col = slot(shell, "list");
    const box = col ? mountList(col, p) : undefined;

    // 地図と、その左下の小さな強震モニタ (dialogs の組の kmoni/mini.ts)
    const pane = slot(shell, "map");
    if (pane) {
      const mini = mountKmoniSlot(pane, {
        eew: () => p.kmoniMiniForced.value,
        phone: () => p.phone.value,
        mapTab: () => p.tab.value === "map",
      });
      onCleanup(mini.dispose);
      const map = untrack(() =>
        quakeMap(pane, mapProps(p, mini.slot.value ?? undefined)),
      );
      // 地図の canvas は小さな枠より前に置く (DOM の並びは +page.svelte と同じ)
      const first = mini.slot.peek();
      if (first) pane.append(first);
      effect(() => map.update(mapProps(p, mini.slot.value ?? undefined)));
      onCleanup(() => map.dispose());
    }

    const dock = slot(shell, "dock");
    if (dock) mountDock(dock, p);
    const bar = slot(shell, "tabbar");
    if (bar) mountTabbar(bar, p);

    const view = () =>
      effect(() => {
        shell.dataset.view = p.tab.value;
      });
    if (box) mountScroll(shell, box, p, view);
    else view();

    mountAutoOpen(p);
    mountKeys(p);
    return dispose;
  });
}
