/**
 * 緊急地震速報の P 波・S 波の広がりの円 (docs/map.md の「緊急地震速報の揺れの広がり」)。
 * 電文の震源 (緯度・経度・深さ) と発生時刻から、JMA2001 走時表で「いま P 波・S 波が届いていると推定される範囲」の
 * 半径を求め、震央を中心にした円の線にする。
 *
 * **円の半径だけを求める。** 地点ごとの到達時刻・到達までの秒数・予想震度は求めない・持たない・出さない
 * (気象庁の回答、2026-12-21。docs/design.md の 5 章)。円の地物が持つのは P か S か (`phase`) だけ。
 * DOM にも MapLibre にも触らない (試験できるように)
 */
import type { Eew } from "#lib/model.ts";

/** 走時表 (`tools/traveltime/build.sh` が作る `static/traveltime/jma2001.json`) */
export const TRAVEL_URL = "/traveltime/jma2001.json";

export interface TravelTable {
  /** 深さ (km)。小さい順 */
  depths: number[];
  /** 震央距離 (km)。小さい順 */
  dists: number[];
  /** `p[深さの番号][距離の番号]` = P 波の走時 (秒) */
  p: number[][];
  s: number[][];
}

export type Phase = "p" | "s";

/** 発生からこれだけ過ぎたら円を消す (緊急地震速報を「いま出ている」とする長さと同じ。`#lib/eew.ts`) */
export const WAVE_MAX_MS = 3 * 60_000;
/** 円を描き直す間 */
export const WAVE_TICK_MS = 1000;
/** 円の点の数 */
const RING_POINTS = 128;
const EARTH_KM = 6371;

/** 円を描く緊急地震速報の震源 */
export interface WaveSource {
  eventId: string;
  lon: number;
  lat: number;
  depthKm: number;
  /** 発生時刻 (ms) */
  origin: number;
}

/**
 * 円を描く緊急地震速報。いま出ていて (訓練・試験・取消・最終報を除く)、震源の緯度・経度・深さと発生時刻があり、
 * 発生から `WAVE_MAX_MS` の間のもの。仮定震源 (PLUM 法・レベル法) は深さと発生時刻が仮の値なので描かない
 */
export function waveSources(eews: readonly Eew[], now: number): WaveSource[] {
  const out: WaveSource[] = [];
  for (const e of eews) {
    const h = e.hypocenter;
    if (e.status !== "normal" || e.cancelled || e.final || e.assumed) continue;
    if (h?.lat === undefined || h.lon === undefined) continue;
    if (h.depthKm === undefined || e.originTime === undefined) continue;
    const origin = Date.parse(e.originTime);
    const elapsed = now - origin;
    if (!Number.isFinite(origin) || elapsed < 0 || elapsed > WAVE_MAX_MS)
      continue;
    out.push({
      eventId: e.eventId,
      lon: h.lon,
      lat: h.lat,
      depthKm: h.depthKm,
      origin,
    });
  }
  return out;
}

/** 小さい順の並びで、`v` を挟む番号 (`xs[i] <= v <= xs[i + 1]`)。外なら端に寄せる */
function bracket(xs: readonly number[], v: number): number {
  let lo = 0;
  let hi = xs.length - 2;
  while (lo < hi) {
    const mid = (lo + hi + 1) >> 1;
    if ((xs[mid] ?? 0) <= v) lo = mid;
    else hi = mid - 1;
  }
  return Math.max(0, lo);
}

/** 深さ `depthKm` の走時の並び (距離の番号 → 秒)。走時表を深さで線形に補う */
function timesAt(table: TravelTable, phase: Phase, depthKm: number) {
  const rows = table[phase];
  const d = Math.min(Math.max(depthKm, 0), table.depths.at(-1) ?? 0);
  const i = bracket(table.depths, d);
  const d0 = table.depths[i] ?? 0;
  const d1 = table.depths[i + 1] ?? d0;
  const w = d1 > d0 ? (d - d0) / (d1 - d0) : 0;
  const a = rows[i] ?? [];
  const b = rows[i + 1] ?? a;
  return (j: number) => (a[j] ?? 0) * (1 - w) + (b[j] ?? 0) * w;
}

/**
 * 深さ `depthKm` の震源から、`elapsedS` 秒で波が広がった震央距離 (km)。走時表を深さで線形に補った走時の並びを、
 * 距離で線形に逆に引く。まだ地表に届いていない (震央の真上の走時より前)・表の外 (2000 km より先) なら null
 */
export function waveRadiusKm(
  table: TravelTable,
  phase: Phase,
  depthKm: number,
  elapsedS: number,
): number | null {
  const time = timesAt(table, phase, depthKm);
  const last = table.dists.length - 1;
  if (elapsedS < time(0) || elapsedS > time(last)) return null;
  // 走時は距離とともに増える (試験で確かめる)
  let lo = 0;
  let hi = last;
  while (hi - lo > 1) {
    const mid = (lo + hi) >> 1;
    if (time(mid) <= elapsedS) lo = mid;
    else hi = mid;
  }
  const t0 = time(lo);
  const t1 = time(hi);
  const x0 = table.dists[lo] ?? 0;
  const x1 = table.dists[hi] ?? x0;
  return t1 > t0 ? x0 + ((elapsedS - t0) / (t1 - t0)) * (x1 - x0) : x0;
}

/** 中心から `km` の円 (大円距離) の閉じた線 [経度, 緯度][] */
export function ring(lon: number, lat: number, km: number): [number, number][] {
  const rad = Math.PI / 180;
  const lat1 = lat * rad;
  const lon1 = lon * rad;
  const ang = km / EARTH_KM;
  const pts: [number, number][] = [];
  for (let k = 0; k <= RING_POINTS; k++) {
    const bearing = ((k % RING_POINTS) / RING_POINTS) * 2 * Math.PI;
    const lat2 = Math.asin(
      Math.sin(lat1) * Math.cos(ang) +
        Math.cos(lat1) * Math.sin(ang) * Math.cos(bearing),
    );
    const lon2 =
      lon1 +
      Math.atan2(
        Math.sin(bearing) * Math.sin(ang) * Math.cos(lat1),
        Math.cos(ang) - Math.sin(lat1) * Math.sin(lat2),
      );
    // 経度は中心のまわりに寄せる (日付変更線をまたいでも線が地球を一周しないように)
    let x = lon2 / rad;
    while (x - lon > 180) x -= 360;
    while (x - lon < -180) x += 360;
    pts.push([Math.round(x * 1e4) / 1e4, Math.round((lat2 / rad) * 1e4) / 1e4]);
  }
  return pts;
}

export interface WaveFeature {
  type: "Feature";
  /** P 波か S 波かだけ。時刻・秒数・震度は持たない */
  properties: { phase: Phase };
  geometry: { type: "LineString"; coordinates: [number, number][] };
}

/** いま描く円の線。地震ごとに P 波と S 波の 2 本 (まだ地表に届いていない波と、表の外の波は描かない) */
export function waveFeatures(
  eews: readonly Eew[],
  table: TravelTable | null,
  now: number,
): { type: "FeatureCollection"; features: WaveFeature[] } {
  const features: WaveFeature[] = [];
  if (table)
    for (const src of waveSources(eews, now)) {
      const elapsedS = (now - src.origin) / 1000;
      for (const phase of ["p", "s"] as const) {
        const km = waveRadiusKm(table, phase, src.depthKm, elapsedS);
        if (km === null || km <= 0) continue;
        features.push({
          type: "Feature",
          properties: { phase },
          geometry: {
            type: "LineString",
            coordinates: ring(src.lon, src.lat, km),
          },
        });
      }
    }
  return { type: "FeatureCollection", features };
}

/**
 * 円の出る・消える次の時刻 (ms)。P 波・S 波が震央の真上 (地表) に届く時刻と、発生から `WAVE_MAX_MS` を過ぎる時刻の
 * うち、`now` より後でいちばん早いもの。無ければ null。毎秒は描き直さない端末が、この時刻にだけ描き直すのに使う
 */
export function nextWaveChange(
  eews: readonly Eew[],
  table: TravelTable,
  now: number,
): number | null {
  let next: number | null = null;
  for (const src of waveSources(eews, now)) {
    const at = [
      src.origin + timesAt(table, "p", src.depthKm)(0) * 1000,
      src.origin + timesAt(table, "s", src.depthKm)(0) * 1000,
      src.origin + WAVE_MAX_MS + 1,
    ];
    for (const t of at) if (t > now && (next === null || t < next)) next = t;
  }
  return next;
}
