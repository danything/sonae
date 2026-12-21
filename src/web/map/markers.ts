/**
 * 地図の上の DOM の印: 震度のラベル・震央の ×・火山の三角・検索で選んだ場所の丸 (QuakeMap.svelte の同じ所を写したもの)。
 * 字を描くのに地図用の字体を落とさないよう、MapLibre の層でなく DOM の印で置く
 */
import type { Marker } from "maplibre-gl";

import {
  INTENSITY_COLORS,
  VOLCANO_COLORS,
  volcanoKindText,
} from "#lib/format.ts";
import { intensityLabels, volcanoMarks } from "#lib/map/style.ts";
import { intensityLabel } from "#lib/model.ts";

import { effect, onCleanup, untrack } from "../signal.ts";
import { moveCamera } from "./camera.ts";
import { type MapCtx, sig } from "./context.ts";
import { eewSig } from "./layers-quake.ts";
import { focusPadding } from "./focus.ts";

/** 震央の ×。MapLibre は印の要素そのものの transform で場所を決めるので、脈打たせるのは中の要素 */
export function epicenter(title: string, eew: boolean): HTMLElement {
  const outer = document.createElement("div");
  const inner = document.createElement("span");
  inner.className = eew ? "epicenter eew" : "epicenter";
  outer.title = title;
  outer.append(inner);
  return outer;
}

export function setupMarkers(ctx: MapCtx): void {
  const { p } = ctx;
  let markers: Marker[] = [];
  let volcanoMarkers: Marker[] = [];
  let markedSig = "";
  let volcanoSig = "";
  let foundMarker: Marker | undefined;
  let foundN = 0;
  onCleanup(() => {
    markedSig = "";
    volcanoSig = "";
    foundMarker?.remove();
    foundMarker = undefined;
    foundN = 0;
    for (const m of [...markers, ...volcanoMarkers]) m.remove();
    markers = [];
    volcanoMarkers = [];
  });

  // 震度のラベル・震央の印
  effect(() => {
    const map = ctx.map.value;
    const M = ctx.Marker;
    if (!map || !M) return;
    const quake = p.quake.value;
    const eews = p.eews.value;
    const foreignQuake = p.foreignQuake.value;
    const next = sig(
      quake?.id,
      quake?.updatedAt,
      eewSig(eews),
      foreignQuake?.id,
    );
    if (next === markedSig) return;
    markedSig = next;
    for (const m of markers) m.remove();
    markers = [];
    if (quake) {
      for (const l of intensityLabels(
        quake.areas,
        ctx.points,
        ctx.codeByName,
      )) {
        const el = document.createElement("span");
        const c = INTENSITY_COLORS[l.int];
        el.className = "int-label";
        el.textContent = intensityLabel(l.int);
        el.title = `${l.name} 震度${intensityLabel(l.int)}`;
        if (c) {
          el.style.background = c.bg;
          el.style.color = c.fg;
        }
        markers.push(new M({ element: el }).setLngLat(l.at).addTo(map));
      }
    }
    if (
      quake?.hypocenter?.lat !== undefined &&
      quake.hypocenter.lon !== undefined
    ) {
      const el = epicenter(`震央 ${quake.hypocenter.name}`, false);
      markers.push(
        new M({ element: el })
          .setLngLat([quake.hypocenter.lon, quake.hypocenter.lat])
          .addTo(map),
      );
    }
    if (foreignQuake) {
      const el = epicenter(`震央 ${foreignQuake.place}`, false);
      markers.push(
        new M({ element: el })
          .setLngLat([foreignQuake.lon, foreignQuake.lat])
          .addTo(map),
      );
    }
    for (const e of eews) {
      if (
        e.cancelled ||
        e.hypocenter?.lat === undefined ||
        e.hypocenter.lon === undefined
      )
        continue;
      const el = epicenter(
        `緊急地震速報の震央 ${e.hypocenter.name}${e.assumed ? " (仮定震源)" : ""}`,
        true,
      );
      markers.push(
        new M({ element: el })
          .setLngLat([e.hypocenter.lon, e.hypocenter.lat])
          .addTo(map),
      );
    }
  });

  // 火山の印 (三角と警戒の段の数字)。色は気象庁の配色の指針の噴火警報・予報の色
  effect(() => {
    const map = ctx.map.value;
    const M = ctx.Marker;
    if (!map || !M) return;
    const marks = volcanoMarks(
      p.volcanoes.value,
      p.volcano.value,
      ctx.volcanoPoints.value,
    );
    const next = sig(marks);
    if (next === volcanoSig) return;
    volcanoSig = next;
    for (const m of volcanoMarkers) m.remove();
    volcanoMarkers = [];
    for (const v of marks) {
      const outer = document.createElement("div");
      const el = document.createElement("span");
      const c = v.level ? VOLCANO_COLORS[v.level] : undefined;
      el.className = v.selected ? "volcano-mark selected" : "volcano-mark";
      el.textContent = v.level ? String(v.level) : "";
      if (c) {
        el.style.setProperty("--volcano-bg", c.bg);
        el.style.color = c.fg;
      }
      outer.className = "volcano-wrap";
      outer.title = `${v.name} ${volcanoKindText(v.kind)}`;
      outer.append(el);
      // 段が分からない火山は三角に数字が無いので、横に種類を字で出す (色だけに頼らない)
      if (v.label) {
        const cap = document.createElement("span");
        cap.className = "volcano-caption";
        cap.textContent = v.label;
        const lc = v.labelLevel ? VOLCANO_COLORS[v.labelLevel] : undefined;
        if (lc) {
          cap.style.background = lc.bg;
          cap.style.color = lc.fg;
        }
        outer.append(cap);
      }
      volcanoMarkers.push(
        new M({ element: outer, anchor: "bottom" }).setLngLat(v.at).addTo(map),
      );
    }
  });

  // ---- 検索の欄で選んだ場所 (寄せて小さい印を置く。docs/map.md の「場所の検索」) ----
  effect(() => {
    const map = ctx.map.value;
    const M = ctx.Marker;
    if (!map || !M) return;
    const found = p.found.value;
    if (!found) {
      foundMarker?.remove();
      foundMarker = undefined;
      return;
    }
    if (found.n === foundN) return;
    foundN = found.n;
    const place = found.place;
    // 人が探して寄せた所なので、詳しい内容を閉じても元の位置へ戻さない
    untrack(() => ctx.keeper.moved());
    // スマホの形で地図のタブへ移るのと同時なので、地図の箱の大きさを測り直してから寄せる
    map.resize();
    if (place.bounds) {
      // 市町村は外枠が収まるように (寄せすぎない)
      const cam = map.cameraForBounds(
        [
          [place.bounds[0], place.bounds[1]],
          [place.bounds[2], place.bounds[3]],
        ],
        { padding: untrack(() => focusPadding(ctx)) },
      );
      moveCamera(
        map,
        cam
          ? { ...cam, zoom: Math.min(cam.zoom ?? 11, 13) }
          : { center: place.at, zoom: 11 },
      );
    } else {
      // 住所は街区の代表の点なので、家のまわりが分かるくらいまで
      moveCamera(map, { center: place.at, zoom: Math.max(map.getZoom(), 16) });
    }
    foundMarker?.remove();
    const el = document.createElement("div");
    el.className = "found-mark";
    el.title = place.label;
    el.setAttribute("aria-label", `探した場所 ${place.label}`);
    el.setAttribute("role", "img");
    foundMarker = new M({ element: el }).setLngLat(place.at).addTo(map);
  });
}
