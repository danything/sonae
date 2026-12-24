import { afterEach, beforeAll, describe, expect, test } from "bun:test";

import { useDom } from "./dom.ts";

useDom();

let Ctx: typeof import("../../src/web/map/context.ts");
let Misc: typeof import("../../src/web/map/layers-misc.ts");
let Weather: typeof import("../../src/web/map/layers-weather.ts");
let Popups: typeof import("../../src/web/map/popups.ts");
let Legends: typeof import("../../src/web/map/legends.ts");
let Signal: typeof import("../../src/web/signal.ts");
beforeAll(async () => {
  Ctx = await import("../../src/web/map/context.ts");
  Misc = await import("../../src/web/map/layers-misc.ts");
  Weather = await import("../../src/web/map/layers-weather.ts");
  Popups = await import("../../src/web/map/popups.ts");
  Legends = await import("../../src/web/map/legends.ts");
  Signal = await import("../../src/web/signal.ts");
});

const realFetch = globalThis.fetch;
const realTimeout = globalThis.setTimeout;
let stop: (() => void) | undefined;
afterEach(() => {
  stop?.();
  stop = undefined;
  globalThis.fetch = realFetch;
  globalThis.setTimeout = realTimeout;
  document.body.innerHTML = "";
});

/** 地図の代わり。`data` は source に入れたもの */
function fake() {
  const data = new Map<string, { features: unknown[] }>();
  const container = document.createElement("div");
  const map = {
    getZoom: () => 14,
    getBounds: () => ({
      getWest: () => 139.75,
      getSouth: () => 35.68,
      getEast: () => 139.7501,
      getNorth: () => 35.6801,
    }),
    getSource: (id: string) => ({
      setData: (d: { features: unknown[] }) => data.set(id, d),
      setTiles() {},
    }),
    getStyle: () => ({ layers: [] }),
    getLayer: () => undefined,
    getContainer: () => container,
    project: () => ({ x: 0, y: 0 }),
    unproject: () => ({ lng: 0, lat: 0 }),
    jumpTo() {},
    easeTo() {},
    flyTo() {},
    once() {},
    setPaintProperty() {},
    setLayoutProperty() {},
  };
  const ctx = Ctx.createCtx({ quakes: [], tsunamis: [], eews: [] } as never);
  ctx.map.value = map as never;
  return { ctx, map: map as never, data };
}

/** 長い待ち (1 分以上) だけを控える */
function holdTimers(): (() => void)[] {
  const held: (() => void)[] = [];
  globalThis.setTimeout = ((fn: () => void, ms = 0) => {
    if (ms < 60_000) return realTimeout(fn, ms);
    held.push(fn);
    return 0;
  }) as never;
  return held;
}

const answer = (f: (url: string) => Response) => {
  globalThis.fetch = (async (u: string) => f(String(u))) as never;
};
const settle = () => Bun.sleep(5);

describe("地図の読み直し", () => {
  test("災害の無い間に開いても、後で起きた災害の通行止めを出す", async () => {
    const { ctx, map, data } = fake();
    const held = holdTimers();
    let features: unknown[] = [];
    answer(() =>
      Response.json({
        enabled: features.length > 0,
        data: { type: "FeatureCollection", features },
      }),
    );
    await Misc.loadRoads(ctx, map);
    expect(held).toHaveLength(1);
    features = [{ properties: { kind: "closed" } }];
    held[0]?.();
    await settle();
    expect(data.get("roads")?.features).toHaveLength(1);
  });

  test("避難場所のタイルが 503 なら、次に動かしたときに読み直す。404 は空として覚える", async () => {
    const { ctx } = fake();
    let status = 503;
    let asked = 0;
    answer(() => {
      asked++;
      return new Response("", { status });
    });
    const load = Misc.shelters(ctx);
    await load();
    const once = asked;
    expect(once).toBeGreaterThan(0);
    status = 404;
    await load();
    expect(asked).toBe(once * 2);
    await load();
    expect(asked).toBe(once * 2);
  });

  test("洪水予報の区間を読めなければ、1 分後に読み直す", async () => {
    const { ctx, data } = fake();
    const held = holdTimers();
    let ok = false;
    answer((u) => {
      if (u.endsWith("targetTimes.json"))
        return Response.json([
          {
            basetime: "20261124000000",
            validtime: "20261124000000",
            member: "none",
            elements: ["land", "flood"],
          },
        ]);
      if (u.includes("designated_river") && ok)
        return Response.json({ type: "FeatureCollection", features: [] });
      return new Response("", { status: 503 });
    });
    ctx.hazard.value = "risk-flood";
    stop = Signal.root((dispose) => {
      Weather.setupWeather(ctx);
      return dispose;
    });
    await settle();
    expect(data.has("river")).toBe(false);
    ok = true;
    for (const fn of held) fn();
    await settle();
    expect(data.has("river")).toBe(true);
  });
});

test("予測の並びが縮んだ後も、‹ を 1 回押せば 1 つ前へ動く", async () => {
  const { ctx } = fake();
  answer(() => new Response("", { status: 503 }));
  ctx.hazard.value = "rain-forecast";
  const box = document.createElement("div");
  document.body.append(box);
  const hour = (n: number) => ({
    basetime: "20261124000000",
    validtime: `20261124${String(n).padStart(2, "0")}0000`,
    member: "none",
  });
  const w = Signal.root((dispose) => {
    stop = dispose;
    const weather = Weather.setupWeather(ctx);
    box.append(...(Legends.legends(ctx, weather, Signal.signal("")) as Node[]));
    return weather;
  });
  const frames = w.forecast as ReturnType<typeof Signal.signal<unknown>>;
  frames.value = Array.from({ length: 15 }, (_, i) => hour(i + 1));
  w.forecastStep.value = 9;
  frames.value = Array.from({ length: 6 }, (_, i) => hour(i + 1));
  expect(w.forecastFrame.value?.validtime).toBe(hour(6).validtime);
  box.querySelector<HTMLElement>('[data-testid="forecast-prev"]')?.click();
  expect(w.forecastFrame.value?.validtime).toBe(hour(5).validtime);
});

test("狭い画面でライブカメラを開いたら、緊急地震速報の円に合わせて引かない", () => {
  const { ctx } = fake();
  answer(() => new Response("", { status: 503 }));
  ctx.Popup = class {
    setLngLat() {
      return this;
    }
    setDOMContent() {
      return this;
    }
    addTo() {
      return this;
    }
    on() {
      return this;
    }
    isOpen() {
      return true;
    }
    remove() {}
  } as never;
  ctx.keeper.following = true;
  Popups.openers(ctx).livecam("oshima-motomachi", [139.3, 34.7]);
  expect(ctx.keeper.following).toBe(false);
});
