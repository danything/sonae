/**
 * 一覧の 1 本の並び (+page.svelte の `timeline` と各種の行)。種類をまたいで時刻の新しい順に並べ、日付の見出しで束ねる。
 * 府県予報区の警報・注意報は、その府県予報区のいちばん新しい報の時刻に並ぶ (出ている間は残る)
 */
import {
  depthText,
  eewMaxIntLine,
  floodStationsText,
  FOREIGN_SOURCE_SHORT,
  jstClock,
  jstTime,
  kindText,
  magnitudeText,
  placeName,
  quakeName,
  STATUS_LABEL,
  volcanoKindText,
  weatherTitle,
} from "#lib/format.ts";
import {
  type Advisory,
  type Eew,
  type ForeignQuake,
  isExpired,
  isTsunamiActive,
  type OfficeWarnings,
  type Quake,
  type Tsunami,
  tsunamiGradeLabel,
  tsunamiTop,
  type Volcano,
  VOLCANO_LABEL,
  volcanoTop,
  type WarningLevel as Level,
  WEATHER_INFO_LABEL,
  type WeatherInfo,
} from "#lib/model.ts";
import {
  dayLabel,
  groupByDay,
  type Kind,
  newestFirst,
  OFFICE_PREFIX,
} from "#lib/view.ts";

import { type Child, h } from "../h.ts";
import { list } from "../list.ts";
import { row } from "../parts/row.ts";
import {
  computed,
  effect,
  onCleanup,
  type ReadSignal,
  root,
  signal,
  untrack,
} from "../signal.ts";
import { getters, mark, when } from "./dom.ts";
import { ext } from "./ext.ts";
import { type Page, quakeTime } from "./state.ts";

export interface RowData {
  key: string;
  href: string;
  current: boolean;
  time: string;
  title: string;
  meta: string;
  quake?: Quake;
  grade?: Tsunami["areas"][number]["grade"];
  /** 火山の警戒の段のラベル */
  volcano?: { level: number | undefined; label: string };
  /** 気象警報・注意報・洪水予報の段のラベル */
  warning?: { level: Level; label?: string };
  states: { label: string; tone: "error" | "info" | "" }[];
}

export interface DayGroup {
  day: string;
  rows: RowData[];
}

/** 行を作る関数たち (選んでいるか・リンクは今の URL から) */
export function rowsOf(p: Page) {
  const isSel = (kind: Kind, id: string) =>
    p.v.value.selected?.kind === kind && p.v.value.selected.id === id;

  function foreignRow(x: ForeignQuake): RowData {
    return {
      key: x.id,
      href: p.hrefOf("foreign", x.id),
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
    };
  }
  /** 府県予報区の警報・注意報の行。いちばん高い段のラベルと、出ている種類の名前 */
  function officeRow(o: OfficeWarnings): RowData {
    const id = `${OFFICE_PREFIX}${o.office.code}`;
    return {
      key: id,
      href: p.hrefOf("weather", id),
      current: isSel("weather", id),
      time: jstTime(o.reportedAt),
      title: `${o.office.name}の警報・注意報`,
      meta: o.kinds.map((k) => kindText(k.name)).join("・"),
      warning: { level: o.top },
      states: [],
    };
  }
  function weatherRow(x: WeatherInfo): RowData {
    const expired = isExpired(x, p.live.now);
    return {
      key: x.id,
      href: p.hrefOf("weather", x.id),
      current: isSel("weather", x.id),
      time: jstTime(x.reportedAt),
      title: weatherTitle(x),
      meta: [
        WEATHER_INFO_LABEL[x.kind],
        x.typhoon?.remark ?? "",
        x.kind === "bosai" ? x.kindName : "",
        // 洪水予報は基準観測所のいまの水位を見出しの前に (行は 1 行で切れるため)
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
        ...(expired ? [{ label: "有効期限切れ", tone: "" as const }] : []),
      ],
    };
  }
  function infoRow(a: Advisory): RowData {
    return {
      key: a.id,
      href: p.hrefOf("info", a.id),
      current: isSel("info", a.id),
      time: jstTime(a.reportedAt),
      title: a.serialName ? `${a.title} (${a.serialName})` : a.title,
      meta: a.headline,
      states: a.cancelled ? [{ label: "取消", tone: "error" }] : [],
    };
  }
  /** 噴火警報・予報と噴火速報でない火山の行の補足 (見出しの 1 行目か、噴煙) */
  function volcanoMeta(x: Volcano): string {
    const head = x.headline
      .replace(/[＜＞]/g, " ")
      .replace(/\s+/g, " ")
      .trim();
    if (head && x.code !== "VFVO52") return head;
    return [x.plume?.height, x.plume?.direction].filter(Boolean).join("・");
  }
  function volcanoRow(x: Volcano): RowData {
    const flash = x.code === "VFVO56";
    const warning = x.code === "VFVO50";
    const first = x.volcanoes[0];
    const top = volcanoTop(x);
    return {
      key: x.id,
      href: p.hrefOf("volcano", x.id),
      current: isSel("volcano", x.id),
      time: jstTime(x.eventTime ?? x.reportedAt),
      title: flash
        ? `${x.volcanoes.map((a) => a.name).join("・")} 噴火速報`
        : x.title,
      // 噴火警報・予報は前からの形 (引上げ・継続と対象の市町村)。ほかの種別は種別の名前と見出し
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
  }
  /** 一覧の行の補足。長周期地震動階級 1 以上を観測した地震だけ */
  function lgText(q: Quake): string {
    const lp = p.longPeriodOf(q);
    return lp && !lp.cancelled && lp.maxLg !== "0"
      ? `長周期地震動階級${lp.maxLg}`
      : "";
  }
  function quakeRow(q: Quake): RowData {
    return {
      key: q.id,
      href: p.hrefOf("quake", q.id),
      current: isSel("quake", q.id),
      time: jstTime(quakeTime(q)),
      title: quakeName(q),
      meta: [
        magnitudeText(q),
        `深さ ${depthText(q.hypocenter)}`,
        q.foreign ? "遠地地震" : "",
        lgText(q),
      ]
        .filter(Boolean)
        .join("・"),
      quake: q,
      states: [
        ...(q.cancelled ? [{ label: "取消", tone: "error" as const }] : []),
        ...(q.provisional ? [{ label: "速報", tone: "info" as const }] : []),
      ],
    };
  }
  function tsunamiRow(t: Tsunami): RowData {
    const top = tsunamiTop(t);
    const active = isTsunamiActive(t, p.live.now);
    return {
      key: t.id,
      href: p.hrefOf("tsunami", t.id),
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
  }
  function eewRow(e: Eew): RowData {
    return {
      key: `${e.eventId}-${e.status}`,
      href: p.hrefOf("eew", e.eventId),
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
    };
  }
  return {
    foreignRow,
    officeRow,
    weatherRow,
    infoRow,
    volcanoRow,
    quakeRow,
    tsunamiRow,
    eewRow,
  };
}

/** 一覧の並び (日ごと) */
export function createTimeline(p: Page): ReadSignal<DayGroup[]> {
  const r = rowsOf(p);
  return computed(() => {
    const items: { at: string; row: () => RowData }[] = [];
    function add<T>(
      kind: Kind,
      xs: T[],
      at: (x: T) => string | undefined,
      make: (x: T) => RowData,
    ) {
      if (!p.shownKind(kind)) return;
      // 行の鍵には種類を付ける (地震と、その地震の津波は、どちらも id が地震識別番号)
      for (const x of xs)
        items.push({
          at: at(x) ?? "",
          row: () => {
            const d = make(x);
            return { ...d, key: `${kind}:${d.key}` };
          },
        });
    }
    add("quake", p.quakes.value, quakeTime, r.quakeRow);
    add("tsunami", p.tsunamis.value, (t) => t.issuedAt, r.tsunamiRow);
    add("eew", p.eews.value, (e) => e.issuedAt, r.eewRow);
    add(
      "volcano",
      p.volcanoes.value,
      (x) => x.eventTime ?? x.reportedAt,
      r.volcanoRow,
    );
    add("weather", p.offices.value, (o) => o.reportedAt, r.officeRow);
    add(
      "weather",
      p.only.value === "weather"
        ? p.weathers.value
        : p.weathers.value.filter((x) => !p.farNote(x)),
      (x) => x.reportedAt,
      r.weatherRow,
    );
    add("foreign", p.foreigns.value, (x) => x.originTime, r.foreignRow);
    add("info", p.infos.value, (a) => a.reportedAt, r.infoRow);
    return groupByDay(
      newestFirst(items, (x) => x.at),
      (x) => x.at,
    ).map((g) => ({ day: g.day, rows: g.items.map((x) => x.row()) }));
  });
}

/** 行の左のラベル (震度・津波の区分・火山や気象の段) */
function lead(el: HTMLElement, r: () => RowData): void {
  when(
    el,
    () => {
      const d = r();
      return d.quake
        ? "q"
        : d.grade
          ? `g|${d.grade}`
          : d.volcano
            ? `v|${d.volcano.level}|${d.volcano.label}`
            : d.warning
              ? `w|${d.warning.level}|${d.warning.label ?? ""}`
              : "";
    },
    () => {
      const d = untrack(r);
      if (d.quake)
        return ext.labels.intensity(getters({ int: () => r().quake?.maxInt }));
      if (d.grade) {
        const grade = d.grade;
        return ext.labels.grade(getters({ grade: () => grade }));
      }
      if (d.volcano) {
        const { level, label } = d.volcano;
        return ext.labels.volcanoLevel(
          getters({ level: () => level, label: () => label }),
        );
      }
      if (d.warning) {
        const { level, label } = d.warning;
        return ext.labels.warningLevel(
          getters({ level: () => level, label: () => label }),
        );
      }
      return null;
    },
  );
}

/** 1 行 (`<li>` と Row) */
export function rowItem(r: ReadSignal<RowData>): HTMLLIElement {
  const d = () => r.value;
  const tags = (el: HTMLElement) =>
    list(
      el,
      () => d().states,
      (s) => s.label,
      (s) =>
        h(
          "span",
          { class: () => (s.value.tone ? `tag ${s.value.tone}` : "tag") },
          () => s.value.label,
        ),
    );
  return h(
    "li",
    null,
    row(
      getters({
        href: () => d().href,
        current: () => d().current,
        time: () => d().time,
        title: () => d().title,
        meta: () => d().meta,
        lead: () => (el: HTMLElement) => lead(el, d),
        // 状態のバッジは、あるときだけ渡す (空の入れ物が行の間隔を広げないよう)
        tags: () => (d().states.length > 0 ? tags : undefined),
      }),
    ),
  );
}

interface Group {
  nodes: [HTMLHeadingElement, HTMLOListElement];
  rows: { value: RowData[] };
  dispose: () => void;
}

/**
 * 日ごとの見出しと行の並び (`{#each timeline as g (g.day)}` の `<h2>` と `<ol>`)。`anchor` の前に描き、
 * 空のときは `empty()` を描く (`{:else}`)
 */
export function renderTimeline(
  parent: Node,
  groups: ReadSignal<DayGroup[]>,
  empty: () => Child,
  anchor: Node | null = null,
): void {
  const end = mark();
  parent.insertBefore(end, anchor);
  let shown = new Map<string, Group>();
  const drop = (g: Group) => {
    g.dispose();
    for (const n of g.nodes) n.parentNode?.removeChild(n);
  };
  effect(() => {
    const next = groups.value;
    untrack(() => {
      const kept = new Map<string, Group>();
      for (const g of next) {
        let e = shown.get(g.day);
        if (e) e.rows.value = g.rows;
        else
          e = root((dispose): Group => {
            const rows = signal(g.rows);
            const h2 = h(
              "h2",
              { class: "day-head", id: `day-${g.day}` },
              h("span", { class: "day-head-chip" }, dayLabel(g.day)),
            );
            const ol = h("ol", { class: "item-list" });
            list(
              ol,
              () => rows.value,
              (x) => x.key,
              (x) => rowItem(x),
            );
            return { nodes: [h2, ol], rows, dispose };
          });
        kept.set(g.day, e);
      }
      for (const [day, e] of shown) if (!kept.has(day)) drop(e);
      const host = end.parentNode;
      if (host) {
        let after: Node = end;
        const order = [...kept.values()];
        for (let i = order.length - 1; i >= 0; i--) {
          const [h2, ol] = (order[i] as Group).nodes;
          if (ol.parentNode !== host || ol.nextSibling !== after)
            host.insertBefore(ol, after);
          if (h2.nextSibling !== ol) host.insertBefore(h2, ol);
          after = h2;
        }
      }
      shown = kept;
    });
  });
  when(
    parent,
    () => groups.value.length === 0,
    (on) => (on ? empty() : null),
    end,
  );
  onCleanup(() => {
    for (const e of shown.values()) drop(e);
    shown.clear();
    end.parentNode?.removeChild(end);
  });
}
