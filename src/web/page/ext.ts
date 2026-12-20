/**
 * ほかの組 (map・detail・dialogs) が作る部品の受け口。画面 (page) はここを通してだけ呼ぶ。
 * props の形は +page.svelte が渡していたものと同じ。値は `getters()` の props (読むたびに今の値。部品の effect が読めば追う)、
 * `bind:` していたものは `Signal` (双方向) で渡す。部品は要素を作って返し、中の effect は呼んだ所の持ち主 (root) が止める。
 *
 * TODO(親がつなぐ): 下の仮の中身を、各組の部品の import に替える。
 * - detail: `labels` (Intensity・Grade・VolcanoLevel・WarningLevel)・`tsunamiSummary`・`detail` (DetailBar と各種の詳しい内容・OutlookSection)
 * - map: `map` (QuakeMap。`data-mount="map"` の部品の mount と update)
 * - dialogs: `dialogs` (AboutDialog・KmoniDialog・PushSettings・KmoniMini)
 */
import type { Place } from "#lib/places.ts";
import type { RelayStatus } from "#lib/relay.ts";
import type { RtsFrame, RtsStation } from "#lib/rts.ts";
import type {
  Advisory,
  Eew,
  ForeignQuake,
  LongPeriod,
  ObservedIntensity,
  OfficeWarnings,
  Quake,
  SourceStatus,
  Tsunami,
  TsunamiGrade,
  Volcano,
  WarningLevel,
  WarningOutlook,
  WeatherInfo,
  WeatherWarning,
} from "#lib/model.ts";

import type { Signal } from "../signal.ts";
import type { KmoniFeed } from "../state/kmoni-feed.ts";

/** 部品 1 つ (要素を作って返す) */
export type Part<P> = (props: P) => Node;

// ---- detail の組 ----
export interface Labels {
  intensity: Part<{
    int: ObservedIntensity | undefined;
    size?: "sm" | "md" | "lg";
  }>;
  grade: Part<{ grade: TsunamiGrade; label?: string }>;
  volcanoLevel: Part<{ level: number | undefined; label: string }>;
  warningLevel: Part<{ level: WarningLevel; label?: string }>;
}

export interface Details {
  bar: Part<{ backHref: string; onmap: () => void }>;
  quake: Part<{ q: Quake; lp?: LongPeriod | null; unplaced?: string[] }>;
  tsunami: Part<{ t: Tsunami; now: number }>;
  eew: Part<{ e: Eew; active?: boolean; onkmoni: () => void }>;
  volcano: Part<{ v: Volcano }>;
  foreign: Part<{ q: ForeignQuake }>;
  advisory: Part<{ a: Advisory }>;
  warning: Part<{
    o: OfficeWarnings;
    outlooks: WarningOutlook[];
    now: number;
    home: string | null;
  }>;
  weather: Part<{ w: WeatherInfo; now: number }>;
  outlook: Part<{
    outlooks: WarningOutlook[];
    now: number;
    home?: string | null;
  }>;
}

// ---- map の組 ----
export interface MapProps {
  quake: Quake | undefined;
  longPeriod: LongPeriod | null;
  quakes: Quake[];
  tsunamis: Tsunami[];
  eews: Eew[];
  volcanoes: Volcano[];
  volcano: Volcano | null;
  foreign: ForeignQuake[];
  foreignQuake: ForeignQuake | null;
  rtsStations: RtsStation[];
  rts: RtsFrame | null;
  seisStations: RtsStation[];
  seis: RtsFrame | null;
  warnings: WeatherWarning[];
  typhoons: WeatherInfo[];
  typhoon: WeatherInfo | null;
  office: string | null;
  officeHref: (code: string) => string;
  onoffice: () => void;
  onpick: (kind: "quake" | "foreign", id: string) => void;
  aboutHref: string;
  found: { place: Place; n: number } | null;
  selected: boolean;
  relay: RelayStatus[];
  onstations: (r: { id: string; missing: string[] } | null) => void;
  corner: HTMLElement | undefined;
}
export interface MapHandle {
  update(props: MapProps): void;
  dispose(): void;
}

// ---- dialogs の組 ----
export interface Dialogs {
  about: Part<{
    open: boolean;
    onclose: () => void;
    connected: boolean;
    statuses: SourceStatus[];
    relay: RelayStatus[];
  }>;
  kmoni: Part<{ open: Signal<boolean>; feed: KmoniFeed; mini: Signal<boolean> }>;
  push: Part<{ open: Signal<boolean> }>;
  kmoniMini: Part<{
    feed: KmoniFeed;
    onopen: () => void;
    onhide?: (() => void) | undefined;
  }>;
}

export interface Ext {
  labels: Labels;
  tsunamiSummary: Part<{ tsunami: Tsunami; href?: string }>;
  detail: Details;
  map: (el: HTMLElement, props: MapProps) => MapHandle;
  dialogs: Dialogs;
}

/** 仮の中身 (まだ無い部品の所に、何も描かない空の字の節を置く) */
const none: Part<unknown> = () => document.createTextNode("");

export const ext: Ext = {
  labels: {
    intensity: none,
    grade: none,
    volcanoLevel: none,
    warningLevel: none,
  },
  tsunamiSummary: none,
  detail: {
    bar: none,
    quake: none,
    tsunami: none,
    eew: none,
    volcano: none,
    foreign: none,
    advisory: none,
    warning: none,
    weather: none,
    outlook: none,
  },
  map: () => ({ update: () => {}, dispose: () => {} }),
  dialogs: { about: none, kmoni: none, push: none, kmoniMini: none },
};
