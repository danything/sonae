import { afterEach, beforeAll, describe, expect, test } from "bun:test";

import type { Eew, Quake } from "#lib/model.ts";

import type * as QuakeMap from "../../src/web/map/quake-map.ts";
import { eew, quake } from "../events.ts";

import { useDom } from "./dom.ts";
import { mapBox } from "./map-box.ts";

useDom();

let M: typeof QuakeMap;
let Camera: typeof import("../../src/web/map/camera.ts");
beforeAll(async () => {
  M = await import("../../src/web/map/quake-map.ts");
  Camera = await import("../../src/web/map/camera.ts");
});

/** MapLibre の地図の代わり。呼ばれたものを控え、`load` は試験が送る */
class FakeMap {
  static last: FakeMap | undefined;
  calls: [string, ...unknown[]][] = [];
  handlers = new Map<string, ((e?: unknown) => void)[]>();
  sources = new Map<string, { data?: unknown; tiles?: string[] }>();
  removed = false;
  canvas = document.createElement("canvas");
  touchZoomRotate = { disableRotation() {} };
  constructor(public options: { container: HTMLElement }) {
    FakeMap.last = this;
  }
  on(type: string, a: unknown, b?: unknown): this {
    const key = typeof a === "string" ? `${type}:${a}` : type;
    const fn = (typeof a === "string" ? b : a) as (e?: unknown) => void;
    this.handlers.set(key, [...(this.handlers.get(key) ?? []), fn]);
    return this;
  }
  fire(key: string, e?: unknown): void {
    for (const fn of this.handlers.get(key) ?? []) fn(e);
  }
  addImage() {}
  addLayer() {}
  getLayer() {
    return undefined;
  }
  getLayersOrder() {
    return [];
  }
  getStyle() {
    return { layers: [] };
  }
  getSource(id: string) {
    let s = this.sources.get(id);
    if (!s) {
      s = {};
      this.sources.set(id, s);
    }
    const src = s;
    return {
      setData: (d: unknown) => {
        src.data = d;
      },
      setTiles: (t: string[]) => {
        src.tiles = t;
      },
    };
  }
  isSourceLoaded() {
    return true;
  }
  setPaintProperty(...a: unknown[]) {
    this.calls.push(["setPaintProperty", ...a]);
  }
  setFilter(...a: unknown[]) {
    this.calls.push(["setFilter", ...a]);
  }
  setLayoutProperty(...a: unknown[]) {
    this.calls.push(["setLayoutProperty", ...a]);
  }
  getBounds() {
    return {
      toArray: () => [
        [120, 20],
        [150, 46],
      ],
    };
  }
  getZoom() {
    return 4;
  }
  getCenter() {
    return { lng: 137, lat: 37 };
  }
  isMoving() {
    return false;
  }
  getBearing() {
    return 0;
  }
  getPitch() {
    return 0;
  }
  getCanvas() {
    return this.canvas;
  }
  getContainer() {
    return this.options.container;
  }
  cameraForBounds() {
    return { center: [0, 0], zoom: 8 };
  }
  jumpTo(...a: unknown[]) {
    this.calls.push(["jumpTo", ...a]);
  }
  easeTo(...a: unknown[]) {
    this.calls.push(["easeTo", ...a]);
  }
  flyTo(...a: unknown[]) {
    this.calls.push(["flyTo", ...a]);
  }
  once(type: string, fn: (e?: unknown) => void): this {
    const wrap = (e?: unknown) => {
      this.handlers.set(
        type,
        (this.handlers.get(type) ?? []).filter((f) => f !== wrap),
      );
      fn(e);
    };
    return this.on(type, wrap);
  }
  resize() {}
  project() {
    return { x: 0, y: 0 };
  }
  unproject() {
    return { lng: 0, lat: 0 };
  }
  queryRenderedFeatures() {
    return [];
  }
  remove() {
    this.removed = true;
  }
}

class FakeMarker {
  static live = new Set<FakeMarker>();
  constructor(public options: { element: HTMLElement }) {}
  setLngLat() {
    return this;
  }
  addTo() {
    FakeMarker.live.add(this);
    return this;
  }
  remove() {
    FakeMarker.live.delete(this);
    return this;
  }
}

const realFetch = globalThis.fetch;
const realInterval = globalThis.setInterval;
const realClear = globalThis.clearInterval;
/** 地図が読む表は空、気象庁の時刻の表などは読めない */
function fakeFetch(): void {
  globalThis.fetch = (async (url: string) => {
    const u = String(url);
    if (u === "/areas/quake-points.json")
      return Response.json({ "341": [140.1, 35.7] });
    if (u === "/areas/quake-areas.geojson")
      return Response.json({
        features: [{ properties: { code: "341", name: "千葉県北西部" } }],
      });
    if (u === "/traveltime/jma2001.json")
      return Response.json(
        await Bun.file(
          new URL("../../static/traveltime/jma2001.json", import.meta.url),
        ).json(),
      );
    if (u.endsWith(".json") || u.endsWith(".geojson"))
      return Response.json({}, { status: 404 });
    return new Response("", { status: 503 });
  }) as unknown as typeof fetch;
}

function useFakes(webgl = true): void {
  // happy-dom の geolocation は null。位置は取れないまま待つ
  Object.defineProperty(navigator, "geolocation", {
    value: { watchPosition: () => 1, clearWatch() {} },
    configurable: true,
  });
  M.deps.webgl = () => webgl;
  // happy-dom は WebGL が無く data-lite の側になるので、動きを付ける端末にしておく
  Camera.motion.still = () => false;
  Element.prototype.animate = () => ({ cancel() {} }) as Animation;
  M.deps.maplibre = (async () => ({
    Map: FakeMap,
    Marker: FakeMarker,
    Popup: class {},
    setWorkerUrl() {},
    addProtocol() {},
  })) as never;
  M.deps.pmtiles = (async () => ({
    Protocol: class {
      tile() {}
    },
  })) as never;
  fakeFetch();
}

const props = (over: Partial<QuakeMap.MapProps> = {}): QuakeMap.MapProps => ({
  quake: undefined,
  quakes: [],
  tsunamis: [],
  eews: [],
  ...over,
});

/** 円を描ける大きさの地図にして、P 波・S 波の円を出す。`tick` は 1 秒ごとに円を見る所を呼ぶ */
async function withWaves(el: HTMLElement, ageMs: number) {
  const ticks = new Set<() => void>();
  globalThis.setInterval = ((fn: () => void, ms: number) => {
    if (ms !== 1000) return realInterval(fn, ms);
    ticks.add(fn);
    return fn;
  }) as never;
  globalThis.clearInterval = ((id: never) => {
    if (!ticks.delete(id)) realClear(id);
  }) as never;
  handle = M.map(el, props());
  for (let i = 0; i < 20 && !FakeMap.last; i++) await Bun.sleep(1);
  const m = FakeMap.last!;
  m.options.container.append(m.canvas);
  for (const [name, value] of [
    ["clientWidth", 800],
    ["clientHeight", 600],
  ] as const)
    Object.defineProperty(m.options.container, name, { value });
  m.project = () => ({ x: 400, y: 300 });
  let zoom = 5.5;
  m.getZoom = () => zoom;
  m.fire("load");
  const e = eew({
    originTime: new Date(Date.now() - ageMs).toISOString(),
    hypocenter: { name: "千葉県北西部", lat: 35.7, lon: 140.1, depthKm: 50 },
  }).data as Eew;
  handle.update(props({ eews: [e] }));
  for (let i = 0; i < 100 && !el.querySelector(".eew-wave"); i++)
    await Bun.sleep(5);
  m.fire("moveend", {});
  m.calls = [];
  return {
    m,
    e,
    tick: () => ticks.forEach((fn) => fn()),
    zoomTo: (z: number) => (zoom = z),
    /** 寄せた・引いた先のズーム */
    zooms: () =>
      m.calls
        .filter((c) => c[0] === "easeTo")
        .map((c) => (c[1] as { zoom: number }).zoom),
  };
}

/** 読み込みを待って `load` を送る */
async function loaded(): Promise<FakeMap> {
  for (let i = 0; i < 20 && !FakeMap.last; i++) await Bun.sleep(1);
  const m = FakeMap.last;
  if (!m) throw new Error("地図を作りませんでした");
  m.fire("load");
  return m;
}

const q = (el: HTMLElement, testid: string) =>
  el.querySelector<HTMLElement>(`[data-testid="${testid}"]`);

let handle: QuakeMap.MapHandle | undefined;
const stop = () => {
  handle?.dispose();
  handle = undefined;
};
afterEach(() => {
  stop();
  FakeMap.last = undefined;
  globalThis.fetch = realFetch;
  globalThis.setInterval = realInterval;
  globalThis.clearInterval = realClear;
  localStorage.clear();
  document.body.innerHTML = "";
});

function host(): HTMLElement {
  // 地図の枠 (サーバーが描いた地図の箱と、小さな強震モニタの枠。後のものは地図の部品は触らない)
  document.body.innerHTML = `<div class="map-pane">${mapBox()}<div class="kmoni-slot"></div></div>`;
  return document.querySelector<HTMLElement>(".map-pane") as HTMLElement;
}

describe("地図の部品", () => {
  test("WebGL が無ければ一言だけ出す", () => {
    useFakes(false);
    const el = host();
    handle = M.map(el, props());
    // 枠の頭の display: contents の .c-map の箱 (サーバーが描いたもの) の中を一言にする
    expect(el.firstElementChild?.className).toBe("c-map");
    expect(el.lastElementChild?.className).toBe("kmoni-slot");
    expect(
      el.querySelector(".map-failed.empty-state p.muted")?.textContent,
    ).toBe("WebGL が使えないため、地図を出せません。一覧から見てください。");
    expect(el.querySelector(".map-box")).toBeNull();
  });

  test("サーバーが描いた箱・操作・出典をそのまま使い、読み込むまで操作を押せない", async () => {
    useFakes();
    const el = host();
    const drawn = [...el.querySelectorAll(".map-box *")];
    handle = M.map(el, props({ aboutHref: "/?about=1&q=x" }));
    const box = el.querySelector(".map-box");
    expect(
      box?.firstElementChild?.matches('.map[role="region"][aria-label="地図"]'),
    ).toBe(true);
    const pill = q(el, "hazard") as HTMLButtonElement;
    expect(pill.textContent).toBe("重ねる: なし");
    expect(pill.disabled).toBe(true);
    expect(pill.getAttribute("aria-haspopup")).toBe("menu");
    const locate = q(el, "locate") as HTMLButtonElement;
    expect(locate.disabled).toBe(true);
    expect(locate.querySelector("svg")).not.toBeNull();
    const credit = q(el, "map-credit") as HTMLAnchorElement;
    expect(credit.getAttribute("href")).toBe("/?about=1&q=x");
    expect(credit.textContent).toContain("国土地理院");
    await loaded();
    expect(pill.disabled).toBe(false);
    expect(locate.disabled).toBe(false);
    // 描き直していない (箱の中の要素がそのまま残る。色の濃さの型は写して外す)
    for (const e of drawn)
      if (!e.closest("template") && e.localName !== "template")
        expect(e.isConnected).toBe(true);
  });

  test("選んだ地震を塗り、震度のラベルと震央の印を置き、寄せる", async () => {
    useFakes();
    const el = host();
    handle = M.map(el, props());
    const m = await loaded();
    m.calls = [];
    const picked = quake({
      hypocenter: { name: "千葉県北西部", lat: 35.7, lon: 140.1 },
    }).data as Quake;
    handle?.update(props({ quake: picked, quakes: [picked] }));
    expect(
      m.calls.some((c) => c[0] === "setPaintProperty" && c[1] === "quake-fill"),
    ).toBe(true);
    const labels = [...FakeMarker.live].map((x) => x.options.element);
    expect(labels.map((e) => e.className)).toContain("int-label");
    expect(labels.find((e) => e.className === "int-label")?.textContent).toBe(
      "4",
    );
    expect(labels.some((e) => e.title === "震央 千葉県北西部")).toBe(true);
    expect(m.calls.some((c) => c[0] === "easeTo")).toBe(true);
    // 中身が同じなら塗り直さない
    m.calls = [];
    handle?.update(props({ quake: picked, quakes: [picked] }));
    expect(m.calls.filter((c) => c[1] === "quake-fill")).toHaveLength(0);
    stop();
    expect(FakeMarker.live.size).toBe(0);
    expect(m.removed).toBe(true);
    expect([...el.children].map((c) => c.className)).toEqual(["kmoni-slot"]);
  });

  test("緊急地震速報の P 波・S 波の円を地図の画像のすぐ上に重ね、取消で消す", async () => {
    useFakes();
    const el = host();
    handle = M.map(el, props());
    for (let i = 0; i < 20 && !FakeMap.last; i++) await Bun.sleep(1);
    const m = FakeMap.last!;
    m.options.container.append(m.canvas);
    // 円は画面にかかる所だけを描くので、箱の大きさが要る
    for (const [name, value] of [
      ["clientWidth", 800],
      ["clientHeight", 600],
    ] as const)
      Object.defineProperty(m.options.container, name, { value });
    m.project = () => ({ x: 400, y: 300 });
    m.fire("load");
    const e = eew({
      originTime: new Date(Date.now() - 60_000).toISOString(),
      hypocenter: { name: "千葉県北西部", lat: 35.7, lon: 140.1, depthKm: 50 },
    }).data as Eew;
    handle?.update(props({ eews: [e] }));
    const rings = () => [...el.querySelectorAll<SVGElement>(".eew-wave")];
    for (let i = 0; i < 100 && rings().length === 0; i++) await Bun.sleep(5);
    expect(rings().map((r) => r.getAttribute("class"))).toEqual([
      "eew-wave p",
      "eew-wave s",
    ]);
    for (const r of rings())
      for (const path of r.querySelectorAll("path"))
        expect(path.getAttribute("d")).toStartWith("M");
    const layer = m.canvas.nextElementSibling!;
    expect(layer.className).toBe("eew-waves");
    expect(layer.getAttribute("aria-hidden")).toBe("true");
    expect(layer.textContent).toBe("");
    // 続報で震源が替わったら、同じ円を描き直す
    const d = rings()[1]!.style.left;
    handle?.update(
      props({
        eews: [{ ...e, serial: 9, hypocenter: { ...e.hypocenter!, lon: 142 } }],
      }),
    );
    expect(rings()).toHaveLength(2);
    expect(rings()[1]!.style.left).not.toBe(d);
    handle?.update(props({ eews: [{ ...e, serial: 10, cancelled: true }] }));
    expect(rings()).toHaveLength(0);
  });

  test("拡大縮小の途中は円を毎コマ描き直して動かさず、止まったら広げる", async () => {
    useFakes();
    const el = host();
    const { m, zoomTo } = await withWaves(el, 60_000);
    let animated = 0;
    Element.prototype.animate = () => {
      animated++;
      return { cancel() {} } as Animation;
    };
    const line = () => el.querySelector(".eew-wave.s .line")!.getAttribute("d");
    for (const z of [5.51, 5.6, 5.8]) {
      const d = line();
      zoomTo(z);
      m.fire("move", {});
      expect(line()).not.toBe(d);
      expect(animated).toBe(0);
    }
    m.fire("moveend", {});
    expect(animated).toBe(2);
    // 動かしただけなら描き直さない
    m.fire("move", {});
    m.fire("moveend", {});
    expect(animated).toBe(2);
  });

  test("P 波の円が見える範囲を出そうなら震央を中心に引き、限度まで引いたら終わる。終わったら寄せる前へ戻す", async () => {
    useFakes();
    const { m, e, tick, zooms, zoomTo } = await withWaves(host(), 20_000);
    // 20 秒ではまだ収まっている
    tick();
    expect(zooms()).toEqual([]);
    const later = (s: number) => ({
      ...e,
      serial: s,
      originTime: new Date(Date.now() - s * 1000).toISOString(),
    });
    handle?.update(props({ eews: [later(45)] }));
    tick();
    expect(zooms()).toHaveLength(1);
    expect(m.calls.at(-1)?.[1]).toMatchObject({ center: [140.1, 35.7] });
    expect(zooms()[0]).toBeLessThan(5);
    expect(zooms()[0]).toBeGreaterThan(4);
    zoomTo(zooms()[0]!);
    m.fire("moveend", {});
    tick();
    expect(zooms()).toHaveLength(1);
    handle?.update(props({ eews: [later(170)] }));
    tick();
    expect(zooms()[1]).toBe(4);
    zoomTo(4);
    m.fire("moveend", {});
    tick();
    expect(zooms()).toHaveLength(2);
    handle?.update(props());
    expect(m.calls.at(-1)?.[1]).toMatchObject({ center: [137, 37], zoom: 5.5 });
  });

  test("人が動かした後・ほかのものを選んでいる間・最終報・取消では引かない", async () => {
    useFakes();
    const { m, e, tick, zooms } = await withWaves(host(), 60_000);
    const picked = quake().data as Quake;
    handle?.update(props({ eews: [e], quake: picked, selected: true }));
    tick();
    handle?.update(props({ eews: [{ ...e, serial: 2, final: true }] }));
    tick();
    expect(zooms()).toEqual([]);
    handle?.update(props({ eews: [{ ...e, serial: 3 }] }));
    m.fire("movestart", { originalEvent: new MouseEvent("mousedown") });
    m.fire("moveend", {});
    tick();
    expect(zooms()).toEqual([]);
    // 小刻みなホイールの movestart には originalEvent が付かない
    handle?.update(props({ eews: [{ ...e, eventId: "20261114090850" }] }));
    m.fire("moveend", {});
    m.fire("wheel", {});
    m.calls = [];
    tick();
    expect(zooms()).toEqual([]);
    // 次の緊急地震速報では、また寄せて引く
    handle?.update(props({ eews: [{ ...e, eventId: "20261114090900" }] }));
    m.fire("moveend", {});
    m.calls = [];
    tick();
    expect(zooms()).toHaveLength(1);
    handle?.update(props({ eews: [{ ...e, serial: 4, cancelled: true }] }));
    m.calls = [];
    tick();
    expect(zooms()).toEqual([]);
  });

  test("寄せる動き (easeTo) は人が動かしたことに数えず、閉じたら戻す。人が動かしたら戻さない", async () => {
    useFakes();
    const el = host();
    handle = M.map(el, props());
    const m = await loaded();
    const picked = quake({
      hypocenter: { name: "千葉県北西部", lat: 35.7, lon: 140.1 },
    }).data as Quake;
    const cams = () =>
      m.calls.filter((c) => ["easeTo", "flyTo", "jumpTo"].includes(c[0]));
    // 開いて寄せる。寄せる動きの movestart には originalEvent が付かない
    m.calls = [];
    handle?.update(props({ quake: picked, quakes: [picked], selected: true }));
    expect(cams().map((c) => c[0])).toEqual(["easeTo"]);
    expect(cams()[0]?.[1]).toMatchObject({
      center: [140.1, 35.7],
      duration: 300,
    });
    m.fire("movestart", {});
    m.fire("moveend", {});
    // 閉じたら、寄せる前の位置へ同じ動きで戻す
    m.calls = [];
    handle?.update(props({ quakes: [picked] }));
    expect(cams().map((c) => c[0])).toEqual(["easeTo"]);
    expect(cams()[0]?.[1]).toMatchObject({ center: [137, 37], zoom: 4 });
    m.fire("moveend", {});
    // 開いて、人が動かした (originalEvent が付く) なら、閉じても戻さない
    handle?.update(props({ quake: picked, quakes: [picked], selected: true }));
    m.fire("movestart", { originalEvent: new MouseEvent("mousedown") });
    m.fire("moveend", {});
    m.calls = [];
    handle?.update(props({ quakes: [picked] }));
    expect(cams()).toHaveLength(0);
  });

  test("動きを付けない端末 (動きを減らす設定・data-lite) では寄せる動きを付けない (jumpTo)", async () => {
    try {
      useFakes();
      Camera.motion.still = () => true;
      const el = host();
      handle = M.map(el, props());
      const m = await loaded();
      const picked = quake({
        hypocenter: { name: "千葉県北西部", lat: 35.7, lon: 140.1 },
      }).data as Quake;
      m.calls = [];
      handle?.update(
        props({ quake: picked, quakes: [picked], selected: true }),
      );
      expect(
        m.calls
          .filter((c) => ["easeTo", "flyTo", "jumpTo"].includes(c[0]))
          .map((c) => c[0]),
      ).toEqual(["jumpTo"]);
    } finally {
      Camera.motion.still = () => false;
    }
  });

  test("現在地が後から取れたら、「位置を取れませんでした」を消す", async () => {
    useFakes();
    let ok = (_: unknown) => {};
    let ng = (_: unknown) => {};
    Object.defineProperty(navigator, "geolocation", {
      value: {
        watchPosition: (a: typeof ok, b: typeof ng) => {
          ok = a;
          ng = b;
          return 1;
        },
        clearWatch() {},
      },
      configurable: true,
    });
    const el = host();
    handle = M.map(el, props());
    await loaded();
    ng({ code: 3, PERMISSION_DENIED: 1 });
    expect(el.querySelector(".locate-note")).not.toBeNull();
    ok({ coords: { longitude: 140.1, latitude: 35.6, accuracy: 20 } });
    expect(el.querySelector(".locate-note")).toBeNull();
  });

  test("重ねる図を選ぶと覚え、凡例を出す", async () => {
    useFakes();
    const el = host();
    handle = M.map(el, props());
    await loaded();
    const items = [
      ...el.querySelectorAll<HTMLElement>('.menu [role="menuitemradio"]'),
    ];
    expect(items[0]?.getAttribute("aria-checked")).toBe("true");
    (q(el, "hazard-rain") as HTMLButtonElement).click();
    expect(localStorage.getItem("sonae.map.hazard")).toBe("rain");
    expect(q(el, "hazard")?.textContent).toBe("雨雲");
    expect(q(el, "hazard-rain")?.getAttribute("aria-checked")).toBe("true");
    expect(q(el, "rain-legend")).not.toBeNull();
    expect(q(el, "rain-time")?.textContent).toBe("読み込んでいます…");
    expect(q(el, "hazard-hidden")?.textContent).toContain(
      "警報・注意報の塗りを隠しています",
    );
    // 色の濃さは気象庁の図のときだけ
    expect(q(el, "depth-normal")).not.toBeNull();
    (q(el, "hazard-none") as HTMLButtonElement).click();
    expect(q(el, "rain-legend")).toBeNull();
    expect(q(el, "depth-normal")).toBeNull();
  });

  test("地震を選んでいる間は、雨雲の代わりに隠していることを書く (高い地図だけ)", async () => {
    useFakes();
    localStorage.setItem("sonae.map.hazard", "rain");
    const el = host();
    handle = M.map(el, props());
    await loaded();
    expect(q(el, "rain-legend")).not.toBeNull();
    handle?.update(props({ quake: quake().data as Quake }));
    expect(q(el, "rain-legend")).toBeNull();
    // happy-dom は大きさを測らないので、低い地図とみなして一言も出さない
    expect(q(el, "quake-hides-rain")).toBeNull();
  });
});
