import { describe, expect, test } from "bun:test";

import { baseStyle } from "#lib/map/style.ts";
import {
  mercatorOffset,
  nextWaveChange,
  ringBounds,
  ringBox,
  ringPath,
  ringPoint,
  ringReach,
  ringTransform,
  type TravelTable,
  WAVE_MAX_MS,
  waveKm,
  waveMotion,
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

  test("円の点は、どの方位でも震央から同じ距離", () => {
    for (let b = 0; b < 360; b += 15) {
      const [x, y] = ringPoint(36.1, 120, (b * Math.PI) / 180);
      const top = Math.asinh(Math.tan((36.1 * Math.PI) / 180));
      const at: [number, number] = [
        139.9 + (x * 180) / Math.PI,
        (Math.atan(Math.sinh(top - y)) * 180) / Math.PI,
      ];
      expect(km([139.9, 36.1], at)).toBeCloseTo(120, 6);
      const [u, v] = mercatorOffset([139.9, 36.1], at);
      expect(Math.hypot(u - x, v - y)).toBeLessThan(1e-9);
    }
  });

  test("画面に出す半径は、止まらずに広がり、走時表の半径から離れない", () => {
    for (const phase of ["p", "s"] as const)
      for (const depth of [10, 50, 100]) {
        let last = 0;
        for (let n = 0; n < 3600; n++) {
          const t = n / 20;
          const shown = waveKm(table, phase, depth, t);
          const exact = waveRadiusKm(table, phase, depth, t);
          expect(shown === null).toBe(exact === null);
          if (shown === null || exact === null) continue;
          if (last > 0) expect(shown).toBeGreaterThan(last);
          last = shown;
          // 地表に届いた直後は急に広がるので、直線で結ぶとずれる
          expect(Math.abs(shown - exact)).toBeLessThan(shown > 100 ? 0.5 : 8);
        }
      }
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
    expect(
      waveSources([quake(), other], t0 + 40_000).map((x) => x.eventId),
    ).toEqual([quake().eventId, other.eventId]);
  });
});

describe("transform で広げる動き", () => {
  /** ズーム 5 と 9 の、`ringPoint` の単位 1 あたりの px */
  const units = [5, 9].map((z) => (512 * 2 ** z) / (2 * Math.PI));
  const src = { lat: 36.1, depthKm: 50 };

  test("transform で合わせた円が、その半径の円に重なる (1,400 km まで)", () => {
    for (const unit of units)
      for (const drawn of [50, 300, 700, 1400]) {
        const to = drawn / 1.1;
        const { ty, sx, sy } = ringTransform(src.lat, drawn, to, unit);
        for (let b = 0; b < 360; b += 5) {
          const [x, y] = ringPoint(src.lat, drawn, (b * Math.PI) / 180);
          const top = Math.asinh(Math.tan((src.lat * Math.PI) / 180));
          const lat =
            (Math.atan(Math.sinh(top - (y * sy + ty / unit))) * 180) / Math.PI;
          const at = km([0, src.lat], [(x * sx * 180) / Math.PI, lat]);
          // 線の太さ (1.5px) より小さいずれ
          const px = (Math.abs(at - to) / 6371) * unit * 1.3;
          expect(px).toBeLessThan(1);
        }
      }
  });

  test("描き直しの前後で半径がつながる", () => {
    for (const unit of units)
      for (const phase of ["p", "s"] as const)
        for (let t = 20; t < 170;) {
          const m = waveMotion(table, phase, src, t, unit)!;
          const next = waveMotion(table, phase, src, t + m.redrawS, unit)!;
          expect(next.frames[0]!.km).toBeCloseTo(m.drawnKm, 6);
          expect(m.frames[0]!.offset).toBe(0);
          expect(m.frames.at(-1)!.offset).toBe(1);
          expect(m.lengthS).toBeGreaterThan(m.redrawS);
          t += m.redrawS;
        }
  });

  test("線の太さが変わりすぎる前に描き直し、広がりきったら数秒に 1 度で足りる", () => {
    const [unit] = units as [number];
    const m = waveMotion(table, "s", src, 100, unit)!;
    expect(m.drawnKm / m.frames[0]!.km).toBeLessThanOrEqual(1.11);
    expect(m.redrawS).toBeGreaterThanOrEqual(5);
    expect(waveMotion(table, "s", src, 5, unit)).toBeNull();
  });

  test("描く範囲は、広げている間も画面を埋める", () => {
    const view = { left: -900, top: -200, right: 380, bottom: 520 };
    const to = { ty: 12, sx: 0.9, sy: 0.91 };
    const box = ringBox(view, [to]);
    expect(box.left * to.sx).toBeLessThanOrEqual(view.left);
    expect(box.right * to.sx).toBeGreaterThanOrEqual(view.right);
    expect(box.top * to.sy + to.ty).toBeLessThanOrEqual(view.top);
    expect(box.bottom * to.sy + to.ty).toBeGreaterThanOrEqual(view.bottom);
  });

  test("円が画面にかからなければ線は無い。寄せても線の数は増えすぎない", () => {
    const unit = (512 * 2 ** 14) / (2 * Math.PI);
    const inside = { left: -600, top: -400, right: 600, bottom: 400 };
    expect(ringPath(36, 300, unit, inside, false)).toBe("");
    const edge = ringPoint(36, 300, Math.PI / 2)[0] * unit;
    const onLine = { ...inside, left: edge - 600, right: edge + 600 };
    expect(ringBounds(36, 300, unit, onLine)).not.toBeNull();
    for (const dashed of [true, false]) {
      const d = ringPath(36, 300, unit, onLine, dashed);
      expect(d).toStartWith("M");
      expect(d.length).toBeLessThan(200_000);
    }
  });

  test("拡大縮小で破線の本数が替わっても、線の並びが飛ばない", () => {
    const wide = { left: -9999, top: -9999, right: 9999, bottom: 9999 };
    /** 0.01 度ごとに、破線の線がある所か */
    const marks = (unit: number) => {
      const on = new Uint8Array(36001);
      const n = ringPath(0, 1, unit, wide, true)
        .slice(1)
        .split("M")
        .map((dash) => {
          const at = dash.split("L").map((xy) => {
            const [x, y] = xy.split(" ").map(Number) as [number, number];
            return ((Math.atan2(x, -y) * 18000) / Math.PI + 36000) % 36000;
          });
          on.fill(1, Math.round(at[0]!), Math.round(at.at(-1)!));
        });
      expect(n.length).toBeGreaterThan(16);
      return on;
    };
    // 半径 60px から 2 回、倍になるまで。1 コマ (ズーム 0.02) で替わるのは線の一部だけ
    const zoom = (z: number) => marks(60 * 6371 * 2 ** z);
    let before = zoom(0);
    for (let z = 0.02; z < 2; z += 0.02) {
      const next = zoom(z);
      let changed = 0;
      for (let i = 0; i < 36000; i++) if (next[i] !== before[i]) changed++;
      expect(changed / 36000).toBeLessThan(0.05);
      before = next;
    }
  });

  test("円が縦横に届く長さは、どの方位の点よりも短くない", () => {
    for (const [lat, r] of [
      [36, 100],
      [45, 1400],
    ] as const)
      for (let b = 0; b < 2 * Math.PI; b += 0.1) {
        const [x, y] = ringPoint(lat, r, b);
        expect(Math.max(Math.abs(x), Math.abs(y))).toBeLessThanOrEqual(
          ringReach(lat, r) + 1e-9,
        );
      }
  });

  test("円が画面に全部入れば、範囲は円の大きさまで", () => {
    const [unit] = units as [number];
    const wide = { left: -9999, top: -9999, right: 9999, bottom: 9999 };
    const b = ringBounds(36, 100, unit, wide)!;
    expect(b.right - b.left).toBeLessThan(150);
  });
});

describe("地点ごとの到達時刻・秒数を出さない (docs/design.md の 5 章)", () => {
  test("円は字を描かず、地図の層にも持たない", async () => {
    const src = await Bun.file(
      new URL("../src/web/map/layers-waves.ts", import.meta.url),
    ).text();
    expect(src).not.toMatch(/textContent|"text"|"title"|\.title\b/);
    const style = baseStyle() as { layers: { id: string }[] };
    expect(style.layers.filter((l) => l.id.includes("wave"))).toEqual([]);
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

describe("動かさない端末が描き直す時刻", () => {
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
