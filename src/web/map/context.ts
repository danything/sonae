/**
 * 地図の部品のいまの姿 (QuakeMap.svelte の `$state` と `$derived`)。層・印・吹き出し・凡例の各ファイルは、これを受けて
 * effect を足す。作るのは `quake-map.ts` の `mount` (1 つの地図に 1 つ)
 */
import type { Map as MapLibreMap, Marker, Popup } from "maplibre-gl";

import type { ColorDepth, HazardId, OfficeTable } from "#lib/map/style.ts";
import { readColorDepth, readHazard } from "#lib/map/style.ts";
import { readSnowHours, type SnowFallHours } from "#lib/map/snow.ts";
import { ViewKeeper } from "#lib/map/restore.ts";
import { readPref } from "#lib/prefs.ts";
import type { RelaySourceId } from "#lib/relay.ts";
import type { VolcanoAshMap, WeatherInfo } from "#lib/model.ts";

import {
  computed,
  type ReadSignal,
  type Signal,
  signal,
  untrack,
} from "../signal.ts";
import { type FullProps, type MapProps, withDefaults } from "./props.ts";

/** 受けたものを 1 つずつ追う signal (替わったものを読む所だけが走り直す) */
export type PropSignals = {
  [K in keyof FullProps]-?: ReadSignal<FullProps[K]>;
};

/** 吹き出しの名前 (1 つだけ出す) */
export type PopupName =
  | "shelter"
  | "warning"
  | "station"
  | "marine"
  | "camera"
  | "livecam"
  | "typhoon"
  | "road";

export interface MapCtx {
  input: Signal<MapProps>;
  p: PropSignals;
  /** 地図 (読み終えて `load` が来てから入る) */
  map: Signal<MapLibreMap | undefined>;
  Marker: typeof Marker | undefined;
  Popup: typeof Popup | undefined;
  /** 地図を描く箱・隅の出典・右下の操作 (吹き出しの置き場を決める) */
  container: HTMLDivElement | undefined;
  creditEl: HTMLElement | undefined;
  controlsEl: HTMLElement | undefined;
  /** 開いている吹き出し */
  popups: Partial<Record<PopupName, Popup>>;
  /** 見ている範囲 [西, 南, 東, 北] とズーム (動き終わったときに写す) */
  view: Signal<[number, number, number, number] | null>;
  zoom: Signal<number>;
  /** 見ている範囲が GRUS 画像の範囲にかかるか */
  grus: Signal<boolean>;
  /** 重ねる図・気象庁の図の色の濃さ・降雪量の時間 (端末に覚える) */
  hazard: Signal<HazardId>;
  colorDepth: Signal<ColorDepth>;
  snowHours: Signal<SnowFallHours>;
  /** 画面が見えているか */
  pageVisible: Signal<boolean>;
  /** 自動で替えない端末か (ソフトウェアで描いている・動きを減らす設定) */
  loopStill: Signal<boolean>;
  /** 地図のメニューを開いているか */
  placeMenu: Signal<boolean>;
  /** 地図の箱の高さ (px) */
  boxHeight: Signal<number>;
  /** 詳しい内容を開く前の地図の位置 */
  keeper: ViewKeeper;

  // ---- 地震・警報の層 (layers-quake.ts が書く) ----
  /** 塗っている市町村等 (指の形にするか決める) */
  paintedCities: ReadonlyMap<string, unknown>;
  warningsPainted: Signal<boolean>;
  specialPainted: Signal<boolean>;
  offices: Signal<OfficeTable | null>;
  /** 火山の位置の表と、震度の地域の位置・名前 → コード */
  volcanoPoints: Signal<Record<string, [number, number, string?]>>;
  points: Record<string, [number, number]>;
  codeByName: Map<string, string>;
  typhoonById: Map<string, WeatherInfo>;
  ashMap: Signal<VolcanoAshMap | null>;
  ashIndex: Signal<number>;
  ashNote: Signal<string>;
  ashShown: ReadSignal<boolean>;

  // ---- 重ねる図 (layers-weather.ts が書く) ----
  /** 地震を選んでいるか・地震か降灰予報の範囲を見ているか */
  quakeShown: ReadSignal<boolean>;
  focusShown: ReadSignal<boolean>;
  /** 警報・注意報の塗りを隠しているか */
  warningsHidden: ReadSignal<boolean>;
  /** 通れた道 (目安) の線を出しているか */
  roadSpeedShown: Signal<boolean>;
  /** いま見えている層が読んでいる中継の源 */
  relayUsed: Signal<ReadonlySet<RelaySourceId>>;
}

/** 中身が変わったときだけ描き直すための印 */
export const sig = (...parts: unknown[]) => JSON.stringify(parts);

/** GeoJSON の source の中身を差し替える */
export function setData(m: MapLibreMap, id: string, data: unknown): void {
  const src = m.getSource(id);
  if (src && "setData" in src)
    (src as { setData(d: unknown): void }).setData(data);
}

/** タイルの source の URL を差し替える */
export function setTiles(m: MapLibreMap, id: string, url: string): void {
  const src = m.getSource(id);
  if (src && "setTiles" in src)
    (src as { setTiles(t: string[]): void }).setTiles([url]);
}

export function createCtx(props: MapProps): MapCtx {
  const input = signal(props);
  const full = computed(() => withDefaults(input.value));
  const p = new Proxy({} as PropSignals, {
    get(cache, name: string) {
      const c = cache as unknown as Record<string, ReadSignal<unknown>>;
      c[name] ??= computed(
        () => (full.value as unknown as Record<string, unknown>)[name],
      );
      return c[name];
    },
  });
  const ashMap = signal<VolcanoAshMap | null>(null);
  const ctx: MapCtx = {
    input,
    p,
    map: signal(undefined),
    Marker: undefined,
    Popup: undefined,
    container: undefined,
    creditEl: undefined,
    controlsEl: undefined,
    popups: {},
    view: signal(null),
    zoom: signal(0),
    grus: signal(false),
    hazard: signal(readHazard(readPref("map.hazard"))),
    colorDepth: signal(readColorDepth(readPref("map.colorDepth"))),
    snowHours: signal(readSnowHours(readPref("map.snowHours"))),
    pageVisible: signal(true),
    loopStill: signal(false),
    placeMenu: signal(false),
    boxHeight: signal(0),
    keeper: new ViewKeeper(),
    paintedCities: new Map(),
    warningsPainted: signal(false),
    specialPainted: signal(false),
    offices: signal(null),
    volcanoPoints: signal({}),
    points: {},
    codeByName: new Map(),
    typhoonById: new Map(),
    ashMap,
    ashIndex: signal(0),
    ashNote: signal(""),
    ashShown: computed(() => {
      const v = p.volcano.value;
      const a = ashMap.value;
      return a !== null && v !== null && a.id === v.id;
    }),
    quakeShown: computed(() => p.quake.value !== undefined),
    // 下の 2 つは layers-weather.ts が差し替える (重ねる図の状態を読むため)
    focusShown: computed(() => false),
    warningsHidden: computed(() => false),
    roadSpeedShown: signal(false),
    relayUsed: signal(new Set()),
  };
  ctx.focusShown = computed(() => ctx.quakeShown.value || ctx.ashShown.value);
  return ctx;
}

/** 吹き出しを全部閉じる (1 つだけ出す) */
export function closePopups(ctx: MapCtx): void {
  for (const p of Object.values(ctx.popups)) p?.remove();
}

/** いまの受けたもの (依存にしない。押したときの呼び出しなど) */
export const now = (ctx: MapCtx) =>
  untrack(() => withDefaults(ctx.input.value));
