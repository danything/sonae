/**
 * 地図の部品が受けるもの (+page.svelte が QuakeMap.svelte に渡していたものと同じ形)。
 * 一覧の組は `mapInput` に書く (`parts/index.ts` が地図の部品に渡し続ける)。一部だけを書いてもよい
 */
import type {
  Eew,
  ForeignQuake,
  LongPeriod,
  Quake,
  Tsunami,
  Volcano,
  WeatherInfo,
  WeatherWarning,
} from "#lib/model.ts";
import type { Place } from "#lib/places.ts";
import type { RelayStatus } from "#lib/relay.ts";
import type { RtsFrame, RtsStation } from "#lib/rts.ts";

import { signal } from "../signal.ts";

export interface MapProps {
  /**
   * 震源の丸を押したとき (一覧でその地震を選んだのと同じにする)。`kind` は国内の地震 (`quake`) か海外の地震
   * (`foreign`)。docs/map.md の「震源の丸を押したとき」
   */
  onpick?: (kind: "quake" | "foreign", id: string) => void;
  /**
   * 選んだ地震の観測点を地図に置いたとき、位置の引けなかった観測点の名前を渡す (詳しい内容に数を出す)。
   * 置いていないとき (地震を選んでいない・位置の表をまだ読んでいない) は null
   */
  onstations?: (r: { id: string; missing: string[] } | null) => void;
  /**
   * 地図の左下に置いたもの (小さな強震モニタ)。吹き出しと寄せる範囲は、これにかからないよう空ける。置いていないときは undefined
   */
  corner?: HTMLElement | undefined;
  /** いまの気象警報・注意報 (市町村等を段の色で塗る。押すと吹き出し) */
  warnings?: WeatherWarning[];
  /** 地図に描く台風 (台風ごとにいちばん新しい報。`#lib/map/typhoon.ts` の `typhoonsOnMap`) */
  typhoons?: WeatherInfo[];
  /** 一覧で選んだ台風の報 (線を太くし、予報円が収まるよう寄せる) */
  typhoon?: WeatherInfo | null;
  /** 一覧で選んだ府県予報区のコード (その市町村等を縁取り、寄せる) */
  office?: string | null;
  /** 府県予報区の警報・注意報の詳しい内容のリンク (一覧の行と同じ `?w=office-<コード>`) */
  officeHref?: (code: string) => string;
  /** 吹き出しから詳しい内容を開いたとき (スマホの形で一覧のタブへ移る) */
  onoffice?: () => void;
  quake: Quake | undefined;
  /** 地図に出している地震の長周期地震動 (無ければ枠を描かない) */
  longPeriod?: LongPeriod | null;
  quakes: Quake[];
  tsunamis: Tsunami[];
  eews: Eew[];
  /** 火山ごとのいまの噴火警報・予報 */
  volcanoes?: Volcano[];
  /** 選んだ火山の報 (寄せる) */
  volcano?: Volcano | null;
  /** 海外の地震 (点) と、選んだ海外の地震 (震央の × と寄せ先) */
  foreign?: ForeignQuake[];
  foreignQuake?: ForeignQuake | null;
  /** 台湾の観測点 (TREM-RTS) の位置と、いまの揺れ (点の色だけ。docs/design.md の 2.9) */
  rtsStations?: RtsStation[];
  rts?: RtsFrame | null;
  /** Wolfx SeisJS の観測点の位置と、いまの揺れ (台湾の観測点と同じ扱い。docs/design.md の 2.10) */
  seisStations?: RtsStation[];
  seis?: RtsFrame | null;
  /** 検索の欄で選んだ場所 (寄せて印を置く。`n` が替わるたびに寄せる) */
  found?: { place: Place; n: number } | null;
  /** 隅の出典を押したときに開く「出典と注意」の窓のリンク */
  aboutHref?: string;
  /** 中継の源ごとの、配信元との様子 (取れていない源を読んでいる層があれば、地図に注を出す。docs/design.md の 2.14) */
  relay?: RelayStatus[];
  /** 詳しい内容を開いているか (閉じたら、開く前の地図の位置へ戻す。`#lib/map/restore.ts`) */
  selected?: boolean;
}

/** 省いたものを埋めた形 (QuakeMap.svelte の $props の既定と同じ) */
export type FullProps = Required<
  Omit<
    MapProps,
    "onpick" | "onstations" | "corner" | "officeHref" | "onoffice" | "quake"
  >
> &
  Pick<
    MapProps,
    "onpick" | "onstations" | "corner" | "officeHref" | "onoffice" | "quake"
  >;

export function withDefaults(p: MapProps): FullProps {
  return {
    ...p,
    volcanoes: p.volcanoes ?? [],
    volcano: p.volcano ?? null,
    foreign: p.foreign ?? [],
    foreignQuake: p.foreignQuake ?? null,
    rtsStations: p.rtsStations ?? [],
    rts: p.rts ?? null,
    seisStations: p.seisStations ?? [],
    seis: p.seis ?? null,
    warnings: p.warnings ?? [],
    typhoons: p.typhoons ?? [],
    typhoon: p.typhoon ?? null,
    office: p.office ?? null,
    longPeriod: p.longPeriod ?? null,
    aboutHref: p.aboutHref ?? "/?about=1",
    found: p.found ?? null,
    selected: p.selected ?? false,
    relay: p.relay ?? [],
  };
}

/** 何も選んでいないときの形 (一覧の組が書くまでの間) */
export const EMPTY_PROPS: MapProps = {
  quake: undefined,
  quakes: [],
  tsunamis: [],
  eews: [],
};

/**
 * 一覧の組が書く受け口。`data-mount="map"` の部品はこれを追い続ける (`parts/index.ts`)。
 * 書くときは全部を書き直す (`mapInput.value = { ... }`)。一部だけなら `{ ...mapInput.peek(), ... }`
 */
export const mapInput = signal<MapProps>(EMPTY_PROPS);
