import { describe, expect, test } from "bun:test";

import { listenNotices } from "#lib/listen.ts";
import type {
  SonaeEvent,
  Volcano,
  WarningArea,
  WeatherInfo,
  WeatherWarning,
} from "#lib/model.ts";
import { noticeOf } from "#lib/notify.ts";
import { DEFAULT_PREFS, type Home } from "#lib/push.ts";
import {
  isFixed,
  OPENINGS,
  readoutCandidates,
  readoutOfAll,
} from "#lib/readout.ts";

import { eew, NOW, quake, tsunami, warningEvent } from "./events.ts";

const DAY = 24 * 60 * 60_000;
const NONE = { volcanoes: [], weatherInfos: [] };

const home = (code: string, name: string): Home => ({
  code,
  name,
  office: "130000",
  ichiji: "130010",
  quake: null,
});

const area = (code: string, name: string, kind: string, level: number) =>
  ({ code, name, kinds: [{ code: "x", name: kind, level }] }) as WarningArea;

const warning = (code: string, areas: WarningArea[]) =>
  warningEvent({
    id: `130000-${code}`,
    code,
    office: { code: "130000", name: "東京都" },
    status: "normal",
    infoType: "発表",
    reportedAt: "2026-11-14T09:00:00+09:00",
    title: "",
    headline: "",
    areas,
    released: [],
    updatedAt: "2026-11-14T00:00:00Z",
  } as WeatherWarning);

function read(
  events: SonaeEvent[],
  o: {
    reports?: Parameters<typeof listenNotices>[1];
    home?: Home;
    here?: Home;
    now?: number;
  } = {},
): string[] {
  const parts = readoutOfAll(
    listenNotices(
      events,
      o.reports ?? NONE,
      { ...DEFAULT_PREFS, weather: "nearby", home: o.home ?? null },
      o.here ?? null,
      o.now ?? NOW,
    ),
  );
  // どの文も、サーバーが合成してよいとする文 (受けた・開いた事象の原稿) に入っている
  const all = [
    ...events,
    ...(o.reports?.volcanoes ?? []).map((data): SonaeEvent => ({
      seq: 0,
      type: "volcano",
      data,
    })),
    ...(o.reports?.weatherInfos ?? []).map((data): SonaeEvent => ({
      seq: 0,
      type: "weather",
      data,
    })),
  ];
  const allowed = new Set(
    all.flatMap((e) => {
      const n = noticeOf(e, Number.NEGATIVE_INFINITY);
      return n ? readoutCandidates(n) : [];
    }),
  );
  for (const p of parts) expect(allowed.has(p) || isFixed(p)).toBe(true);
  return parts;
}

describe("「読み上げを聞く」で読むもの", () => {
  test("地震は古くても読む。取り消されたものと、原稿の無い種類は読まない", () => {
    expect(read([quake()], { now: NOW + 30 * DAY })[1]).toBe(
      "9時5分ごろ、千葉県北西部を震源とする地震がありました。",
    );
    expect(read([quake({ cancelled: true })])).toEqual([]);
    expect(read([quake({ foreign: true })])).toEqual([]);
    expect(read([])).toEqual([]);
  });

  test("緊急地震速報は出ている間だけ (後から聞いて、いま出ていると取り違えない)", () => {
    expect(read([eew()])[0]).toBe(OPENINGS.eewForecast);
    expect(read([eew()], { now: NOW + 3 * 60_000 })).toEqual([]);
    expect(read([eew({ cancelled: true })])).toEqual([]);
    expect(read([eew({ status: "training" })])).toEqual([]);
  });

  test("津波は出ている間だけ。解除されたら読まない", () => {
    expect(read([tsunami()], { now: NOW + DAY })[0]).toBe(
      OPENINGS.tsunamiWatch,
    );
    expect(read([tsunami({ ended: true })])).toEqual([]);
  });

  test("警報・注意報は住んでいる地域と現在地を、種別をまたいで重い順に読む", () => {
    const events = [
      warning("VPWW55", [area("1310100", "千代田区", "大雨注意報", 2)]),
      warning("VPWW56", [
        area("1310100", "千代田区", "暴風警報", 3),
        area("1310200", "中央区", "暴風警報", 3),
      ]),
    ];
    expect(
      read(events, {
        home: home("1310100", "東京都千代田区"),
        here: home("1310200", "東京都中央区"),
      }),
    ).toEqual([
      OPENINGS.weatherWarning,
      "千代田区には、暴風警報が出ています。",
      OPENINGS.weatherAdvisory,
      "千代田区には、大雨注意報が出ています。",
      "現在地の情報です。",
      "中央区には、暴風警報が出ています。",
    ]);
  });

  test("住んでいる地域が当たらない府県予報区は、危険警報からを読む。それも無ければ読む文が無い", () => {
    const at = (level: number, name: string) =>
      warning("VPWW55", [area("1310100", "千代田区", name, level)]);
    expect(read([at(4, "土砂災害危険警報")])[0]).toBe(OPENINGS.weatherDanger);
    expect(read([at(3, "大雨警報")])).toEqual([]);
  });

  test("続報が別の id で来ていたら新しいほうを読む。有効期限の過ぎた竜巻注意情報は読まない", () => {
    const info = (id: string, reportedAt: string, over = {}) =>
      ({
        id,
        kind: "tornado",
        code: "VPHW50",
        series: "130000",
        status: "normal",
        infoType: "発表",
        reportedAt,
        validUntil: "2026-11-14T10:00:00+09:00",
        title: "東京都竜巻注意情報",
        headline: `${id}です。`,
        areas: [{ code: "130010", name: "東京地方" }],
        cancelled: false,
        updatedAt: reportedAt,
        ...over,
      }) as WeatherInfo;
    const first = info("一報", "2026-11-14T08:50:00+09:00");
    const second = info("二報", "2026-11-14T09:05:00+09:00");
    const e: SonaeEvent = { seq: 0, type: "weather", data: first };
    const reports = { volcanoes: [], weatherInfos: [second, first] };
    // 住んでいる地域が対象でなくても読む
    expect(read([e], { reports })).toContain("二報です。");
    expect(read([e], { reports })).not.toContain("一報です。");
    expect(read([e], { reports, now: NOW + DAY })).toEqual([]);
    const gone = { ...second, cancelled: true };
    expect(
      read([e], { reports: { volcanoes: [], weatherInfos: [gone, first] } }),
    ).toEqual([]);
  });

  test("火山は、同じ火山の噴火警報・予報の新しいほうを読む", () => {
    const volcano = (id: string, reportedAt: string, code = "VFVO50") =>
      ({
        id,
        eventId: id,
        code,
        status: "normal",
        title: "噴火警報 (火口周辺)",
        reportedAt,
        headline: `${id}です。`,
        volcanoes: [{ code: "506", name: "桜島", level: 3 }],
        cancelled: false,
        updatedAt: reportedAt,
      }) as unknown as Volcano;
    const old = volcano("前", "2026-10-01T09:00:00+09:00");
    const reports = {
      volcanoes: [
        volcano("解説", "2026-11-14T09:00:00+09:00", "VFVO51"),
        volcano("後", "2026-11-01T09:00:00+09:00"),
        old,
      ],
      weatherInfos: [],
    };
    const parts = read([{ seq: 0, type: "volcano", data: old }], { reports });
    expect(parts[0]).toBe(OPENINGS.volcano);
    expect(parts.at(-1)).toBe("後です。");
  });
});
