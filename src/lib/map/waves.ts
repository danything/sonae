/**
 * 緊急地震速報の P 波・S 波の広がりの円 (docs/map.md の「緊急地震速報の揺れの広がり」)。
 * 電文の震源 (緯度・経度・深さ) と発生時刻から、JMA2001 走時表で「いま P 波・S 波が届いていると推定される範囲」の
 * 半径を求め、震央を中心にした円の線にする。画面 (`src/web/map/layers-waves.ts`) は、線を数秒に 1 度だけ描き、
 * あいだは CSS の transform で広げる (`waveMotion`)。
 *
 * **円の半径だけを求める。** 地点ごとの到達時刻・到達までの秒数・予想震度は求めない・持たない・出さない
 * (気象庁の回答、2026-12-21。docs/design.md の 5 章)。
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

/**
 * 画面に出す半径 (km)。経過秒が整数のときの `waveRadiusKm` を直線で結ぶ。走時表は 0.1 秒に丸めてあり、
 * 細かく引くと速さが揺れて見えるため。地表に届く時刻は半径 0
 */
export function waveKm(
  table: TravelTable,
  phase: Phase,
  depthKm: number,
  elapsedS: number,
): number | null {
  const born = timesAt(table, phase, depthKm)(0);
  // 出る時刻 (`nextWaveChange`) ちょうどが、割り算の端数で手前にならないように
  if (elapsedS < born - 1e-6) return null;
  const t = Math.max(elapsedS, born);
  const t0 = Math.max(Math.floor(t), born);
  const t1 = Math.floor(t) + 1;
  const r0 = t0 === born ? 0 : waveRadiusKm(table, phase, depthKm, t0);
  const r1 = waveRadiusKm(table, phase, depthKm, t1);
  if (r0 === null || r1 === null) return null;
  return r0 + ((t - t0) / (t1 - t0)) * (r1 - r0);
}

type Point = [x: number, y: number];

const RAD = Math.PI / 180;
/** 緯度 (ラジアン) のメルカトルの高さ */
const mercatorY = (lat: number) => Math.asinh(Math.tan(lat));

/** 点 `a` から見た点 `b` (経度・緯度) の位置 (右と下が正)。単位は `ringPoint` と同じ */
export const mercatorOffset = (a: Point, b: Point): Point => [
  (b[0] - a[0]) * RAD,
  mercatorY(a[1] * RAD) - mercatorY(b[1] * RAD),
];

/**
 * 震央から `km` (大円距離)・方位 `bearing` (ラジアン。北から時計回り) の点の、震央からのずれ (右と下が正)。
 * 単位は、メルカトルの地図の世界の幅を 2π としたもの
 */
export function ringPoint(lat: number, km: number, bearing: number): Point {
  const lat1 = lat * RAD;
  const ang = km / EARTH_KM;
  const lat2 = Math.asin(
    Math.sin(lat1) * Math.cos(ang) +
      Math.cos(lat1) * Math.sin(ang) * Math.cos(bearing),
  );
  const x = Math.atan2(
    Math.sin(bearing) * Math.sin(ang) * Math.cos(lat1),
    Math.cos(ang) - Math.sin(lat1) * Math.sin(lat2),
  );
  return [x, mercatorY(lat1) - mercatorY(lat2)];
}

/** 半径 `km` の円が、震央から縦横にいちばん遠くまで届く長さ (単位は `ringPoint` と同じ) */
export const ringReach = (lat: number, km: number): number =>
  Math.max(...Object.values(extent(lat, km)));

/** 円の北・南の端までの高さと、東西の幅の半分 (単位は `ringPoint` と同じ) */
function extent(lat: number, km: number) {
  const ang = km / EARTH_KM;
  return {
    north: -ringPoint(lat, km, 0)[1],
    south: ringPoint(lat, km, Math.PI)[1],
    east: Math.asin(Math.min(1, Math.sin(ang) / Math.cos(lat * RAD))),
  };
}

/** 震央を原点にした transform。`translateY(ty px) scale(sx, sy)` */
export interface RingTransform {
  ty: number;
  sx: number;
  sy: number;
}

/**
 * 半径 `drawn` で描いた円を、半径 `km` の円に重ねる transform。メルカトルでは大円の円が南北にずれて伸びるので、
 * 縦と横を別々に拡大し、縦の中心も合わせる。`unit` は `ringPoint` の単位 1 あたりの px
 */
export function ringTransform(
  lat: number,
  drawn: number,
  km: number,
  unit: number,
): RingTransform {
  const a = extent(lat, drawn);
  const b = extent(lat, km);
  const sy = (b.north + b.south) / (a.north + a.south);
  return { ty: (sy * a.north - b.north) * unit, sx: b.east / a.east, sy };
}

/** 描く範囲 (px。震央が原点) */
export interface Box {
  left: number;
  top: number;
  right: number;
  bottom: number;
}

/** 線を分ける長さの目安 (px)。破線の 1 組 (線と間) の長さでもある */
const PIECE_PX = 7.5;
/** 破線の 1 組のうち線の割合 */
const DASH = 0.6;
/** 描く範囲に入るかを見る、円の分け方 */
const SECTORS = 64;
/** 1 つの区切りの線の数の上限 (寄せきったときに増えすぎないように) */
const MAX_PIECES = 1024;

/**
 * 半径 `km` の円の線の、`box` にかかる所だけの SVG の path (`d`)。かからなければ空。
 * 破線は線を 1 本ずつ描く。本数は 2 の累乗で、方位を等しく分けるので、半径を替えて描き直しても線の位置が流れない。
 * 本数が替わる大きさの前後では、1 本の線が少しずつ 2 本に分かれる (拡大縮小で並びが飛ばない)
 */
export function ringPath(
  lat: number,
  km: number,
  unit: number,
  box: Box,
  dashed: boolean,
): string {
  const radius = extent(lat, km).east * unit;
  const level = Math.log2((2 * Math.PI * radius) / PIECE_PX);
  const coarse = Math.min(
    Math.max(Math.floor(level), dashed ? 3 : 5),
    Math.log2(SECTORS * MAX_PIECES) - 1,
  );
  const count = 2 ** (coarse + 1);
  /** 隣り合う 2 本の離れ具合 (0 = つながって 1 本に見える・1 = 等しい間) */
  const split = Math.min(Math.max((level - coarse - 0.25) * 2, 0), 1);
  const sectors = Math.min(count, SECTORS);
  const per = count / sectors;
  const total = sectors * per;
  // 大きい弧の 1 本は曲げて描く
  const bends = dashed && total <= SECTORS ? 4 : 1;
  const at = (turn: number): Point => {
    const [x, y] = ringPoint(lat, km, turn * 2 * Math.PI);
    return [x * unit, y * unit];
  };
  /** 弧が両端を結ぶ線からふくらむ分 (縦横の伸びの違いの余裕を付ける) */
  const bulge = radius * (1 - Math.cos(Math.PI / sectors)) * 1.5 + 1;
  const text = ([x, y]: Point) => `${x.toFixed(2)} ${y.toFixed(2)}`;
  let d = "";
  let open = false;
  for (let s = 0; s < sectors; s++) {
    const [ax, ay] = at(s / sectors);
    const [bx, by] = at((s + 1) / sectors);
    if (
      Math.max(ax, bx) + bulge < box.left ||
      Math.min(ax, bx) - bulge > box.right ||
      Math.max(ay, by) + bulge < box.top ||
      Math.min(ay, by) - bulge > box.bottom
    ) {
      open = false;
      continue;
    }
    for (let i = 0; i < per; i++) {
      const n = s * per + i;
      const k = dashed && n % 2 ? n - (1 - DASH) * (1 - split) : n;
      if (dashed || !open) d += `M${text(at(k / total))}`;
      open = true;
      for (let j = 1; j <= bends; j++)
        d += `L${text(at((k + ((dashed ? DASH : 1) * j) / bends) / total))}`;
    }
  }
  return d;
}

/** 1 度描いた線を transform だけで広げる長さの候補 (秒)。長いものから試す */
const STEPS_S = [10, 8, 6, 5, 4, 3, 2, 1, 0.5, 0.25];
/** 広げてよい割合。線の太さも同じだけ変わるので、見て分からないくらいに */
const MAX_GROWTH = 1.1;
/** 広げてよい長さ (px)。描く範囲を画面の外へこの分だけ広げるので、大きくしすぎない */
const MAX_GROWTH_PX = 256;
/** 描き直しが遅れても止まって見えないよう、描き直す時刻の先まで動かしておく長さ (秒) */
const TAIL_S = 1;

/** 1 度描いた線の動き */
export interface WaveMotion {
  /** 線を描く半径 (km)。描き直す時刻の半径なので、それまでは縮めて出す */
  drawnKm: number;
  /** 描き直すまで (秒) */
  redrawS: number;
  /** 動き全体の長さ (秒。`redrawS` より長い) */
  lengthS: number;
  /** 時刻ごとの半径。`offset` は 0〜1 (`lengthS` に対する割合)。あいだは直線 */
  frames: { offset: number; km: number }[];
}

/** 経過 `elapsedS` 秒からの動き。まだ地表に届いていない・表の外なら null */
export function waveMotion(
  table: TravelTable,
  phase: Phase,
  src: Pick<WaveSource, "lat" | "depthKm">,
  elapsedS: number,
  unit: number,
): WaveMotion | null {
  const kmAt = (t: number) => waveKm(table, phase, src.depthKm, t);
  const from = kmAt(elapsedS);
  if (from === null) return null;
  const px = (km: number) => extent(src.lat, km).east * unit;
  const start = px(from);
  const fits = (s: number) => {
    const km = kmAt(elapsedS + s);
    if (km === null) return false;
    const end = px(km);
    return end <= start * MAX_GROWTH && end - start <= MAX_GROWTH_PX;
  };
  const redrawS = STEPS_S.find(fits) ?? 0.25;
  const lengthS = redrawS + TAIL_S;
  const times = [elapsedS];
  for (let t = Math.floor(elapsedS) + 1; t < elapsedS + lengthS; t++)
    times.push(t);
  times.push(elapsedS + lengthS);
  let last = from;
  const frames = times.map((t) => {
    last = kmAt(t) ?? last;
    return { offset: Math.min(1, (t - elapsedS) / lengthS), km: last };
  });
  return {
    drawnKm: Math.max(kmAt(elapsedS + redrawS) ?? last, 0.1),
    redrawS,
    lengthS,
    frames,
  };
}

/**
 * 線を描く範囲。広げている間のどの transform でも画面 `view` (震央が原点) を埋められる範囲
 */
export function ringBox(view: Box, transforms: readonly RingTransform[]): Box {
  const box = { ...view };
  for (const { ty, sx, sy } of transforms) {
    const x = Math.max(sx, 0.01);
    const y = Math.max(sy, 0.01);
    box.left = Math.min(box.left, view.left / x);
    box.right = Math.max(box.right, view.right / x);
    box.top = Math.min(box.top, (view.top - ty) / y);
    box.bottom = Math.max(box.bottom, (view.bottom - ty) / y);
  }
  return box;
}

/** 円のいちばん外 (線の太さの余裕を付ける) と `box` の重なる範囲。重ならなければ null */
export function ringBounds(
  lat: number,
  km: number,
  unit: number,
  box: Box,
): Box | null {
  const e = extent(lat, km);
  const pad = 8;
  const b = {
    left: Math.max(box.left, -e.east * unit - pad),
    right: Math.min(box.right, e.east * unit + pad),
    top: Math.max(box.top, -e.north * unit - pad),
    bottom: Math.min(box.bottom, e.south * unit + pad),
  };
  return b.left < b.right && b.top < b.bottom ? b : null;
}

/**
 * 円の出る・消える次の時刻 (ms)。P 波・S 波が震央の真上 (地表) に届く時刻と、発生から `WAVE_MAX_MS` を過ぎる時刻の
 * うち、`now` より後でいちばん早いもの。無ければ null。動かさない端末は、この時刻にだけ描き直す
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
