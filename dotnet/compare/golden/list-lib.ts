// 一覧の列の値 (Views.List.cs と同じもの) を TS の format・view・model で作る (golden の view.ts と html.ts が使う)。
// Bun 版の +page.svelte の $derived (チップの数・一覧の先頭に貼るもの・カレンダー・空のとき) と同じ作り。
// 端末に覚えるもの (出す種類・住んでいる地域) と検索の言葉は既定 (全部・無し・空)
import { activeEews, EEW_SHOW_MS } from "../../../src/lib/eew.ts";
import {
  eewMaxIntLine,
  jst,
  jstClock,
  kindText,
  placeName,
  TSUNAMI_COLORS,
  WARNING_COLORS,
} from "../../../src/lib/format.ts";
import {
  type Eew,
  isPinnedAdvisory,
  isTsunamiActive,
  isTsunamiWarning,
  isUrgentAdvisory,
  type OfficeWarnings,
  type Tsunami,
  TSUNAMI_ORDER,
  tsunamiAreasSource,
  TSUNAMI_FORECAST_MS,
  type TsunamiGrade,
  tsunamiGradeLabel,
  type Volcano,
  VOLCANO_RESIDENTIAL,
  volcanoTop,
} from "../../../src/lib/model.ts";
import {
  dayKey,
  KIND_LABEL,
  KINDS,
  OFFICE_PREFIX,
  pinFirst,
  readView,
  selectHref,
  viewHref,
} from "../../../src/lib/view.ts";
import { inputs, timeline, view, type ViewCase } from "./view-lib.ts";

const WEEK = 7 * 24 * 60 * 60_000;
const DAY = 24 * 60 * 60_000;

/** labels.ts の paint */
function paint(c: { bg?: string; fg?: string } | undefined) {
  const parts = [
    c?.bg === undefined ? "" : `background: ${c.bg};`,
    c?.fg === undefined ? "" : `color: ${c.fg};`,
  ].filter(Boolean);
  return parts.length > 0 ? parts.join(" ") : undefined;
}

/** 一覧の列の材料 (+page.svelte の $derived。ListCol.svelte に渡す) */
export function listInputs(c: ViewCase) {
  const {
    r,
    params,
    now,
    client,
    allEews: eews,
    allOffices: offices,
  } = inputs(c);
  const hrefOf = (kind: Parameters<typeof selectHref>[1], id: string) =>
    selectHref(params, kind, id);
  const groups = timeline(c);
  const activeTsunamis = r.tsunamis.filter((t) => isTsunamiActive(t, now));
  const advisories = r.advisories.filter(
    (a) =>
      client.shown("info") &&
      isPinnedAdvisory(a) &&
      !a.cancelled &&
      Date.parse(a.reportedAt) > now - WEEK,
  );
  const liveEews = c.live ? activeEews(r.eews, now) : [];
  const volcanoAlerts: Volcano[] = [
    ...r.volcanoes.filter(
      (x) =>
        x.code === "VFVO56" &&
        !x.cancelled &&
        Date.parse(x.eventTime ?? x.reportedAt) > now - DAY,
    ),
    ...r.volcanoLevels.filter((x) => volcanoTop(x) >= VOLCANO_RESIDENTIAL),
  ].filter(() => client.shown("volcano"));
  const specialOffices = offices.filter((o) => o.top === 5);
  const pinnedEews = liveEews.filter((e) => !e.cancelled);
  const pinnedTsunamis = activeTsunamis.filter(isTsunamiWarning);
  const otherTsunamis = client.shown("tsunami")
    ? activeTsunamis.filter((t) => !isTsunamiWarning(t))
    : [];
  // カレンダー: 選んだものの日 (一覧の材料に無ければ Store から引いたもの。golden では一覧の材料だけ)
  const sel = readView(params).selected;
  const quakeTime = (q: { originTime?: string; updatedAt: string }) =>
    q.originTime ?? q.updatedAt;
  const office =
    sel?.kind === "weather" && sel.id.startsWith(OFFICE_PREFIX)
      ? offices.find((o) => `${OFFICE_PREFIX}${o.office.code}` === sel.id)
      : undefined;
  const pickedAt =
    sel?.kind === "quake"
      ? r.quakes.find((q) => q.id === sel.id)
        ? quakeTime(r.quakes.find((q) => q.id === sel.id)!)
        : undefined
      : sel?.kind === "tsunami"
        ? r.tsunamis.find((t) => t.id === sel.id)?.issuedAt
        : sel?.kind === "eew"
          ? eews.find((e) => e.eventId === sel.id)?.issuedAt
          : sel?.kind === "volcano"
            ? ((x) => x && (x.eventTime ?? x.reportedAt))(
                r.volcanoes.find((x) => x.id === sel.id),
              )
            : sel?.kind === "weather"
              ? sel.id.startsWith(OFFICE_PREFIX)
                ? office?.reportedAt
                : r.weatherInfos.find((x) => x.id === sel.id)?.reportedAt
              : sel?.kind === "info"
                ? r.advisories.find((a) => a.id === sel.id)?.reportedAt
                : sel?.kind === "foreign"
                  ? r.foreignQuakes.find((x) => x.id === sel.id)?.originTime
                  : undefined;
  // いま出ている緊急地震速報と津波予報が「いま」でなくなる時刻
  const untils = [
    ...liveEews.map((e) => Date.parse(e.updatedAt) + EEW_SHOW_MS),
    ...activeTsunamis
      .filter(
        (t) =>
          !t.areas.some((a) => ["major", "warning", "watch"].includes(a.grade)),
      )
      .map((t) => Date.parse(t.issuedAt) + TSUNAMI_FORECAST_MS),
  ].filter((ms) => ms > now);
  return {
    params,
    now,
    client,
    untils,
    hrefOf,
    selected: sel !== null,
    groups,
    pinnedEews,
    pinnedTsunamis,
    specialOffices,
    otherTsunamis,
    volcanoAlerts,
    advisories,
    marks: new Map(groups.map((g) => [g.day, g.rows.length] as const)),
    today: dayKey(new Date(now).toISOString()),
    pinnedDay: pickedAt === undefined ? null : dayKey(pickedAt),
    aboutHref: viewHref(params, { about: "1" }),
  };
}

/** 津波の要約 (TsunamiSummary.svelte) の値 */
export function tsunamiSummary(t: Tsunami, href: string | undefined) {
  const groups = TSUNAMI_ORDER.filter((g) => g !== "none")
    .map((g) => ({ grade: g, areas: t.areas.filter((a) => a.grade === g) }))
    .filter((x) => x.areas.length > 0);
  const top: TsunamiGrade = groups[0]?.grade ?? "none";
  const early = !t.provisional
    ? ""
    : tsunamiAreasSource(t) === "wolfx"
      ? "・Wolfx Project の速報 (気象庁の XML はまだ)"
      : "・P2P地震情報の速報 (気象庁の XML はまだ)";
  return {
    href,
    title: t.cancelled
      ? "津波の情報は取り消されました"
      : t.ended
        ? "津波の警報・注意報・予報は解除されました"
        : `${tsunamiGradeLabel(top)}${top === "major" || top === "warning" ? "。ただちに避難してください" : ""}`,
    issued: `${jst(t.issuedAt)} 発表${early}`,
    groups: groups.map((g) => ({
      key: g.grade,
      label: tsunamiGradeLabel(g.grade),
      style: paint(TSUNAMI_COLORS[g.grade]),
      names: g.areas.map((a) => a.name).join("、"),
    })),
  };
}

const eewPin = (e: Eew, href: string) => ({
  key: `eew:${e.eventId}`,
  tpl: "eew",
  href,
  title: e.kind === "warning" ? "緊急地震速報 (警報)" : "緊急地震速報 (予報)",
  issued: `${jstClock(e.issuedAt)} 発表`,
  line: [
    placeName(e.hypocenter),
    eewMaxIntLine(e),
    e.kind === "warning" ? e.warnAreas.join("、") : "",
  ]
    .filter(Boolean)
    .join("・"),
});

const specialPin = (o: OfficeWarnings, href: string) => {
  const kinds = o.kinds.filter((k) => k.level === 5);
  return {
    key: `special:${o.office.code}`,
    tpl: "special",
    href,
    title: `${o.office.name}に特別警報`,
    issued: `${jst(o.reportedAt)} 更新`,
    kinds: kinds.map((k) => ({
      key: k.code,
      label: kindText(k.name),
      style: paint(WARNING_COLORS[5]),
    })),
    line: kinds
      .flatMap((k) => k.areas.map((a) => a.name))
      .filter((n, i, all) => all.indexOf(n) === i)
      .join("、"),
  };
};

/** 画面の値のうち一覧の列の分 (Views.cs の PageView の、一覧の組が足したもの) */
export function listView(c: ViewCase) {
  const l = listInputs(c);
  const v = view(c).counts;
  const tsunami = (t: Tsunami) => ({
    key: `tsunami:${t.id}`,
    tpl: "tsunami",
    ...tsunamiSummary(t, l.hrefOf("tsunami", t.id)),
  });
  const pinned = [
    ...l.pinnedEews.map((e) => eewPin(e, l.hrefOf("eew", e.eventId))),
    ...l.pinnedTsunamis.map(tsunami),
    ...l.specialOffices.map((o) =>
      specialPin(o, l.hrefOf("weather", `${OFFICE_PREFIX}${o.office.code}`)),
    ),
    ...l.otherTsunamis.map(tsunami),
    ...l.volcanoAlerts.map((x) => ({
      key: `volcano:${x.id}`,
      tpl: "volcano",
      href: l.hrefOf("volcano", x.id),
      title:
        x.code === "VFVO56"
          ? `噴火速報 ${x.volcanoes.map((a) => a.name).join("・")}`
          : x.title,
      issued: `${jst(x.reportedAt)} 発表`,
      line: x.headline,
    })),
    ...l.advisories.map((a) => {
      const urgent = isUrgentAdvisory(a);
      return {
        key: `info:${a.id}`,
        tpl: "info",
        href: l.hrefOf("info", a.id),
        class: `notice notice-link ${urgent ? "warning" : "info"}`,
        urgent: urgent || undefined,
        calm: !urgent || undefined,
        title: a.title,
        issued: `${jst(a.reportedAt)} 発表`,
        line: a.headline,
      };
    }),
  ];
  const pin = pinFirst(
    l.pinnedEews,
    l.pinnedTsunamis,
    l.specialOffices.map((o) => o.office),
  );
  const empty = l.groups.length === 0;
  const narrowed = l.client.find.trim() !== "" || l.client.only !== null;
  const until = [view(c).expires, ...l.untils].filter(
    (x): x is number => x !== undefined,
  );
  return {
    expires: until.length > 0 ? Math.min(...until) : undefined,
    paneLabel: l.selected ? "詳しい内容" : "一覧",
    listing: l.selected ? undefined : true,
    aboutHref: l.aboutHref,
    chips: [
      {
        key: "all",
        label: "すべて",
        count: v.all ?? 0,
        pressed: String(l.client.only === null),
        testid: "filter-all",
      },
      ...KINDS.map((k) => ({
        key: k,
        label: KIND_LABEL[k],
        count: v[k] ?? 0,
        pressed: String(l.client.only === k),
        testid: `filter-${k}`,
      })),
    ],
    pinned: pinned.length > 0 ? pinned : undefined,
    dockPin: pin
      ? {
          href: l.hrefOf(pin.kind, pin.id),
          label: pin.label,
          red: pin.red || undefined,
        }
      : undefined,
    empty: empty || undefined,
    emptyTitle: !empty
      ? undefined
      : narrowed
        ? "当てはまるものはありません"
        : "まだ情報を受けていません",
    emptyNote:
      empty && !narrowed
        ? "受けると、ここに新しい順で並びます。受信に問題があるときは、ヘッダー (スマホの形は下の操作の 1 行) に注意の印が出ます。"
        : undefined,
  };
}
