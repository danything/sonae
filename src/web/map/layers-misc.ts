/**
 * 指定緊急避難場所・海しるの点・火山の監視カメラ・災害時の通行止め・中継の源の様子
 */
import type { Map as MapLibreMap } from "maplibre-gl";

import { CAMERAS_URL } from "#lib/map/cameras.ts";
import { TEXT_FONT_CSS } from "#lib/map/font.ts";
import { MARINE_URL, type MarineResponse } from "#lib/map/marine.ts";
import {
  type RoadResponse,
  ROADS_REFRESH_MS,
  ROADS_URL,
} from "#lib/map/roads.ts";
import {
  GSI,
  mergeShelters,
  SHELTER_LAYERS,
  SHELTER_MIN_ZOOM,
  SHELTER_TILE_ZOOM,
  tilesIn,
} from "#lib/map/style.ts";
import { relayIdOf } from "#lib/relay-view.ts";
import type { RelaySourceId } from "#lib/relay.ts";

import { type MapCtx, setData, sig } from "./context.ts";

/**
 * 避難場所の印。ふつうは緑の角丸の四角に白い「避」、福祉避難所は白い角丸の四角に緑の太い縁と緑の「福」
 * (地と字の色を入れ替えて、遠目にも見分けられるようにする)。端末の字体で 1 度だけ描く
 */
export function shelterIcon(welfare: boolean): ImageData {
  const s = 40;
  const c = document.createElement("canvas");
  c.width = s;
  c.height = s;
  const g = c.getContext("2d");
  if (!g) return new ImageData(s, s);
  g.fillStyle = "#ffffff";
  g.beginPath();
  g.roundRect(0, 0, s, s, 9);
  g.fill();
  g.fillStyle = "#00873c";
  g.beginPath();
  g.roundRect(3, 3, s - 6, s - 6, 7);
  g.fill();
  if (welfare) {
    g.fillStyle = "#ffffff";
    g.beginPath();
    g.roundRect(7, 7, s - 14, s - 14, 4);
    g.fill();
  }
  g.fillStyle = welfare ? "#00873c" : "#ffffff";
  g.font = `bold ${welfare ? 20 : 24}px ${TEXT_FONT_CSS}`;
  g.textAlign = "center";
  g.textBaseline = "middle";
  g.fillText(welfare ? "福" : "避", s / 2, s / 2 + 1);
  return g.getImageData(0, 0, s, s);
}

/** 指定緊急避難場所・指定避難所 (寄せたときだけ、見ている範囲のタイルを読む) */
export function shelters(ctx: MapCtx): () => Promise<void> {
  /** 読んだタイル (層とタイルの組) の中身。読めなければ null。同じタイルは読み直さない */
  const cache = new Map<string, Promise<unknown[] | null>>();
  let shelterSig = "";
  return async () => {
    const m = ctx.map.peek();
    if (!m || m.getZoom() < SHELTER_MIN_ZOOM - 0.01) return;
    const b = m.getBounds();
    const tiles = tilesIn(
      [b.getWest(), b.getSouth(), b.getEast(), b.getNorth()],
      SHELTER_TILE_ZOOM,
    );
    const next = sig(tiles);
    if (next === shelterSig) return;
    shelterSig = next;
    let missed = false;
    const parts = await Promise.all(
      tiles.flatMap(([x, y]) =>
        SHELTER_LAYERS.map(async (layer) => {
          const url = `${GSI}/${layer}/${SHELTER_TILE_ZOOM}/${x}/${y}.geojson`;
          let p = cache.get(url);
          if (!p) {
            p = fetch(url)
              .then(async (r) => {
                // タイルの無い所 (海など) は 404。そこは空
                if (r.status === 404) return [];
                if (!r.ok) throw new Error(String(r.status));
                return (
                  ((await r.json()) as { features?: unknown[] }).features ?? []
                );
              })
              .catch(() => {
                cache.delete(url);
                return null;
              });
            cache.set(url, p);
          }
          const features = await p;
          missed ||= features === null;
          return { layer, features: (features ?? []) as never[] };
        }),
      ),
    );
    if (shelterSig !== next) return;
    // 読めなかったタイルがあれば、同じ範囲のまま次に動かしたときも読み直す (通信が不安定なときに出ないままにしない)
    if (missed) shelterSig = "";
    const map = ctx.map.peek();
    if (map)
      setData(map, "shelters", {
        type: "FeatureCollection",
        features: mergeShelters(parts),
      });
  };
}

/** 海しるの点: サーバーが 1 日 1 回取って置いたものを 1 度だけ読む。キーの無いサーバーでは空 (層を出さない) */
export async function loadMarine(ctx: MapCtx, m: MapLibreMap): Promise<void> {
  try {
    const r = await fetch(MARINE_URL);
    if (!r.ok) return;
    const body = (await r.json()) as MarineResponse;
    if (body.enabled && ctx.map.peek() === m) setData(m, "marine", body.data);
  } catch {
    // 読めなくても地図はそのまま (点を出さないだけ)
  }
}

/** 火山の監視カメラ: カメラの位置の表 (気象庁の地図の GeoJSON から作ったもの) を 1 度だけ読む */
export async function loadCameras(ctx: MapCtx, m: MapLibreMap): Promise<void> {
  try {
    const r = await fetch(CAMERAS_URL);
    if (!r.ok) return;
    const body = (await r.json()) as unknown;
    if (ctx.map.peek() === m) setData(m, "cameras", body);
  } catch {
    // 読めなくても地図はそのまま (印を出さないだけ)
  }
}

/**
 * 災害時の通行止めと通れた道 (目安)。サーバーが 30 分ごとに取って置いたものを読み、開いている間は 10 分ごとに読み直す。
 * 災害が無い間は空 (層を出さない)。開いた後に起きた災害も出すので、空でも読み直す
 */
export async function loadRoads(ctx: MapCtx, m: MapLibreMap): Promise<void> {
  try {
    const r = await fetch(ROADS_URL);
    if (r.ok) {
      const body = (await r.json()) as RoadResponse;
      if (ctx.map.peek() !== m) return;
      setData(m, "roads", body.data);
      ctx.roadSpeedShown.value = body.data.features.some(
        (f) => f.properties.kind === "speed",
      );
    }
  } catch {
    // 読めなくても地図はそのまま (次の回にまた読む)
  }
  setTimeout(() => {
    if (ctx.map.peek() === m) void loadRoads(ctx, m);
  }, ROADS_REFRESH_MS);
}

/** いま見えている層が読んでいる中継の源を数え直す (描き終えるたび。取れていない源の注を出すため) */
export function scanRelay(ctx: MapCtx, m: MapLibreMap): void {
  const z = m.getZoom();
  const ids = new Set<RelaySourceId>();
  for (const id of m.getLayersOrder()) {
    const l = m.getLayer(id) as
      { source?: string; isHidden?: (zoom: number) => boolean } | undefined;
    if (!l?.source || l.isHidden?.(z)) continue;
    const s = m.getSource(l.source) as
      { tiles?: string[]; url?: string } | undefined;
    for (const u of [...(s?.tiles ?? []), s?.url ?? ""]) {
      const r = relayIdOf(u);
      if (r) ids.add(r);
    }
    // 避難場所は画面が地理院のタイルを読んで GeoJSON の source に入れている
    if (id === "shelters") ids.add("gsi");
  }
  // 重ねるハザードマップを出していれば、公式の凡例の画像も読んでいる
  if (ids.has("disaportal")) ids.add("disaportal-legend");
  const used = ctx.relayUsed.peek();
  if (ids.size !== used.size || [...ids].some((id) => !used.has(id)))
    ctx.relayUsed.value = ids;
}
