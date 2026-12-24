/**
 * 地図のカメラを寄せる (選んだもの・閉じたら戻す・探した場所・現在地・吹き出し・円に合わせて引く)。docs/map.md の「寄せ方」。
 *
 * - 0.3 秒の easeTo で寄せる。寄せ先が画面の外で遠いとき・ズームが大きく替わるときは、少し引いてから寄せる flyTo (0.45 秒)
 * - 動きを減らす設定 (`prefers-reduced-motion: reduce`) と、ソフトウェアで描いている端末 (`data-lite`) は、今までどおり jumpTo
 * - JS の動きを使わない決まり (CSS の透明度と transform だけ) の例外 (持ち主の決定、2026-12-21。
 *   MapLibre が描くので重くならない)
 * - どれも `originalEvent` の無い動き (movestart にも付かない) なので、「人が動かした」の見分け (context-menu.ts) は替わらない
 */
import type {
  CameraOptions,
  LngLatLike,
  Map as MapLibreMap,
} from "maplibre-gl";

import { isLite } from "#lib/lite.ts";
import type { MapView } from "#lib/map/restore.ts";

/** 寄せる長さ (ミリ秒) */
export const EASE_MS = 300;
/** 遠くへ寄せる長さ (少し引いてから寄せる) */
export const FLY_MS = 450;

/** 動かしている途中の寄せ先 (動き終わったら消す) */
const targets = new WeakMap<MapLibreMap, CameraOptions>();

/** 外の物 (試験で差し替える)。動きを付けない端末か */
export const motion = {
  still(): boolean {
    const reduce =
      typeof matchMedia === "function" &&
      matchMedia("(prefers-reduced-motion: reduce)").matches;
    return reduce || isLite();
  },
};

/** [経度, 緯度] にする */
function lngLat(c: LngLatLike): [number, number] {
  if (Array.isArray(c)) return [c[0], c[1]];
  return "lng" in c ? [c.lng, c.lat] : [c.lon, c.lat];
}

/** 寄せ先が遠いか (中心が画面の外で、画面の大きさより離れている・ズームが 3 以上替わる) */
function far(map: MapLibreMap, cam: CameraOptions): boolean {
  if (cam.zoom !== undefined && Math.abs(cam.zoom - map.getZoom()) >= 3)
    return true;
  if (!cam.center) return false;
  const box = map.getContainer();
  const w = box.clientWidth;
  const h = box.clientHeight;
  const p = map.project(cam.center);
  return Math.hypot(p.x - w / 2, p.y - h / 2) > Math.max(w, h);
}

/** カメラを寄せる。`ms` は近くへ寄せる長さ */
export function moveCamera(
  map: MapLibreMap,
  cam: CameraOptions,
  ms = EASE_MS,
): void {
  if (motion.still()) {
    targets.delete(map);
    map.jumpTo(cam);
    return;
  }
  if (far(map, cam)) map.flyTo({ ...cam, duration: FLY_MS });
  else map.easeTo({ ...cam, duration: ms });
  targets.set(map, cam);
  // 前の動きを止めたときの moveend より後に足す (止まったら、途中で人が動かしたときも、いまの位置が寄せ先)
  map.once("moveend", () => {
    if (targets.get(map) === cam) targets.delete(map);
  });
}

/** いまの地図の位置。寄せている途中なら寄せ先 (途中の位置を控えない) */
export function viewOf(map: MapLibreMap): MapView {
  const t = targets.get(map);
  const c = map.getCenter();
  return {
    center: t?.center ? lngLat(t.center) : [c.lng, c.lat],
    zoom: t?.zoom ?? map.getZoom(),
    bearing: t?.bearing ?? map.getBearing(),
    pitch: t?.pitch ?? map.getPitch(),
  };
}
