/**
 * 地図の部品の入口 (QuakeMap.svelte を写したもの。docs/map.md)。下地は国土地理院のシームレス空中写真。その上に層をいつも
 * 全部重ねる (オン・オフは無い)。カメラは飛ばさない (jumpTo)。MapLibre は止まっている間は描かないので、開いているだけで
 * CPU は使わない。
 *
 * `mount(el, props)` で描き、止める関数を返す。受けたものを後から替えるときは `update(el, { ... })`
 * (一覧で選んだもの・届いた報が替わったとき)。`el` には `.c-map` を付け、中に `.map-box` (か、地図を出せないときの一言) を描く
 */
import type { Map as MapLibreMap } from "maplibre-gl";

import { ASH_STRIPE, ashStripeImage } from "#lib/map/ash.ts";
import { cameraIcon } from "#lib/map/cameras.ts";
import { livecamIcon } from "#lib/map/livecams.ts";
import { marineIcons } from "#lib/map/marine.ts";
import { baseStyle, JAPAN_BOUNDS } from "#lib/map/style.ts";
import { showsGrus } from "#lib/notice.ts";

import { h } from "../h.ts";
import { workerUrl } from "../map-worker.ts";
import { onCleanup, root, type Signal } from "../signal.ts";
import { createCtx, type MapCtx } from "./context.ts";
import { setupPlaceMenu } from "./context-menu.ts";
import { setupCredit } from "./credit.ts";
import { styleOf } from "./dom.ts";
import { setupFocus } from "./focus.ts";
import { setupHazardMenu } from "./hazard-menu.ts";
import {
  loadCameras,
  loadMarine,
  loadRoads,
  scanRelay,
  shelterIcon,
  shelters,
} from "./layers-misc.ts";
import { setupQuakeLayers } from "./layers-quake.ts";
import { setupWeather } from "./layers-weather.ts";
import { legends } from "./legends.ts";
import { setupLocate } from "./locate-ui.ts";
import { setupMarkers } from "./markers.ts";
import { bindClicks, openers } from "./popups.ts";
import type { MapProps } from "./props.ts";

export type { MapProps } from "./props.ts";
export { mapInput } from "./props.ts";

/**
 * 外の物 (試験で差し替える)。WebGL が使えるか・MapLibre と pmtiles の読み込み・地図の表の読み込み
 */
export const deps = {
  webgl(): boolean {
    const probe = document.createElement("canvas");
    return Boolean(probe.getContext("webgl2") ?? probe.getContext("webgl"));
  },
  maplibre: () => import("maplibre-gl"),
  pmtiles: () => import("pmtiles"),
};

/** pmtiles の読み方は MapLibre に 1 度だけ足す (地図を作り直しても足し直さない) */
let pmtilesAdded = false;

/** 描いた地図ごとの、受けたものの signal (`update` が書く) */
const inputs = new WeakMap<HTMLElement, Signal<MapProps>>();

/** 受けたものを替える (省いたものは前のまま) */
export function update(el: HTMLElement, next: Partial<MapProps>): void {
  const input = inputs.get(el);
  if (input) input.value = { ...input.peek(), ...next };
}

export function mount(el: HTMLElement, props: MapProps): () => void {
  el.classList.add("c-map");
  return root((dispose) => {
    const ctx = createCtx(props);
    inputs.set(el, ctx.input);
    let stopBox: (() => void) | undefined;
    // 地図を出せないとき (出せるときは描かない)
    const fail = (text: string) => {
      stopBox?.();
      stopBox = undefined;
      el.replaceChildren(
        h(
          "div",
          { class: "map-failed empty-state" },
          h("p", { class: "muted" }, text),
        ),
      );
    };
    onCleanup(() => {
      stopBox?.();
      stopBox = undefined;
      inputs.delete(el);
      el.replaceChildren();
    });
    // WebGL が無い端末では地図を出さない (一覧で見てもらう)
    if (!deps.webgl())
      fail("WebGL が使えないため、地図を出せません。一覧から見てください。");
    else
      root((stop) => {
        stopBox = stop;
        build(ctx, el, fail);
      });
    return dispose;
  });
}

/** 地図の箱と、上に置く操作・出典・メニューを描き、地図を読み込む */
function build(
  ctx: MapCtx,
  el: HTMLElement,
  fail: (text: string) => void,
): void {
  const weather = setupWeather(ctx);
  setupQuakeLayers(ctx);
  setupMarkers(ctx);
  setupFocus(ctx);
  const locate = setupLocate(ctx);
  const place = setupPlaceMenu(ctx);
  const hazard = setupHazardMenu(ctx, weather);
  const credit = setupCredit(ctx, weather);
  const open = openers(ctx);
  onCleanup(open.stop);

  const container = h("div", {
    class: "map",
    role: "region",
    "aria-label": "地図",
  });
  // 地図の上に置く操作は、「重ねる」の選択と現在地のボタンだけ (docs/design.md の 6.2)。
  // どちらも右下に、隅の出典の上にまとめる。並びは下から、操作の 1 行・凡例・知らせ (column-reverse)
  const controls = h(
    "div",
    { class: "controls", "data-testid": "map-controls" },
    h("div", { class: "control-row" }, hazard.el, locate.button),
    legends(ctx, weather, locate.note),
  );
  const box = h(
    "div",
    { class: "map-box" },
    container,
    controls,
    credit.el,
    place.anchor,
    place.note,
  );
  styleOf(box, "--credit-h", () =>
    credit.height.value ? `${credit.height.value}px` : undefined,
  );
  // 地図の箱の高さ (bind:clientHeight と同じく、大きさが替わるたびに測り直す)
  if (typeof ResizeObserver !== "undefined") {
    const ro = new ResizeObserver(() => {
      ctx.boxHeight.value = box.clientHeight;
    });
    ro.observe(box);
    onCleanup(() => ro.disconnect());
  }
  ctx.container = container;
  ctx.creditEl = credit.el;
  ctx.controlsEl = controls;
  place.bindBox(container);
  el.replaceChildren(box);
  ctx.boxHeight.value = box.clientHeight;
  hazard.attach();
  place.attach();

  let disposed = false;
  let created: MapLibreMap | undefined;
  const loadShelters = shelters(ctx);
  void (async () => {
    const [
      { Map: MapClass, Marker, Popup, setWorkerUrl, addProtocol },
      { Protocol },
      pts,
      areas,
      vpts,
      anno,
    ] = await Promise.all([
      deps.maplibre(),
      deps.pmtiles(),
      fetch("/areas/quake-points.json").then((r) => r.json()),
      fetch("/areas/quake-areas.geojson").then((r) => r.json()),
      // 火山の位置の表は無くても地図は出す (印は電文の位置だけで置く)
      fetch("/areas/volcano-points.json")
        .then((r) => (r.ok ? r.json() : {}))
        .catch(() => ({})),
      // 地理院の注記 (地名・施設の記号) の層。無くても地図は出す
      fetch("/map/gsi/anno.json")
        .then((r) => (r.ok ? r.json() : []))
        .catch(() => []),
    ]);
    if (disposed) return;
    // MapLibre の描き手の worker。既定では本体の隣の maplibre-gl-worker.mjs を探すが、束ねると見つからないので、
    // build.ts が写した URL を渡す
    setWorkerUrl(workerUrl);
    // 地理院地図Vector は PMTiles の 1 ファイル。範囲を指定して要るタイルだけを読む
    if (!pmtilesAdded) {
      pmtilesAdded = true;
      addProtocol("pmtiles", new Protocol().tile);
    }
    ctx.Marker = Marker;
    ctx.Popup = Popup;
    ctx.volcanoPoints.value = vpts as Record<string, [number, number, string?]>;
    ctx.points = pts as Record<string, [number, number]>;
    for (const f of (
      areas as { features: { properties: { code: string; name: string } }[] }
    ).features)
      ctx.codeByName.set(f.properties.name, f.properties.code);
    const m = new MapClass({
      container,
      style: baseStyle(
        location.origin,
        ctx.hazard.peek(),
        null,
        null,
        ctx.colorDepth.peek(),
      ) as never,
      bounds: JAPAN_BOUNDS,
      // MapLibre の (i) は押すまで出典が見えないので出さず、隅の短い出典をいつも出す (docs/map.md)
      attributionControl: false,
      // 回すと読みにくいだけなので、北を上に固定する
      dragRotate: false,
      pitchWithRotate: false,
      touchPitch: false,
    });
    created = m;
    m.touchZoomRotate.disableRotation();
    /** 見ている範囲とズームを写す (隅の出典に GRUS・台湾や有志の観測点を足すか、ハザードマップが重なるか) */
    const seen = () => {
      const view = m.getBounds().toArray().flat() as [
        number,
        number,
        number,
        number,
      ];
      ctx.view.value = view;
      ctx.grus.value = showsGrus(view, m.getZoom());
      ctx.zoom.value = m.getZoom();
    };
    m.on("load", () => {
      if (disposed) return;
      m.addImage("shelter", shelterIcon(false), { pixelRatio: 2 });
      m.addImage("shelter-welfare", shelterIcon(true), { pixelRatio: 2 });
      for (const [id, img] of Object.entries(marineIcons()))
        m.addImage(id, img, { pixelRatio: 2 });
      m.addImage("camera", cameraIcon(), { pixelRatio: 2 });
      m.addImage(ASH_STRIPE, ashStripeImage(), { pixelRatio: 2 });
      void loadMarine(ctx, m);
      void loadCameras(ctx, m);
      m.addImage("livecam", livecamIcon(), { pixelRatio: 2 });
      void loadRoads(ctx, m);
      for (const l of anno as { id: string }[])
        if (!m.getLayer(l.id)) m.addLayer(l as never, "shelters");
      // 描き終えるたびに、いま見えている層がどの中継の源を読んでいるかを数え直す (取れていない源の注を出すため)
      m.on("idle", () => scanRelay(ctx, m));
      m.on("moveend", () => {
        void loadShelters();
        seen();
      });
      bindClicks(ctx, m, open);
      place.bind(m);
      ctx.map.value = m;
      seen();
    });
  })().catch((err: unknown) => {
    if (disposed) return;
    console.warn(`地図を開けませんでした: ${err}`);
    fail(
      "地図を読み込めませんでした。つながりを確かめて、読み込み直してください。",
    );
  });
  onCleanup(() => {
    disposed = true;
    created?.remove();
    ctx.map.value = undefined;
  });
}
