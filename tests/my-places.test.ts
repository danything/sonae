/** 登録した地域が 2 つ以上のときの通知と、期限の付いたお出かけ先 (docs/design.md の 2.4) */
import { describe, expect, test } from "bun:test";

import { loadQuota, planAlerts, planEntry, quotaJson } from "#lib/alert.ts";
import { listenNotices } from "#lib/listen.ts";
import type { SonaeEvent } from "#lib/model.ts";
import { type Notice, noticeOf, type Sent } from "#lib/notify.ts";
import {
  type Away,
  awayUntil,
  DEFAULT_PREFS,
  type Home,
  normalizePrefs,
  readAway,
  registeredPlaces,
  withAway,
} from "#lib/push.ts";
import { readoutCandidates, readoutOf } from "#lib/readout.ts";
import { decide, differences, type Shared } from "#lib/sync.ts";

interface Case {
  prefs: unknown;
  away?: Home;
  steps: { now: number; event: SonaeEvent; out: unknown[] }[];
  tags: string[];
}
// サーバー (PlacesTests.cs) と同じ表。振る舞いを変えるときは両方を通す
const cases = (await Bun.file(
  new URL("./Sonae.Tests/Golden/places.json", import.meta.url),
).json()) as Record<string, Case>;

const prefsOf = (c: Case) =>
  withAway(
    normalizePrefs(c.prefs),
    c.away ? { place: c.away, until: 1 } : null,
  );

describe("画面の知らせは golden と同じ", () => {
  for (const [name, c] of Object.entries(cases))
    test(name, () => {
      const sent = new Map<string, Sent>();
      const prefs = prefsOf(c);
      for (const s of c.steps) {
        const plans = planAlerts(s.event, s.now, prefs, sent, null);
        expect(
          plans.map(({ notice: n, renotify }) => ({
            tag: n.tag,
            title: n.title,
            body: n.body,
            renotify,
          })),
        ).toEqual(s.out as never);
        // 読む文は、どれもサーバーが合成しておく文
        const all = readoutCandidates(noticeOf(s.event, s.now) as Notice);
        for (const p of plans)
          if (p.renotify)
            for (const text of readoutOf(p.notice)) expect(all).toContain(text);
      }
      expect([...sent.keys()].toSorted()).toEqual(c.tags);
    });
});

const [first] = Object.values(cases) as [Case];
const [warned] = first.steps as [Case["steps"][number]];
const prefs = prefsOf(first);

test("読み上げは鳴らす地域を続けて読み、同じ文は 1 度だけ", () => {
  const [plan] = planAlerts(warned.event, warned.now, prefs, new Map(), null);
  const texts = readoutOf(plan?.notice as Notice);
  expect(texts.filter((t) => t.includes("前橋市"))).toHaveLength(1);
  expect(texts.filter((t) => t.includes("高崎市"))).toHaveLength(1);
  expect(new Set(texts).size).toBe(texts.length);
});

test("「読み上げを聞く」も、登録した地域を全部読む", () => {
  const ns = listenNotices(
    [warned.event],
    { volcanoes: [], weatherInfos: [] },
    prefs,
    registeredPlaces(prefs)[1] as Home,
    warned.now,
  );
  expect(ns.map((n) => n.area?.name)).toEqual(["高崎市", "前橋市"]);
});

test("現在地が登録した地域にあれば、現在地の通知は重ねない", () => {
  const here = registeredPlaces(prefs)[1] as Home;
  const sent = new Map<string, Sent>();
  expect(planAlerts(warned.event, warned.now, prefs, sent, here)).toHaveLength(
    1,
  );
  expect([...sent.keys()].some((t) => t.includes("here"))).toBe(false);
  expect(planEntry([warned.event], prefs, new Map(), here, warned.now)).toEqual(
    [],
  );
});

test("注意報を数えた控えは、地域ごとに覚えて読み戻す", () => {
  const sent = new Map<string, Sent>([
    ["quota:advisory", { level: 0, digest: "2026-11-14" }],
    ["quota:advisory:3920100", { level: 0, digest: "2026-11-14" }],
    ["warning:3920100:VPWW55", { level: 2, digest: "x" }],
  ]);
  const back = new Map<string, Sent>();
  loadQuota(quotaJson(sent), back);
  expect([...back.keys()]).toEqual([
    "quota:advisory",
    "quota:advisory:3920100",
  ]);
});

test("ほかの地域は 4 つまで。重なり・読めないもの・住んでいる地域は外し、名前は 12 字まで", () => {
  const home = prefs.home as Home;
  const at = (i: number): Home => ({
    ...home,
    code: `132010${i}`,
    name: `町${i}`,
  });
  const p = normalizePrefs({
    ...DEFAULT_PREFS,
    home,
    places: [
      home,
      at(1),
      at(1),
      { code: "x" },
      null,
      at(2),
      at(3),
      at(4),
      at(5),
    ],
  });
  expect(p.places?.map((x) => x.name)).toEqual(["町1", "町2", "町3", "町4"]);
  const long = normalizePrefs({
    places: [{ ...at(1), label: "  あいうえおかきくけこさしすせそ " }],
  });
  expect(long.places?.[0]?.label).toBe("あいうえおかきくけこさし");
  // 前の設定はそのまま (places を持たない)
  expect("places" in normalizePrefs({ ...DEFAULT_PREFS, home })).toBe(false);
});

describe("お出かけ先", () => {
  const place = registeredPlaces(prefs)[2] as Home;
  const jst = (s: string) => Date.parse(`${s}+09:00`);

  test("次の朝 5 時まで。3 時間も無ければ、その次の朝", () => {
    const next = jst("2026-12-23T05:00");
    expect(awayUntil(jst("2026-12-22T09:00"))).toBe(next);
    expect(awayUntil(jst("2026-12-23T02:00"))).toBe(next);
    expect(awayUntil(jst("2026-12-23T02:01"))).toBe(jst("2026-12-24T05:00"));
  });

  test("期限が過ぎたもの・長すぎるもの・読めないものは無しにする", () => {
    const now = jst("2026-12-22T09:00");
    const away: Away = {
      place: { ...place, tsunami: [] },
      until: awayUntil(now),
    };
    const raw = JSON.stringify(away);
    expect(readAway(raw, now)?.place.code).toBe(place.code);
    expect(readAway(raw, away.until)).toBeNull();
    expect(
      readAway(JSON.stringify({ ...away, until: away.until + 1 }), now),
    ).toBeNull();
    expect(readAway("{", now)).toBeNull();
    expect(readAway(null, now)).toBeNull();
  });

  test("登録した地域と同じなら足さない", () => {
    expect(withAway(prefs, { place, until: 1 })).toBe(prefs);
  });
});

describe("端末どうしでそろえる", () => {
  const home = prefs.home as Home;
  const [work, parents] = prefs.places as [Home, Home];
  const shared = (places: Home[], h: Home | null = home): Shared => ({
    prefs: normalizePrefs({ ...DEFAULT_PREFS, home: h, places }),
    only: null,
  });
  const run = (a: Shared, b: Shared) =>
    decide(a, { ...b, rev: 1 }, null, "me", 1000);

  test("片方だけにあれば、それを使う", () => {
    const mine = run(shared([work]), shared([]));
    if (mine.kind !== "synced") throw new Error(mine.kind);
    expect(mine.settings).toEqual(shared([work]));
    expect(mine.memory.at).toEqual({ places: 1000 });
    const theirs = run(shared([]), shared([work]));
    if (theirs.kind !== "synced") throw new Error(theirs.kind);
    expect(theirs.settings).toEqual(shared([work]));
  });

  test("違えば選んでもらい、違いに名前を出す", () => {
    const [a, b] = [shared([work]), shared([parents])];
    expect(run(a, b).kind).toBe("ask");
    expect(differences(a, b)).toEqual([
      ["ほかの地域", "職場 (群馬県高崎市)", "実家 (高知県高知市)"],
    ]);
  });
});
