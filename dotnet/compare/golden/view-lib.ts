// 画面の値 (view) を TS の format・view・model で作る (golden の view.ts と html.ts が使う)。
// 一覧の行は Bun 版の +page.svelte の rows (timeline の foreignRow など) と同じ作り。端末に覚えるもの (出す種類・住んでいる地域) と
// 検索の言葉は既定 (全部・無し・空)。材料は Store の golden (store.json) の読み出し
import { readFileSync } from "node:fs";
import { join } from "node:path";

import {
  depthText,
  eewMaxIntLine,
  floodStationsText,
  FOREIGN_SOURCE_SHORT,
  INTENSITY_COLORS,
  jstClock,
  jstTime,
  kindText,
  magnitudeText,
  placeName,
  quakeName,
  STATUS_LABEL,
  TSUNAMI_COLORS,
  VOLCANO_COLORS,
  volcanoKindText,
  WARNING_COLORS,
  weatherTitle,
} from "../../../src/lib/format.ts";
import {
  type Advisory,
  collapseNotes,
  type Eew,
  type ForeignQuake,
  intensityLabel,
  isExpired,
  isFarNote,
  isTsunamiActive,
  type LongPeriod,
  type OfficeWarnings,
  type Quake,
  type Tsunami,
  tsunamiGradeLabel,
  tsunamiTop,
  type Volcano,
  VOLCANO_LABEL,
  volcanoTop,
  type WarningLevel,
  warningLevelLabel,
  warningsByOffice,
  WEATHER_INFO_LABEL,
  type WeatherInfo,
  type WeatherWarning,
} from "../../../src/lib/model.ts";
import {
  dayLabel,
  groupByDay,
  type Kind,
  KINDS,
  matches,
  newestFirst,
  OFFICE_PREFIX,
  readOnly,
  readView,
  selectHref,
} from "../../../src/lib/view.ts";
import type { RelayStatus } from "../../../src/lib/relay.ts";
import type { SourceStatus } from "../../../src/lib/model.ts";
import {
  headerView,
  SAMPLE_RELAY,
  SAMPLE_STATUSES,
} from "./view-header-lib.ts";

const ROOT = join(import.meta.dir, "..", "..", "..");

/** Store の golden の読み出し (store.json の reads) */
interface Reads {
  quakes: Quake[];
  tsunamis: Tsunami[];
  eews: Eew[];
  advisories: Advisory[];
  volcanoes: Volcano[];
  volcanoLevels: Volcano[];
  longPeriods: LongPeriod[];
  currentWarnings: WeatherWarning[];
  weatherInfos: WeatherInfo[];
  foreignQuakes: ForeignQuake[];
}
const store = JSON.parse(
  readFileSync(
    join(ROOT, "dotnet", "tests", "Sonae.Tests", "Golden", "store.json"),
    "utf8",
  ),
) as Record<string, { now: string; light: boolean; reads: Reads }>;

/** 1 つの場合: Store の golden の名前・query・時刻 (無ければその golden の now) */
export interface ViewCase {
  store: string;
  query: string;
  now: string;
  /** 受信の状態 (Store の golden に無いので場合で渡す。無ければ受信を始めていない) */
  statuses?: SourceStatus[];
  relay?: RelayStatus[];
  /** 画面が開いた後 (`view=1`) の値か。いま出ている緊急地震速報は、そのときだけ一覧の先頭に貼る (Bun 版は browser のときだけ) */
  live?: boolean;
  /** 最初の警報の各市町村等の最初の種類を特別警報 (レベル 5) にした写しで作る (Store の golden に特別警報が無いため) */
  special?: boolean;
}

/** 場合の一覧 (Store の golden のうち報の並びと観測点を省いていない (light でない) ものを、選択なしで。いくつかは選んだ・ほかの query 付きで) */
export function viewCases(): Record<string, ViewCase> {
  const out: Record<string, ViewCase> = {};
  for (const [name, c] of Object.entries(store))
    if (!c.light) out[name] = { store: name, query: "", now: c.now };
  const firstQuake = store["jma-all"]?.reads.quakes[0]?.id;
  if (firstQuake)
    out["jma-all?q"] = {
      store: "jma-all",
      query: `?q=${encodeURIComponent(firstQuake)}&about=1&k=quake`,
      now: "2026-11-13T00:00:00.000Z",
    };
  const office = warningsByOffice(
    store["weather-all"]?.reads.currentWarnings ?? [],
  )[0]?.office.code;
  if (office)
    out["weather-all?w"] = {
      store: "weather-all",
      query: `?w=${OFFICE_PREFIX}${office}`,
      now: "2026-11-13T00:00:00.000Z",
    };
  // 端末に覚えるもの (TS が view=1 に足す only・find・home): 検索の言葉と種類で絞る・当てはまるものが無い・住んでいる地域
  out["jma-all~find"] = {
    store: "jma-all",
    query: `?find=${encodeURIComponent("東京 都")}&only=quake`,
    now: "2026-11-13T00:00:00.000Z",
  };
  out["jma-all~none"] = {
    store: "jma-all",
    query: "?find=zzzz",
    now: "2026-11-13T00:00:00.000Z",
  };
  if (office)
    out["weather-all~home"] = {
      store: "weather-all",
      query: `?home=,${office},`,
      now: "2026-11-13T00:00:00.000Z",
    };
  out["weather-all~only"] = {
    store: "weather-all",
    query: "?only=weather",
    now: "2026-11-13T00:00:00.000Z",
  };
  // 津波と竜巻注意情報の「いま」が変わる時刻
  out["tsunami/2-days@issued"] = {
    store: "tsunami/2-days",
    query: "",
    now: store["tsunami/2-days"]?.reads.tsunamis[0]?.issuedAt ?? "",
  };
  // 受信の状態 (情報源と中継) がある場合
  out["jma-all@status"] = {
    store: "jma-all",
    query: "",
    now: "2026-11-13T00:00:00.000Z",
    statuses: SAMPLE_STATUSES,
    relay: SAMPLE_RELAY,
  };
  // 一覧の先頭に貼るもの: いま出ている緊急地震速報 (画面が開いた後だけ)・お知らせ (1 週間)・特別警報
  out["eew/serial@live"] = {
    store: "eew/serial",
    query: "",
    now: store["eew/serial"]?.reads.eews[0]?.updatedAt ?? "",
    live: true,
  };
  out["advisory/kinds@reported"] = {
    store: "advisory/kinds",
    query: "",
    now: store["advisory/kinds"]?.reads.advisories[0]?.reportedAt ?? "",
  };
  out["weather-all@special"] = {
    store: "weather-all",
    query: "",
    now: "2026-11-13T00:00:00.000Z",
    special: true,
  };
  return out;
}

export interface RowData {
  key: string;
  href: string;
  current: boolean;
  time: string;
  title: string;
  meta: string;
  quake?: Quake;
  grade?: Tsunami["areas"][number]["grade"];
  volcano?: { level: number | undefined; label: string };
  warning?: { level: WarningLevel; label?: string };
  states: { label: string; tone: "error" | "info" | "" }[];
}

/**
 * 端末に覚えるもの (出す種類・検索の言葉・住んでいる地域)。画面の URL には入れず、TS が /api/page?view=1 に only・find・home
 * (「市町村等,府県予報区,一次細分区域」) で足す (Views.cs の ClientPrefs)
 */
export function clientOf(params: URLSearchParams) {
  const only = readOnly(params.get("only"));
  const find = params.get("find") ?? "";
  const raw = params.get("home");
  const part = (i: number) => raw?.split(",")[i] || null;
  const home =
    raw === null
      ? null
      : { code: part(0) ?? "", office: part(1), ichiji: part(2) };
  for (const k of ["only", "find", "home"]) params.delete(k);
  return { only, find, home, shown: (k: Kind) => only === null || only === k };
}

/** 場合の材料 (+page.svelte の $derived と同じ。検索の言葉・出す種類・住んでいる地域は query の only・find・home) */
export function inputs(c: ViewCase) {
  const r = store[c.store]!.reads;
  const params = new URLSearchParams(c.query);
  const client = clientOf(params);
  const q = client.find;
  const now = Date.parse(c.now);
  const warnings = r.currentWarnings
    .filter((w) => w.areas.length > 0)
    .map((w, i) =>
      c.special && i === 0
        ? {
            ...w,
            released: [],
            areas: w.areas.map((a) => ({
              ...a,
              kinds: a.kinds.map((k, j) => (j === 0 ? { ...k, level: 5 } : k)),
            })),
          }
        : { ...w, released: [] },
    );
  // 訓練・試験を出していないとき (既定): 履歴と SSE の分を重ねる。golden では両方とも Store の eews
  const history = r.eews;
  const eews = [
    ...r.eews.filter((e) => !history.some((h) => h.eventId === e.eventId)),
    ...history.map((h) => r.eews.find((e) => e.eventId === h.eventId) ?? h),
  ];
  const allOffices = warningsByOffice(warnings);
  return {
    r,
    params,
    now,
    client,
    allEews: eews,
    eews: eews.filter((e) => matches(q, e.hypocenter?.name, ...e.warnAreas)),
    quakes: r.quakes.filter((x) =>
      matches(q, x.hypocenter?.name, ...x.areas.map((a) => a.name)),
    ),
    tsunamis: r.tsunamis.filter((t) =>
      matches(q, t.headline, ...t.areas.map((a) => a.name)),
    ),
    volcanoes: r.volcanoes.filter((x) =>
      matches(
        q,
        x.title,
        x.headline,
        ...x.volcanoes.map((a) => a.name),
        ...x.cities,
      ),
    ),
    foreigns: r.foreignQuakes.filter((x) =>
      matches(q, x.place, ...x.reports.map((p) => p.place)),
    ),
    infos: r.advisories.filter((a) =>
      matches(q, a.title, a.headline, a.serialName, a.text),
    ),
    allOffices,
    offices: allOffices.filter((o) =>
      matches(
        q,
        o.office.name,
        ...o.kinds.map((k) => k.name),
        ...o.kinds.flatMap((k) => k.areas.map((a) => a.name)),
      ),
    ),
    weathers: collapseNotes(r.weatherInfos).filter((x) =>
      matches(
        q,
        x.title,
        x.headline,
        x.kindName,
        ...x.areas.map((a) => a.name),
        ...(x.stations ?? []).map((st) => st.name),
      ),
    ),
    farNote: (x: WeatherInfo) => isFarNote(x, client.home),
  };
}

/** 行 (timeline の rowsOf と createTimeline の写し) */
export function timeline(c: ViewCase): { day: string; rows: RowData[] }[] {
  const {
    r,
    params,
    now,
    client,
    eews,
    quakes,
    tsunamis,
    volcanoes,
    foreigns,
    infos,
    offices,
    weathers,
    farNote,
  } = inputs(c);
  const sel = readView(params).selected;
  const isSel = (kind: Kind, id: string) => sel?.kind === kind && sel.id === id;
  const hrefOf = (kind: Kind, id: string) => selectHref(params, kind, id);
  const quakeTime = (q: Quake) => q.originTime ?? q.updatedAt;
  const longPeriodOf = (q: Quake) =>
    q.eventId
      ? r.longPeriods.find(
          (lp) => lp.eventId === q.eventId && lp.status === q.status,
        )
      : undefined;

  const foreignRow = (x: ForeignQuake): RowData => ({
    key: x.id,
    href: hrefOf("foreign", x.id),
    current: isSel("foreign", x.id),
    time: jstTime(x.originTime),
    title: x.place || "場所は不明",
    meta: [
      "海外の地震",
      x.magnitude === undefined ? "" : `M${x.magnitude.toFixed(1)}`,
      x.depthKm === undefined ? "" : `深さ 約 ${Math.round(x.depthKm)} km`,
      x.reports.map((r) => FOREIGN_SOURCE_SHORT[r.source]).join("・"),
    ]
      .filter(Boolean)
      .join("・"),
    states: [],
  });
  const officeRow = (o: OfficeWarnings): RowData => {
    const id = `${OFFICE_PREFIX}${o.office.code}`;
    return {
      key: id,
      href: hrefOf("weather", id),
      current: isSel("weather", id),
      time: jstTime(o.reportedAt),
      title: `${o.office.name}の警報・注意報`,
      meta: o.kinds.map((k) => kindText(k.name)).join("・"),
      warning: { level: o.top },
      states: [],
    };
  };
  const weatherRow = (x: WeatherInfo): RowData => ({
    key: x.id,
    href: hrefOf("weather", x.id),
    current: isSel("weather", x.id),
    time: jstTime(x.reportedAt),
    title: weatherTitle(x),
    meta: [
      WEATHER_INFO_LABEL[x.kind],
      x.typhoon?.remark ?? "",
      x.kind === "bosai" ? x.kindName : "",
      floodStationsText(x),
      x.headline.replace(/\s+/g, " ").trim(),
    ]
      .filter(Boolean)
      .join("・"),
    warning:
      x.level !== undefined && x.level > 0
        ? { level: x.level, label: kindText(x.kindName ?? "") || undefined }
        : undefined,
    states: [
      ...(x.cancelled ? [{ label: "取消", tone: "error" as const }] : []),
      ...(isExpired(x, now)
        ? [{ label: "有効期限切れ", tone: "" as const }]
        : []),
    ],
  });
  const infoRow = (a: Advisory): RowData => ({
    key: a.id,
    href: hrefOf("info", a.id),
    current: isSel("info", a.id),
    time: jstTime(a.reportedAt),
    title: a.serialName ? `${a.title} (${a.serialName})` : a.title,
    meta: a.headline,
    states: a.cancelled ? [{ label: "取消", tone: "error" }] : [],
  });
  const volcanoMeta = (x: Volcano): string => {
    const head = x.headline
      .replace(/[＜＞]/g, " ")
      .replace(/\s+/g, " ")
      .trim();
    if (head && x.code !== "VFVO52") return head;
    return [x.plume?.height, x.plume?.direction].filter(Boolean).join("・");
  };
  const volcanoRow = (x: Volcano): RowData => {
    const flash = x.code === "VFVO56";
    const warning = x.code === "VFVO50";
    const first = x.volcanoes[0];
    const top = volcanoTop(x);
    return {
      key: x.id,
      href: hrefOf("volcano", x.id),
      current: isSel("volcano", x.id),
      time: jstTime(x.eventTime ?? x.reportedAt),
      title: flash
        ? `${x.volcanoes.map((a) => a.name).join("・")} 噴火速報`
        : x.title,
      meta: flash
        ? x.headline.replace(/[＜＞]/g, " ").trim()
        : warning
          ? [first?.condition, x.cities.slice(0, 4).join("、")]
              .filter(Boolean)
              .join("・")
          : [VOLCANO_LABEL[x.code], volcanoMeta(x)].filter(Boolean).join("・"),
      volcano: flash
        ? { level: 5, label: "噴火速報" }
        : warning || top > 0
          ? {
              level: top || undefined,
              label: first ? volcanoKindText(first.kind) : "火山",
            }
          : undefined,
      states: x.cancelled ? [{ label: "取消", tone: "error" }] : [],
    };
  };
  const quakeRow = (q: Quake): RowData => {
    const lp = longPeriodOf(q);
    return {
      key: q.id,
      href: hrefOf("quake", q.id),
      current: isSel("quake", q.id),
      time: jstTime(quakeTime(q)),
      title: quakeName(q),
      meta: [
        magnitudeText(q),
        `深さ ${depthText(q.hypocenter)}`,
        q.foreign ? "遠地地震" : "",
        lp && !lp.cancelled && lp.maxLg !== "0"
          ? `長周期地震動階級${lp.maxLg}`
          : "",
      ]
        .filter(Boolean)
        .join("・"),
      quake: q,
      states: [
        ...(q.cancelled ? [{ label: "取消", tone: "error" as const }] : []),
        ...(q.provisional ? [{ label: "速報", tone: "info" as const }] : []),
      ],
    };
  };
  const tsunamiRow = (t: Tsunami): RowData => {
    const top = tsunamiTop(t);
    const active = isTsunamiActive(t, now);
    return {
      key: t.id,
      href: hrefOf("tsunami", t.id),
      current: isSel("tsunami", t.id),
      time: jstTime(t.issuedAt),
      title: t.cancelled
        ? "津波の情報 (取消)"
        : t.ended
          ? "津波の警報・注意報・予報の解除"
          : active
            ? tsunamiGradeLabel(top)
            : "終わった津波予報",
      meta: t.areas
        .filter((a) => a.grade !== "none")
        .map((a) => a.name)
        .join("、"),
      grade: active ? top : undefined,
      states: t.provisional ? [{ label: "速報", tone: "info" }] : [],
    };
  };
  const eewRow = (e: Eew): RowData => ({
    key: `${e.eventId}-${e.status}`,
    href: hrefOf("eew", e.eventId),
    current: isSel("eew", e.eventId),
    time: jstClock(e.issuedAt),
    title: placeName(e.hypocenter),
    meta: [
      e.kind === "warning" ? "緊急地震速報 (警報)" : "緊急地震速報 (予報)",
      `第 ${e.serial} 報${e.final ? " (最終報)" : ""}`,
      e.magnitude !== undefined ? magnitudeText(e) : "",
      eewMaxIntLine(e),
      e.warnAreas.length > 0 ? e.warnAreas.join("、") : "",
    ]
      .filter(Boolean)
      .join("・"),
    states: [
      ...(e.cancelled ? [{ label: "取消", tone: "error" as const }] : []),
      ...(e.status !== "normal"
        ? [{ label: STATUS_LABEL[e.status], tone: "" as const }]
        : []),
    ],
  });

  const items: { at: string; row: () => RowData }[] = [];
  function add<T>(
    kind: Kind,
    xs: T[],
    at: (x: T) => string | undefined,
    make: (x: T) => RowData,
  ) {
    if (!client.shown(kind)) return;
    for (const x of xs)
      items.push({
        at: at(x) ?? "",
        row: () => {
          const d = make(x);
          return { ...d, key: `${kind}:${d.key}` };
        },
      });
  }
  add("quake", quakes, quakeTime, quakeRow);
  add("tsunami", tsunamis, (t) => t.issuedAt, tsunamiRow);
  add("eew", eews, (e) => e.issuedAt, eewRow);
  add("volcano", volcanoes, (x) => x.eventTime ?? x.reportedAt, volcanoRow);
  add("weather", offices, (o) => o.reportedAt, officeRow);
  add(
    "weather",
    client.only === "weather" ? weathers : weathers.filter((x) => !farNote(x)),
    (x) => x.reportedAt,
    weatherRow,
  );
  add("foreign", foreigns, (x) => x.originTime, foreignRow);
  add("info", infos, (a) => a.reportedAt, infoRow);
  return groupByDay(
    newestFirst(items, (x) => x.at),
    (x) => x.at,
  ).map((g) => ({ day: g.day, rows: g.items.map((x) => x.row()) }));
}

/** labels.ts の paint (Svelte の style:background・style:color が書く字) */
function paint(c: { bg?: string; fg?: string } | undefined) {
  const parts = [
    c?.bg === undefined ? "" : `background: ${c.bg};`,
    c?.fg === undefined ? "" : `color: ${c.fg};`,
  ].filter(Boolean);
  return parts.length > 0 ? parts.join(" ") : undefined;
}

/** 行の値 (Views.cs の RowView)。左のラベルは Row.svelte の lead と同じ選び方 */
export function rowView(d: RowData): Record<string, unknown> {
  const v: Record<string, unknown> = {
    key: d.key,
    href: d.href,
    current: d.current ? "true" : undefined,
    time: d.time,
    title: d.title,
    meta: d.meta,
  };
  if (d.quake) {
    const i = d.quake.maxInt;
    const c = i ? INTENSITY_COLORS[i] : undefined;
    if (i && c) {
      v.int = intensityLabel(i);
      v.intTitle = `震度${intensityLabel(i)}`;
      v.intStyle = paint(c);
    } else v.intNone = true;
  } else if (d.grade) {
    v.level = tsunamiGradeLabel(d.grade);
    v.levelStyle = paint(TSUNAMI_COLORS[d.grade]);
  } else if (d.volcano) {
    const c = d.volcano.level ? VOLCANO_COLORS[d.volcano.level] : undefined;
    v.level = d.volcano.label;
    v.levelStyle = paint({
      bg: c?.bg ?? "rgb(200 200 203)",
      fg: c?.fg ?? "#000",
    });
  } else if (d.warning) {
    v.level = d.warning.label ?? warningLevelLabel(d.warning.level);
    v.levelStyle = paint(WARNING_COLORS[d.warning.level]);
  }
  if (d.states.length > 0)
    v.tags = d.states.map((s) => ({
      key: s.label,
      label: s.label,
      class: s.tone ? `tag ${s.tone}` : "tag",
    }));
  return v;
}

/** 画面の値 (Views.cs の PageView) */
export function view(c: ViewCase) {
  const {
    now,
    eews,
    quakes,
    tsunamis,
    volcanoes,
    foreigns,
    infos,
    offices,
    weathers,
    farNote,
  } = inputs(c);
  const timelineItems = timeline(c).flatMap((g) => [
    {
      key: `day:${g.day}`,
      tpl: "day",
      id: `day-${g.day}`,
      label: dayLabel(g.day),
    },
    { key: `rows:${g.day}`, rows: g.rows.map(rowView) },
  ]);
  const counts: Record<string, number> = {
    quake: quakes.length,
    tsunami: tsunamis.length,
    eew: eews.length,
    volcano: volcanoes.length,
    weather: offices.length + weathers.length,
    foreign: foreigns.length,
    info: infos.length,
  };
  counts.all =
    KINDS.reduce((n, k) => n + (counts[k] ?? 0), 0) -
    weathers.filter(farNote).length;
  // 気象の報の「有効期限切れ」が替わる時刻 (過ぎたら TS が読み直す)
  const until = weathers
    .map((x) => (x.validUntil ? Date.parse(x.validUntil) : NaN))
    .filter((ms) => ms > now);
  return {
    timeline: timelineItems,
    counts,
    expires: until.length > 0 ? Math.min(...until) : undefined,
    ...headerView(inputs(c), c.statuses ?? [], c.relay ?? []),
  };
}
