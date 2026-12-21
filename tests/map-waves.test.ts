import { describe, expect, test } from "bun:test";

import { baseStyle } from "#lib/map/style.ts";
import {
  nextWaveChange,
  ring,
  type TravelTable,
  WAVE_MAX_MS,
  waveFeatures,
  waveRadiusKm,
  waveSources,
} from "#lib/map/waves.ts";
import type { Eew } from "#lib/model.ts";

import { eew } from "./events.ts";

const table = (await Bun.file(
  new URL("../static/traveltime/jma2001.json", import.meta.url),
).json()) as TravelTable;

const ORIGIN = "2026-11-14T00:09:00Z";
const t0 = Date.parse(ORIGIN);
const quake = (over: Partial<Eew> = {}): Eew =>
  eew({
    originTime: ORIGIN,
    hypocenter: { name: "茨城県南部", lat: 36.1, lon: 139.9, depthKm: 50 },
    ...over,
  }).data as Eew;

/** 大円距離 (km) */
const km = ([x1, y1]: [number, number], [x2, y2]: [number, number]) => {
  const r = Math.PI / 180;
  const a =
    Math.sin(((y2 - y1) * r) / 2) ** 2 +
    Math.cos(y1 * r) * Math.cos(y2 * r) * Math.sin(((x2 - x1) * r) / 2) ** 2;
  return 2 * 6371 * Math.asin(Math.sqrt(a));
};

describe("JMA2001 走時表 (static/traveltime/jma2001.json)", () => {
  test("気象庁のページの格子 (深さ 0〜700 km・震央距離 0〜2000 km) がそろっている", () => {
    expect(table.depths).toHaveLength(106);
    expect(table.dists).toHaveLength(236);
    expect(table.depths.at(-1)).toBe(700);
    expect(table.dists.at(-1)).toBe(2000);
    for (const rows of [table.p, table.s]) {
      expect(rows).toHaveLength(106);
      for (const r of rows) expect(r).toHaveLength(236);
    }
  });

  test("走時は距離とともに増え、S 波は P 波より遅い (逆に引けることの前提)", () => {
    for (const ph of ["p", "s"] as const)
      for (const r of table[ph])
        for (let j = 1; j < r.length; j++)
          expect(r[j]!).toBeGreaterThanOrEqual(r[j - 1]!);
    table.p.forEach((r, i) =>
      r.forEach((t, j) => expect(table.s[i]![j]!).toBeGreaterThanOrEqual(t)),
    );
  });

  test("元の表の値のまま (深さ 0・距離 0〜8 km と、いちばん端)", () => {
    expect(table.p[0]!.slice(0, 5)).toEqual([0, 0.4, 0.8, 1.2, 1.7]);
    expect(table.s[0]!.slice(0, 5)).toEqual([0, 0.7, 1.4, 2.1, 2.8]);
    expect(table.p.at(-1)!.at(-1)).toBe(213.9);
    expect(table.s.at(-1)!.at(-1)).toBe(384.7);
  });
});

describe("波の広がりの半径", () => {
  test("走時表の格子の上では、表の距離をそのまま返す", () => {
    const j = table.dists.indexOf(100);
    const d = table.depths.indexOf(10);
    expect(waveRadiusKm(table, "p", 10, table.p[d]![j]!)).toBeCloseTo(100, 0);
    expect(waveRadiusKm(table, "s", 10, table.s[d]![j]!)).toBeCloseTo(100, 0);
  });

  test("時間が経つほど広がり、S 波は P 波より内側", () => {
    const p20 = waveRadiusKm(table, "p", 10, 20)!;
    const p30 = waveRadiusKm(table, "p", 10, 30)!;
    const s20 = waveRadiusKm(table, "s", 10, 20)!;
    expect(p30).toBeGreaterThan(p20);
    expect(s20).toBeLessThan(p20);
  });

  test("深い地震は、震央の真上 (地表) に届くまで円を描かない", () => {
    // 深さ 100 km の P 波は地表まで 10 秒ほどかかる
    expect(waveRadiusKm(table, "p", 100, 5)).toBeNull();
    expect(waveRadiusKm(table, "p", 100, 20)).toBeGreaterThan(0);
  });

  test("表の外 (2000 km より先) は描かない", () => {
    expect(waveRadiusKm(table, "p", 10, 400)).toBeNull();
  });

  test("円は震央から同じ距離の閉じた線", () => {
    const pts = ring(139.9, 36.1, 120);
    expect(pts[0]).toEqual(pts.at(-1)!);
    for (const pt of pts) expect(km([139.9, 36.1], pt)).toBeCloseTo(120, 0);
  });
});

describe("円を描く緊急地震速報", () => {
  test("いま出ている、震源と発生時刻のある報を描く", () => {
    expect(waveSources([quake()], t0 + 10_000)).toHaveLength(1);
  });

  test.each([
    ["取消", { cancelled: true }],
    ["最終報", { final: true }],
    ["訓練", { status: "training" as const }],
    ["仮定震源", { assumed: true }],
    ["発生時刻が無い", { originTime: undefined }],
    [
      "深さが無い",
      { hypocenter: { name: "茨城県南部", lat: 36.1, lon: 139.9 } },
    ],
  ])("%s は描かない", (_, over) => {
    expect(waveSources([quake(over)], t0 + 10_000)).toHaveLength(0);
  });

  test("発生から 3 分を過ぎたら消す", () => {
    expect(waveSources([quake()], t0 + WAVE_MAX_MS)).toHaveLength(1);
    expect(waveSources([quake()], t0 + WAVE_MAX_MS + 1)).toHaveLength(0);
  });

  test("別の地震は別々に描く (地震ごとに P 波と S 波の 2 本)", () => {
    const other = quake({
      eventId: "20261114090830",
      hypocenter: { name: "日向灘", lat: 32.0, lon: 132.0, depthKm: 30 },
    });
    const f = waveFeatures([quake(), other], table, t0 + 40_000).features;
    expect(f.map((x) => x.properties.phase)).toEqual(["p", "s", "p", "s"]);
  });

  test("走時表を読めていなければ何も描かない", () => {
    expect(waveFeatures([quake()], null, t0 + 40_000).features).toHaveLength(0);
  });
});

describe("地点ごとの到達時刻・秒数を出さない (docs/design.md の 5 章)", () => {
  test("円の地物が持つのは P か S かだけ", () => {
    for (const f of waveFeatures([quake()], table, t0 + 40_000).features)
      expect(Object.keys(f.properties)).toEqual(["phase"]);
  });

  test("円の層は字を描かない (symbol の層が無い)", () => {
    const style = baseStyle() as {
      layers: { id: string; type: string; source?: string }[];
    };
    const layers = style.layers.filter((l) => l.source === "eew-waves");
    expect(layers.map((l) => l.id)).toEqual([
      "eew-wave-glow",
      "eew-wave-p",
      "eew-wave-s",
    ]);
    for (const l of layers) expect(l.type).toBe("line");
  });

  test("緊急地震速報の型に、到達時刻・猶予・カウントダウンの項目が無い", async () => {
    const src = await Bun.file(
      new URL("../src/lib/model.ts", import.meta.url),
    ).text();
    const body = /export interface Eew \{([\s\S]*?)\n\}/.exec(src)?.[1] ?? "";
    expect(body).not.toBe("");
    expect(body).not.toMatch(/^\s+(arriv|eta|countdown|remain|grace)\w*\??:/im);
  });
});

describe("毎秒は描き直さない端末が描き直す時刻", () => {
  const deep = quake({
    hypocenter: { name: "千葉県東方沖", lat: 35.7, lon: 140.9, depthKm: 100 },
  });
  const surface = (ph: "p" | "s") =>
    t0 + table[ph][table.depths.indexOf(100)]![0]! * 1000;

  test("波が地表に届く時刻と、時間切れの時刻を順に返す", () => {
    expect(nextWaveChange([deep], table, t0 + 1000)).toBe(surface("p"));
    expect(nextWaveChange([deep], table, surface("p"))).toBe(surface("s"));
    expect(nextWaveChange([deep], table, surface("s"))).toBe(
      t0 + WAVE_MAX_MS + 1,
    );
  });

  test("時間切れの後と、描く報が無いときは無い", () => {
    expect(nextWaveChange([deep], table, t0 + WAVE_MAX_MS + 1)).toBeNull();
    expect(nextWaveChange([], table, t0)).toBeNull();
  });
});
