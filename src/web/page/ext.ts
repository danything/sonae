/**
 * ほかの組 (map・dialogs) が作る部品の受け口。画面 (page) はここを通してだけ呼ぶ。
 * props の形は +page.svelte が渡していたものと同じ。値は `getters()` の props (読むたびに今の値。部品の effect が読めば追う)、
 * `bind:` していたものは `Signal` (双方向) で渡す。部品は要素を作って返し、中の effect は呼んだ所の持ち主 (root) が止める。
 *
 * TODO(親がつなぐ): 下の仮の中身を、各組の部品の import に替える。
 * - map: `map` (QuakeMap。`data-mount="map"` の部品の mount と update)
 * - dialogs: `dialogs` (AboutDialog・KmoniDialog・PushSettings・KmoniMini)
 */
import type { Place } from "#lib/places.ts";
import type { RelayStatus } from "#lib/relay.ts";
import type { RtsFrame, RtsStation } from "#lib/rts.ts";
import type {
  Eew,
  ForeignQuake,
  LongPeriod,
  Quake,
  SourceStatus,
  Tsunami,
  Volcano,
  WeatherInfo,
  WeatherWarning,
} from "#lib/model.ts";

import type { Signal } from "../signal.ts";
import type { KmoniFeed } from "../state/kmoni-feed.ts";

/** 部品 1 つ (要素を作って返す) */
export type Part<P> = (props: P) => Node;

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
  kmoni: Part<{
    open: Signal<boolean>;
    feed: KmoniFeed;
    mini: Signal<boolean>;
  }>;
  push: Part<{ open: Signal<boolean> }>;
  kmoniMini: Part<{
    feed: KmoniFeed;
    onopen: () => void;
    onhide?: (() => void) | undefined;
  }>;
}

export interface Ext {
  map: (el: HTMLElement, props: MapProps) => MapHandle;
  dialogs: Dialogs;
}

/** 仮の中身 (まだ無い部品の所に、何も描かない空の字の節を置く) */
const none: Part<unknown> = () => document.createTextNode("");

export const ext: Ext = {
  map: () => ({ update: () => {}, dispose: () => {} }),
  dialogs: { about: none, kmoni: none, push: none, kmoniMini: none },
};
