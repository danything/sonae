// 詳しい内容の golden の場合と材料 (html.ts が Detail.svelte に渡す)。+page.svelte の selQuake などの $derived と同じ作り。
// サーバーで描く形なので、端末に覚えるもの (住んでいる地域) は無し、いま出ている緊急地震速報 (selEewLive) は SSR と同じく偽、
// 地図が置けなかった観測点 (stationMiss) も無し。材料は Store の golden (store.json) の読み出しを、一覧と Store の引き当ての両方に使う
import { readFileSync } from "node:fs";
import { join } from "node:path";

import {
  type Advisory,
  type Eew,
  type ForeignQuake,
  liftedOffice,
  type LongPeriod,
  type Quake,
  type Tsunami,
  type Volcano,
  type WarningOutlook,
  warningsByOffice,
  type WeatherInfo,
  type WeatherWarning,
} from "../../../src/lib/model.ts";
import {
  OFFICE_PREFIX,
  readView,
  UNSELECT,
  viewHref,
} from "../../../src/lib/view.ts";

const ROOT = join(import.meta.dir, "..", "..", "..");

interface Reads {
  quakes: Quake[];
  tsunamis: Tsunami[];
  eews: Eew[];
  advisories: Advisory[];
  volcanoes: Volcano[];
  longPeriods: LongPeriod[];
  currentWarnings: WeatherWarning[];
  outlooks: WarningOutlook[];
  weatherInfos: WeatherInfo[];
  foreignQuakes: ForeignQuake[];
}
const real = JSON.parse(
  readFileSync(
    join(ROOT, "dotnet", "tests", "Sonae.Tests", "Golden", "store.json"),
    "utf8",
  ),
) as Record<string, { now: string; light: boolean; reads: Reads }>;

const copy = <T>(x: T): T => structuredClone(x);
const KEYS = [
  "quakes",
  "tsunamis",
  "eews",
  "advisories",
  "volcanoes",
  "longPeriods",
  "currentWarnings",
  "outlooks",
  "weatherInfos",
  "foreignQuakes",
] as const;
/** 詳しい内容が読むものだけを写す */
const pick = (r: Reads, keep: readonly (typeof KEYS)[number][] = KEYS): Reads =>
  Object.fromEntries(
    KEYS.map((k) => [k, keep.includes(k) ? structuredClone(r[k]) : []]),
  ) as unknown as Reads;

/**
 * fixtures の Store の golden に無い形を足した材料 (golden の detail-input に書き、.NET の試験も同じものを読む)。
 * 観測点の震度・長周期地震動・震源の補い・取消と速報・AXIS と仮定震源・解除された府県予報区・いま出ている津波・予備から受けた津波
 */
export function synthetic(): Record<string, { now: string; reads: Reads }> {
  const out: Record<string, { now: string; reads: Reads }> = {};
  const jma = real["jma-all"]!;
  {
    const r = pick(jma.reads, ["quakes", "tsunamis", "longPeriods"]);
    const lp = real["longperiod/replace-cancel"]!.reads.longPeriods[0]!;
    const [q0, q1, q2] = r.quakes;
    if (q0 && q1 && q2) {
      q0.cancelled = true;
      q0.provisional = true;
      q2.hypocenterSource = "wolfx";
      q2.stations = [
        ...q2.areas.map((a) => ({ name: `${a.name}の観測点`, int: a.int })),
        { name: "入電の無い観測点", int: "5-?" as const },
      ];
      r.longPeriods = [
        {
          ...copy(lp),
          eventId: q2.eventId,
          status: q2.status,
          cancelled: false,
          stations: lp.stations.map((x, i) =>
            i === 0 ? { ...x, sva: undefined } : x,
          ),
        },
        {
          ...copy(lp),
          eventId: q1.eventId,
          status: q1.status,
          maxLg: "0",
          serial: undefined,
          url: undefined,
          headline: "",
        },
      ];
    }
    const t = r.tsunamis.find((x) => x.observations.length > 0);
    if (t) {
      t.areasSource = "jma-bosai-eqvol";
      t.observations = [
        ...t.observations,
        ...t.observations.map((o) => ({ ...o, offshore: !o.offshore })),
      ];
    }
    out["synth/jma"] = { now: jma.now, reads: r };
  }
  {
    const s = real["eew/serial"]!;
    const r = pick(s.reads);
    for (const e of r.eews) {
      e.sources = [...e.sources, "axis"];
      e.assumed = true;
    }
    out["synth/eew"] = { now: s.now, reads: r };
  }
  {
    const s = real["weather-all"]!;
    const r = pick(s.reads, ["currentWarnings", "outlooks"]);
    for (const w of r.currentWarnings)
      if (w.office.code === "320000") w.areas = [];
    const o = r.outlooks[0];
    if (o)
      r.currentWarnings.push({
        ...copy(r.currentWarnings[0]!),
        office: o.office,
        areas: [],
      });
    out["synth/lifted"] = { now: s.now, reads: r };
  }
  {
    const s = real["tsunami/2-days"]!;
    out["synth/tsunami-now"] = {
      now: s.reads.tsunamis[0]?.issuedAt ?? s.now,
      reads: pick(s.reads),
    };
  }
  return out;
}

const store: Record<string, { now: string; light?: boolean; reads: Reads }> = {
  ...real,
  ...synthetic(),
};

/** 1 つの場合: Store の golden の名前・query (選んだもの)・いま出ている緊急地震速報として描くか */
export interface DetailCase {
  store: string;
  query: string;
  active: boolean;
}

/** 場合の名前 ("<store>|<query>"。いま出ている形は後ろに "|active") */
export const detailName = (c: DetailCase) =>
  `${c.store}|${c.query}${c.active ? "|active" : ""}`;

/** 選べるもの全部 (Store の golden (light でないもの) と足した材料の、一覧に出るもの・府県予報区・早期注意情報だけの府県予報区・解除された府県予報区) と、無い id */
export function detailCases(): DetailCase[] {
  const out: DetailCase[] = [];
  const add = (s: string, key: string, id: string, active = false) =>
    out.push({
      store: s,
      query: `?${new URLSearchParams({ [key]: id }).toString()}`,
      active,
    });
  for (const [name, c] of Object.entries(store)) {
    // 報の並びと観測点を省いた (light) ものは描けないので外す
    if (c.light) continue;
    const r = c.reads;
    for (const x of r.quakes) add(name, "q", x.id);
    for (const x of r.tsunamis) add(name, "t", x.id);
    for (const id of new Set(r.eews.map((e) => e.eventId))) {
      add(name, "e", id);
      add(name, "e", id, true);
    }
    for (const x of r.volcanoes) add(name, "v", x.id);
    for (const x of r.foreignQuakes) add(name, "f", x.id);
    for (const x of r.advisories) add(name, "i", x.id);
    const offices = new Set<string>();
    for (const w of r.currentWarnings) offices.add(w.office.code);
    for (const o of r.outlooks) offices.add(o.office.code);
    for (const code of offices) add(name, "w", `${OFFICE_PREFIX}${code}`);
    for (const x of r.weatherInfos) add(name, "w", x.id);
  }
  add("jma-all", "q", "no-such-quake");
  add("jma-all", "w", `${OFFICE_PREFIX}999999`);
  return out;
}

/** Detail.svelte に渡すもの (+page.svelte の選んだものの $derived の写し) */
export function detailProps(c: DetailCase) {
  const s = store[c.store]!;
  const r = s.reads;
  const now = Date.parse(s.now);
  const params = new URLSearchParams(c.query);
  const v = readView(params);
  const warnings = r.currentWarnings
    .filter((w) => w.areas.length > 0)
    .map((w) => ({ ...w, released: [] }));
  // 訓練・試験を出していないとき (既定): 履歴と SSE の分を重ねる。golden では両方とも Store の eews (view-lib.ts と同じ)
  const allEews = [
    ...r.eews.filter((e) => !r.eews.some((h) => h.eventId === e.eventId)),
    ...r.eews.map((h) => r.eews.find((e) => e.eventId === h.eventId) ?? h),
  ];
  const id = v.selected?.id ?? "";
  const kind = v.selected?.kind;
  // Store の引き当て (PageRoutes.Data・+page.server.ts の load) は、同じ読み出しの中から引く
  const data = {
    quake:
      kind === "quake" ? (r.quakes.find((q) => q.id === id) ?? null) : null,
    tsunami:
      kind === "tsunami" ? (r.tsunamis.find((t) => t.id === id) ?? null) : null,
    eew: kind === "eew" ? (r.eews.find((e) => e.eventId === id) ?? null) : null,
    volcano:
      kind === "volcano"
        ? (r.volcanoes.find((x) => x.id === id) ?? null)
        : null,
    foreign:
      kind === "foreign"
        ? (r.foreignQuakes.find((x) => x.id === id) ?? null)
        : null,
    advisory:
      kind === "info" ? (r.advisories.find((a) => a.id === id) ?? null) : null,
    weatherInfo:
      kind === "weather" && !id.startsWith(OFFICE_PREFIX)
        ? (r.weatherInfos.find((x) => x.id === id) ?? null)
        : null,
    liftedOffice:
      kind === "weather" && id.startsWith(OFFICE_PREFIX)
        ? liftedOffice(
            r.currentWarnings.filter(
              (w) => w.office.code === id.slice(OFFICE_PREFIX.length),
            ),
          )
        : null,
  };
  const longPeriodOf = (q: Quake | null | undefined) =>
    q?.eventId
      ? r.longPeriods.find(
          (lp) => lp.eventId === q.eventId && lp.status === q.status,
        )
      : undefined;
  const longPeriodData = (q: Quake | null) =>
    q?.eventId
      ? (r.longPeriods.find(
          (lp) => lp.eventId === q.eventId && lp.status === q.status,
        ) ?? null)
      : null;

  const selQuake =
    kind === "quake" ? (r.quakes.find((q) => q.id === id) ?? data.quake) : null;
  const selOffice =
    kind === "weather" && id.startsWith(OFFICE_PREFIX)
      ? (warningsByOffice(warnings).find(
          (o) => `${OFFICE_PREFIX}${o.office.code}` === id,
        ) ?? null)
      : null;
  const code = id.startsWith(OFFICE_PREFIX)
    ? id.slice(OFFICE_PREFIX.length)
    : "";
  const selOutlooks =
    kind === "weather" && code
      ? r.outlooks.filter((o) => o.office.code === code)
      : [];
  const selEew =
    kind === "eew" ? (allEews.find((e) => e.eventId === id) ?? data.eew) : null;
  return {
    selected: v.selected !== null,
    backHref: viewHref(params, { ...UNSELECT }),
    now,
    selQuake,
    selLongPeriod:
      longPeriodOf(selQuake) ?? (selQuake ? longPeriodData(selQuake) : null),
    selTsunami:
      kind === "tsunami"
        ? (r.tsunamis.find((t) => t.id === id) ?? data.tsunami)
        : null,
    selEew,
    selEewLive: selEew !== null && c.active,
    selVolcano:
      kind === "volcano"
        ? (r.volcanoes.find((x) => x.id === id) ?? data.volcano)
        : null,
    selForeign:
      kind === "foreign"
        ? (r.foreignQuakes.find((x) => x.id === id) ?? data.foreign)
        : null,
    selInfo:
      kind === "info"
        ? (r.advisories.find((a) => a.id === id) ?? data.advisory)
        : null,
    selOffice,
    selOutlooks,
    selLifted:
      selOffice || !code
        ? null
        : data.liftedOffice?.office.code === code
          ? data.liftedOffice
          : null,
    selWeather:
      kind === "weather" && !id.startsWith(OFFICE_PREFIX)
        ? (r.weatherInfos.find((x) => x.id === id) ?? data.weatherInfo)
        : null,
  };
}

export type DetailProps = ReturnType<typeof detailProps>;
