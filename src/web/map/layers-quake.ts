/**
 * 地震・津波・緊急地震速報・気象警報・注意報・観測点・降灰予報の範囲の層。
 * 中身が変わったときだけ塗り直す (画面は 10 秒ごとに時刻を進めて並びを作り直すので、並びが替わっただけで描き直すと、
 * 印の脈打ちが繰り返し始まり、要らない描き直しも増える)
 */
import {
  ashDefaultWindow,
  ashDrawn,
  ashFeatures,
  VOLCANO_ASH_URL,
} from "#lib/map/ash.ts";
import {
  stationFeatures,
  type StationIndex,
  stationIndex,
  STATIONS_URL,
  type StationTable,
} from "#lib/map/stations.ts";
import {
  eewFill,
  foreignFeatures,
  homeFilter,
  hypocenterFeatures,
  intensityFill,
  longPeriodLine,
  officeFilter,
  type OfficeTable,
  quakeFillOpacity,
  specialWarningFilter,
  tsunamiPaint,
  warningFill,
} from "#lib/map/style.ts";
import { cityLevels, type Eew, type VolcanoAshMap } from "#lib/model.ts";
import { registeredPlaces } from "#lib/push.ts";
import { rtsFeatures } from "#lib/rts.ts";

import { effect, onCleanup, signal } from "../signal.ts";
import { alerter } from "../state/alerter.ts";
import { type MapCtx, now, setData, sig } from "./context.ts";

export const eewSig = (es: Eew[]) =>
  es.map((e) => [e.eventId, e.serial, e.cancelled, e.warnAreas.length]);

export function setupQuakeLayers(ctx: MapCtx): void {
  const { p } = ctx;
  let warningSig = "";
  let paintedSig = "";
  let stationSig = "";
  onCleanup(() => {
    warningSig = "";
    paintedSig = "";
    stationSig = "";
  });

  // 気象警報・注意報の色 (報が替わったときだけ塗り直す)
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const warnings = p.warnings.value;
    const next = sig(warnings.map((w) => [w.id, w.reportedAt]));
    if (next === warningSig) return;
    warningSig = next;
    const levels = cityLevels(warnings);
    ctx.paintedCities = levels;
    const ls = [...levels.values()];
    ctx.warningsPainted.value = ls.some((l) => l > 0);
    ctx.specialPainted.value = ls.includes(5);
    map.setPaintProperty(
      "warning-fill",
      "fill-color",
      warningFill(levels) as never,
    );
    // ハザードマップを重ねている間に出す、特別警報の市町村等の縁取り
    const special = specialWarningFilter(levels) as never;
    map.setFilter("warning-special-casing", special);
    map.setFilter("warning-special", special);
    // 開いている吹き出しは前の報の中身なので閉じる
    ctx.popups.warning?.remove();
  });

  // ---- 府県予報区の縁取り (一覧で選んだとき。表は選んだときに初めて読む) ----
  let officesLoading = false;
  effect(() => {
    if (!p.office.value || ctx.offices.value || officesLoading) return;
    officesLoading = true;
    fetch("/areas/offices.json")
      .then((r) => {
        // 読めなかったときは空の表を持たず、次に選んだときに読み直す
        if (!r.ok) throw new Error(`offices.json: ${r.status}`);
        return r.json() as Promise<OfficeTable>;
      })
      .then((t) => {
        ctx.offices.value = t;
      })
      .catch(() => {
        officesLoading = false;
      });
  });
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const f = officeFilter(ctx.offices.value ?? {}, p.office.value) as never;
    map.setFilter("warning-focus-casing", f);
    map.setFilter("warning-focus", f);
  });

  // 震度の色・津波の線・緊急地震速報の地域・震源の点
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const quake = p.quake.value;
    const longPeriod = p.longPeriod.value;
    const eews = p.eews.value;
    const tsunamis = p.tsunamis.value;
    const quakes = p.quakes.value;
    const foreign = p.foreign.value;
    const next = sig(
      quake?.id,
      quake?.updatedAt,
      longPeriod?.updatedAt,
      eewSig(eews),
      tsunamis.map((t) => [t.id, t.updatedAt]),
      quakes.slice(0, 50).map((q) => [q.id, q.updatedAt]),
      foreign.slice(0, 50).map((q) => [q.id, q.updatedAt]),
    );
    if (next === paintedSig) return;
    paintedSig = next;
    map.setPaintProperty(
      "quake-fill",
      "fill-color",
      intensityFill(quake?.areas ?? []) as never,
    );
    map.setPaintProperty(
      "longperiod-line",
      "line-color",
      longPeriodLine(
        longPeriod && !longPeriod.cancelled ? longPeriod.areas : [],
      ) as never,
    );
    const warn = eewFill(eews, "#d93526");
    map.setPaintProperty("eew-fill", "fill-color", warn as never);
    map.setPaintProperty("eew-line", "line-color", warn as never);
    const t = tsunamiPaint(tsunamis);
    map.setPaintProperty("tsunami", "line-color", t.color as never);
    map.setPaintProperty("tsunami", "line-width", t.width as never);
    setData(map, "hypocenters", hypocenterFeatures(quakes));
    setData(map, "foreign", foreignFeatures(foreign));
  });

  // ---- 観測点ごとの震度 (位置の表は、観測点の並ぶ地震を初めて出すときに読む。docs/map.md) ----
  const stationIdx = signal<StationIndex | null>(null);
  let stationsLoading = false;
  effect(() => {
    if (!p.quake.value?.stations.length || stationIdx.value || stationsLoading)
      return;
    stationsLoading = true;
    fetch(STATIONS_URL)
      .then((r) => {
        // 読めなかったときは表を持たず、次に地震を選んだときに読み直す
        if (!r.ok) throw new Error(`intensity-stations-v2.json: ${r.status}`);
        return r.json() as Promise<StationTable>;
      })
      .then((t) => {
        stationIdx.value = stationIndex(t);
      })
      .catch((err: unknown) => {
        console.warn(`震度観測点の位置の表を読めませんでした: ${err}`);
        stationsLoading = false;
      });
  });
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const quake = p.quake.value;
    const idx = stationIdx.value;
    const next = sig(quake?.id, quake?.updatedAt, idx !== null);
    if (next === stationSig) return;
    stationSig = next;
    const r = quake && idx ? stationFeatures(quake.stations, idx) : null;
    setData(
      map,
      "stations",
      r?.data ?? { type: "FeatureCollection", features: [] },
    );
    map.setPaintProperty(
      "quake-fill",
      "fill-opacity",
      quakeFillOpacity((r?.data.features.length ?? 0) > 0) as never,
    );
    now(ctx).onstations?.(
      quake && r ? { id: quake.id, missing: r.missing } : null,
    );
    // 開いている吹き出しは前の地震 (前の報) の中身なので閉じる
    ctx.popups.station?.remove();
  });

  // ---- 降灰予報の範囲 (docs/map.md の「降灰予報の範囲」) ----
  // 一覧で降灰予報 (定時・速報・詳細) を選んだときだけ、範囲の多角形を /api/volcano-ash から読んで描く
  // (一覧の報には持たせない)。時刻の区切りは凡例の ‹ › で人が動かす (自動では動かさない)
  effect(() => {
    const volcano = p.volcano.value;
    const v = ashDrawn(volcano) ? volcano : null;
    ctx.ashMap.value = null;
    ctx.ashNote.value = "";
    if (!v) return;
    const aborter = new AbortController();
    fetch(`${VOLCANO_ASH_URL}?id=${encodeURIComponent(v.id)}`, {
      signal: aborter.signal,
    })
      .then((r) => {
        if (!r.ok) throw new Error(String(r.status));
        return r.json() as Promise<{ ash: VolcanoAshMap | null }>;
      })
      .then(({ ash }) => {
        if (!ash || ash.windows.length === 0) {
          // 定時は火山ごとにいちばん新しい報の範囲だけを残す。前に受けた報には範囲が無いこともある
          ctx.ashNote.value =
            v.code === "VFVO53"
              ? "この報の範囲は残していません。定時の降灰予報は、火山ごとにいちばん新しい報の範囲だけを描きます。"
              : "この報には、地図に描く範囲がありません。";
          return;
        }
        ctx.ashIndex.value = ashDefaultWindow(ash.windows, Date.now());
        ctx.ashMap.value = ash;
      })
      .catch((err: unknown) => {
        if (!aborter.signal.aborted) {
          console.warn(`降灰予報の範囲を読めませんでした: ${err}`);
          ctx.ashNote.value =
            "降灰予報の範囲を読み込めませんでした。選び直すと読み直します。";
        }
      });
    return () => aborter.abort();
  });
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const ashMap = ctx.ashMap.value;
    setData(
      map,
      "ash",
      ctx.ashShown.value && ashMap
        ? ashFeatures(ashMap.windows, ctx.ashIndex.value)
        : { type: "FeatureCollection", features: [] },
    );
  });

  // 台湾の観測点 (TREM-RTS)。地震の間は 0.5 秒ごとに替わるので、この点だけを差し替える
  effect(() => {
    const map = ctx.map.value;
    if (map) setData(map, "rts", rtsFeatures(p.rtsStations.value, p.rts.value));
  });

  // 有志の観測点 (Wolfx SeisJS)。見た目が変わったときと 5 秒ごとに届く
  effect(() => {
    const map = ctx.map.value;
    if (map)
      setData(map, "seis", rtsFeatures(p.seisStations.value, p.seis.value));
  });

  // ---- 登録した地域 (通知の条件) とお出かけ先の縁取り ----
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const f = homeFilter(
      registeredPlaces(alerter.conditions).map((p) => p.code),
    ) as never;
    map.setFilter("home-casing", f);
    map.setFilter("home-line", f);
  });
}
