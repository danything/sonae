/**
 * 選んだものへ寄せる・詳しい内容を閉じたら戻す (docs/map.md)。
 * 出ている緊急地震速報・選んだ火山・海外の地震・府県予報区・地震の順に、先にあるものへ寄せる (0.3 秒の easeTo。camera.ts)。
 * 続報で中身が変わるたびに寄せ直すと、見ている所が勝手に動くので、寄せるのは寄せ先が替わったときだけ。
 * 寄せた緊急地震速報の円が見える範囲を出そうになったら、引く (`followWave`)
 */
import type { Map as MapLibreMap } from "maplibre-gl";

import { ashBounds } from "#lib/map/ash.ts";
import type { Box } from "#lib/map/edges.ts";
import { JAPAN_BOUNDS, officeBounds, volcanoMarks } from "#lib/map/style.ts";
import { typhoonBounds } from "#lib/map/typhoon.ts";
import {
  ringReach,
  type TravelTable,
  waveKm,
  waveSources,
} from "#lib/map/waves.ts";

import { effect, untrack } from "../signal.ts";
import { moveCamera, viewOf } from "./camera.ts";
import type { MapCtx } from "./context.ts";

/**
 * 範囲へ寄せるときの余白 (px)。下は右下のハザードマップの選択と現在地のボタンと隅の出典、
 * スマホの形の下は浮いている下のタブと dock の分を空ける。
 * 左下に置いたもの (`corner`) があれば、広い形はその幅を左に、スマホの形 (幅が狭い) はその上の端までを下に空ける
 */
export function focusPadding(ctx: MapCtx): Box {
  const container = ctx.container;
  const phone = document.documentElement.hasAttribute("data-phone");
  const h = container?.clientHeight ?? 0;
  const box = container?.getBoundingClientRect();
  const c = ctx.p.corner.value?.getBoundingClientRect();
  const top = 24;
  let bottom = phone ? 210 : 90;
  let left = 24;
  if (box && c && c.width > 0) {
    if (phone) bottom = Math.max(bottom, box.bottom - c.top + 12);
    else left = Math.max(left, c.right - box.left + 12);
  }
  // 地図が低すぎて余白が収まらないときは、余白を詰める (cameraForBounds が寄せ先を返さなくなる)
  const k = h > 0 ? Math.min(1, (h * 0.6) / (top + bottom)) : 1;
  return { top: top * k, bottom: bottom * k, left, right: 24 };
}

/** 円に合わせて引く長さ (ミリ秒) */
const FOLLOW_EASE_MS = 600;
/** 引く限度のズーム (日本の広い範囲が見える) */
const FOLLOW_MIN_ZOOM = 4;

/**
 * 寄せた緊急地震速報の P 波の円が見える範囲からはみ出しそうなら、円がその半分の大きさになるまで引く (震央を中心に)。
 * 人が動かした後 (`keeper.following`) と、ほかのものを選んでいる間・地図のメニューを開いている間 (動くと閉じる) は引かない
 */
export function followWave(
  ctx: MapCtx,
  map: MapLibreMap,
  table: TravelTable,
): void {
  const { p } = ctx;
  if (!ctx.keeper.following || map.isMoving()) return;
  if (
    ctx.placeMenu.peek() ||
    p.quake.peek() ||
    p.volcano.peek() ||
    p.foreignQuake.peek() ||
    p.office.peek() ||
    p.typhoon.peek()
  )
    return;
  const eew = p.eews.peek().find((e) => !e.cancelled);
  const now = Date.now();
  const src = waveSources(eew ? [eew] : [], now)[0];
  const km = src && waveKm(table, "p", src.depthKm, (now - src.origin) / 1000);
  if (!src || !km) return;
  const { clientWidth: w, clientHeight: h } = map.getContainer();
  const pad = focusPadding(ctx);
  // 震央 (画面の真ん中) から余白までの長さ。低い地図では下の余白が真ん中まで来るので、4 分の 1 は取る
  const room = Math.max(
    Math.min(w, h) / 4,
    Math.min(
      w / 2 - Math.max(pad.left, pad.right),
      h / 2 - Math.max(pad.top, pad.bottom),
    ),
  );
  // MapLibre の世界の幅は、ズーム 0 で 512px
  const fit = Math.log2((room * 2 * Math.PI) / (512 * ringReach(src.lat, km)));
  if (fit >= map.getZoom()) return;
  const min = Math.min(
    FOLLOW_MIN_ZOOM,
    map.cameraForBounds(JAPAN_BOUNDS)?.zoom ?? FOLLOW_MIN_ZOOM,
  );
  const zoom = Math.max(fit - 1, min);
  if (zoom < map.getZoom())
    moveCamera(map, { center: [src.lon, src.lat], zoom }, FOLLOW_EASE_MS);
}

export function setupFocus(ctx: MapCtx): void {
  const { p, keeper } = ctx;
  let focused = "";
  /**
   * 選んだものへ寄せる直前に、詳しい内容を開いているか、出た緊急地震速報へ寄せるなら、いまの位置を控える
   * (開いたまま移ったときと、続報や別の速報が来たときは最初のまま)。緊急地震速報は、届いた所ではまだ自動で
   * 開いていない (`selected` が偽) ので、`eew` で控える
   */
  const remember = (map: MapLibreMap, eew = false) =>
    keeper.focus(
      viewOf(map),
      untrack(() => p.selected.value),
      eew,
    );

  // スマホの形は一覧のタブでも地図を上に残すので、選んだときに寄せれば地図のタブでも見えている
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const eews = p.eews.value;
    const volcano = p.volcano.value;
    const foreignQuake = p.foreignQuake.value;
    const office = p.office.value;
    const offices = ctx.offices.value;
    const typhoon = p.typhoon.value;
    const quake = p.quake.value;
    const ashMap = ctx.ashMap.value;
    const eew = eews.find((e) => !e.cancelled);
    // 選んだ火山の報があれば、その火山へ (緊急地震速報が出ている間はそちらが先)
    const vm =
      !eew && volcano
        ? volcanoMarks([], volcano, ctx.volcanoPoints.value).find(
            (m) => m.selected,
          )
        : undefined;
    // 選んだ海外の地震は、日本から遠いことが多いので、寄せずに引いて見せる
    const fq = !eew && !vm ? foreignQuake : null;
    // 選んだ府県予報区は、警報・注意報の出ている市町村等が画面に収まるように (表を読むまでは待つ)
    const ob =
      !eew && !vm && !fq && office && offices
        ? officeBounds(
            offices,
            office,
            p.warnings.value
              .filter((w) => w.status === "normal" && w.office.code === office)
              .flatMap((w) => w.areas.map((a) => a.code)),
          )
        : undefined;
    // 選んだ台風は、いまの強風域と予報円・暴風警戒域が収まるように (続報では寄せ直さない)
    const ty = !eew && !vm && !fq && !office ? typhoon : null;
    // 選んだ降灰予報の範囲を読めたら、全部の区切りの範囲が収まるように (火山へ寄せた後に 1 度だけ寄せ直す。
    // 範囲は 2 km ほどから 100 km ほどまであり、火山へ寄せるズーム 5.5 では小さすぎて見えないため)
    const ab =
      vm && ctx.ashShown.value && ashMap
        ? ashBounds(ashMap.windows)
        : undefined;
    const key = eew
      ? `eew:${eew.eventId}`
      : vm
        ? `volcano:${volcano?.id}${ab ? ":ash" : ""}`
        : fq
          ? `foreign:${fq.id}`
          : office
            ? `office:${office}`
            : ty
              ? `typhoon:${ty.series}`
              : `quake:${quake?.id ?? ""}`;
    const padding = () => focusPadding(ctx);
    if (ty) {
      if (key === focused) return;
      // 5 日先の予報円は大きいので、低い地図 (スマホの形の一覧のタブ) で全部を収めると世界が見えるほど引いてしまう。
      // ズーム 3.5 に収まらなければ、72 時間後・24 時間後までに縮めて、いまの中心に近い所を見せる
      const camFor = (h: number) => {
        const b = typhoonBounds(ty, h);
        return b
          ? map.cameraForBounds(
              [
                [b[0], b[1]],
                [b[2], b[3]],
              ],
              { padding: padding() },
            )
          : undefined;
      };
      const cam = [Number.POSITIVE_INFINITY, 72, 24]
        .map(camFor)
        .find((c, i, all) => (c?.zoom ?? 0) >= 3.5 || i === all.length - 1);
      if (!cam) return;
      focused = key;
      remember(map);
      // 小さな熱帯低気圧でも寄せすぎない (まわりの陸が分かるように)
      moveCamera(map, {
        ...cam,
        zoom: Math.max(3.5, Math.min(cam.zoom ?? 5, 6)),
      });
      return;
    }
    if (ab) {
      if (key === focused) return;
      const cam = map.cameraForBounds(
        [
          [ab[0], ab[1]],
          [ab[2], ab[3]],
        ],
        // 広い形は右下に凡例 (幅 18rem ほど) が出るので、その分を右に空ける
        {
          padding: {
            ...padding(),
            right: document.documentElement.hasAttribute("data-phone")
              ? 24
              : Math.min(320, (ctx.container?.clientWidth ?? 0) * 0.35),
          },
        },
      );
      if (!cam) return;
      focused = key;
      remember(map);
      // 小さな範囲でも寄せすぎず (まわりの町が分かるように)、大きな範囲でも引きすぎない
      moveCamera(map, {
        ...cam,
        zoom: Math.max(7, Math.min(cam.zoom ?? 9, 11)),
      });
      return;
    }
    if (office && !eew && !vm && !fq) {
      if (!ob) return;
      if (key === focused) return;
      const cam = map.cameraForBounds(ob, { padding: padding() });
      if (!cam) return;
      focused = key;
      remember(map);
      // 小さな市町村 1 つでも寄せすぎない (まわりが分かるように)
      moveCamera(map, { ...cam, zoom: Math.min(cam.zoom ?? 9, 10) });
      return;
    }
    const h = eew?.hypocenter ?? (vm || fq ? undefined : quake?.hypocenter);
    const at: [number, number] | undefined = vm
      ? vm.at
      : fq
        ? [fq.lon, fq.lat]
        : h?.lat !== undefined && h.lon !== undefined
          ? [h.lon, h.lat]
          : undefined;
    if (!at || key === focused) return;
    focused = key;
    remember(map, eew !== undefined);
    moveCamera(map, {
      center: at,
      zoom: fq ? 4 : Math.max(map.getZoom(), 5.5),
    });
  });

  // 詳しい内容を閉じていて、出ている緊急地震速報 (取消を除く) も無くなったら、寄せる前の位置へ戻す (寄せるときと
  // 同じく camera.ts で寄せる)。速報が出ている間に閉じたときは震央を見せたままにし、速報が終わったら戻す
  // (出ている間が過ぎて自動で一覧へ戻ったときも、ここで戻る)。控えている間に人が動かしたら戻さない
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const eewShown = p.eews.value.some((e) => !e.cancelled);
    if (!keeper.due(p.selected.value, eewShown)) return;
    const back = keeper.close();
    // 閉じたので、同じものをもう一度開いたら寄せ直す
    focused = "";
    if (back) moveCamera(map, back);
  });
}
