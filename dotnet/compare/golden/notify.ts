// 通知の判定 (src/lib/notify.ts・server/notify.ts・server/webhook.ts の本文) の golden。
// 入力のイベントは Store の golden (store.json) が返したイベントの列と、tests/events.ts の作り物。
// .NET の試験 (NotifyGoldenTests.cs) が同じイベントを C# の Notify・SentLog・Webhooks に通して比べる
import { readFileSync } from "node:fs";
import { join } from "node:path";

import type { SonaeEvent } from "../../../src/lib/model.ts";
import {
  decide,
  matches,
  type Notice,
  noticeOf,
  noticesFor,
  payloadOf,
} from "../../../src/lib/notify.ts";
import {
  DEFAULT_PREFS,
  type Home,
  normalizePrefs,
  type PushPrefs,
} from "../../../src/lib/push.ts";
import { openDb } from "../../../src/lib/server/db.ts";
import {
  digestOf,
  type Job,
  planSends,
  sentLog,
  topicOf,
} from "../../../src/lib/server/notify.ts";
import { bodyOf, eventOf } from "../../../src/lib/server/webhook.ts";
import { eew, quake, tsunami, warningEvent } from "../../../tests/events.ts";
import {
  homeAt,
  toSpecialRain,
  weatherWarning,
} from "../../../tests/helpers.ts";
import { writeGolden } from "./write.ts";

const ROOT = join(import.meta.dir, "..", "..", "..");
const store = JSON.parse(
  readFileSync(
    join(ROOT, "dotnet", "tests", "Sonae.Tests", "Golden", "store.json"),
    "utf8",
  ),
) as Record<string, { events: SonaeEvent[][]; light: boolean }>;

const ORIGIN = "https://sonae.example";
const URLS = {
  discord: "https://discord.com/api/webhooks/1/abc",
  slack: "https://hooks.slack.com/services/T/B/x",
  other: "http://homeassistant.local:8123/api/webhook/x",
};

/** 通知から event を外す (イベントは入力にある) */
const plain = (n: Notice) => {
  const { event: _e, ...rest } = n;
  return rest;
};

/** イベントから、当たる所を住んでいる地域にした作り物 (どの種類でも「住んでいる地域」の道を通す) */
function homeOf(e: SonaeEvent): Home {
  const home: Home = {
    code: "0000000",
    name: "テスト市",
    quake: null,
    office: null,
    ichiji: null,
  };
  switch (e.type) {
    case "eew": {
      const name = e.data.warnAreas[0] ?? e.data.areas?.[0];
      return name ? { ...home, quake: { code: "000", name } } : home;
    }
    case "quake": {
      const a = e.data.areas[0];
      return a
        ? { ...home, quake: { code: a.code ?? "000", name: a.name } }
        : home;
    }
    case "tsunami":
      return {
        ...home,
        tsunami: e.data.areas
          .slice(-1)
          .map((a) => ({ code: a.code ?? "000", name: a.name })),
      };
    case "volcano": {
      const c = e.data.cityCodes?.[0] ?? e.data.ash?.[0]?.cityCodes[0];
      return c ? { ...home, code: c } : home;
    }
    case "warning": {
      const a = e.data.areas[0] ?? e.data.released[0];
      return a
        ? { ...home, code: a.code, name: a.name, office: e.data.office.code }
        : home;
    }
    case "weather": {
      const a = e.data.areas[0];
      return a ? { ...home, ichiji: a.code } : home;
    }
    default:
      return home;
  }
}

function prefsFor(e: SonaeEvent): Record<string, PushPrefs> {
  const home = homeOf(e);
  const all = (s: "everywhere" | "nearby" | "off") => ({
    home,
    eew: s,
    quake: s,
    tsunami: s,
    volcano: s,
    weather: s,
  });
  const { tsunami: _t, ...oldHome } = home;
  return {
    default: DEFAULT_PREFS,
    everywhere: all("everywhere"),
    nearby: all("nearby"),
    off: all("off"),
    strict: { ...all("everywhere"), quakeMin: "5-", home: oldHome },
    nearbyNoHome: { ...all("nearby"), home: null },
  };
}

/** 1 つのイベントの出力。now は通知の時刻の 1 分後と、1 日後 (古すぎて送らない) */
function outputs(e: SonaeEvent) {
  const n0 = noticeOf(e, 0);
  const at =
    n0 && Number.isFinite(n0.at) ? n0.at : Date.parse("2026-11-14T00:00:00Z");
  const now = at + 60_000;
  const n = noticeOf(e, now);
  const prefs = prefsFor(e);
  const per: Record<string, unknown> = {};
  if (n) {
    for (const [name, p] of Object.entries(prefs)) {
      per[name] = noticesFor(n, p).map((m) => {
        const digest = digestOf(m);
        return {
          notice: plain(m),
          matches: matches(m, p),
          digest,
          topic: topicOf(m.tag),
          first: decide(m, p, undefined, digest),
          lower: decide(m, p, { level: m.level - 1, digest: "x" }, digest),
          same: decide(m, p, { level: m.level, digest }, digest),
          payload: payloadOf(m, true),
          event: eventOf(m, p),
          bodies: Object.fromEntries(
            Object.entries(URLS).map(([k, url]) => [
              k,
              bodyOf(url, payloadOf(m, false), ORIGIN, now, eventOf(m, p)),
            ]),
          ),
        };
      });
    }
  }
  return {
    now,
    prefs,
    notice: n ? plain(n) : null,
    stale: noticeOf(e, now + 24 * 60 * 60_000) !== null,
    per,
  };
}

const cases: Record<string, unknown> = {};

// Store の golden のイベント (場面・入力の番号・その中の番号で指す)
for (const [name, c] of Object.entries(store)) {
  // light の場面は地震の報の並びを外してあるので使わない
  if (c.light) continue;
  c.events.forEach((list, step) =>
    list.forEach((e, i) => {
      if (
        e.type === "foreign" ||
        e.type === "outlook" ||
        e.type === "longperiod"
      )
        return;
      cases[`store:${name}:${step}:${i}`] = {
        ref: { name, step, i },
        ...outputs(e),
      };
    }),
  );
}

// tests/events.ts の作り物と、気象の作り物 (tests/weather-notify.test.ts)
const RAIN = "15_17_01_251222_VPWW55.xml";
const made: Record<string, SonaeEvent> = {
  quake: quake(),
  "quake-no-hypo": quake({
    hypocenter: undefined,
    magnitude: undefined,
    originTime: undefined,
    maxInt: "5+",
  }),
  "quake-cancel": quake({ cancelled: true }),
  "quake-p2p-area": quake({
    areas: [{ name: "東京都２３区", int: "3" }],
    maxInt: "3",
  }),
  eew: eew(),
  "eew-warning": eew({
    kind: "warning",
    warnAreas: ["茨城県南部", "千葉県北西部", "東京都２３区"],
    maxInt: "5-",
    maxIntOver: true,
  }),
  "eew-areas": eew({
    areas: ["茨城県南部"],
    assumed: true,
    magnitude: undefined,
  }),
  "eew-cancel": eew({ cancelled: true, updatedAt: "2026-11-14T00:09:50Z" }),
  tsunami: tsunami(),
  "tsunami-major": tsunami({
    areas: [
      { name: "岩手県", grade: "major", kindName: "大津波警報" },
      { name: "宮城県", grade: "warning", kindName: "津波警報" },
      { name: "福島県", grade: "watch", kindName: "津波注意報" },
    ],
  }),
  "tsunami-ended": tsunami({ ended: true }),
  rain: warningEvent(weatherWarning(RAIN, "VPWW55")),
  "rain-special": warningEvent(weatherWarning(RAIN, "VPWW55", toSpecialRain)),
};
for (const [name, e] of Object.entries(made))
  cases[`made:${name}`] = { event: e, ...outputs(e) };

// 外から来た条件の読み直し (tests/push.test.ts の「通知の条件」)
const raw: unknown[] = [
  undefined,
  null,
  [],
  {
    eew: "loud",
    quakeMinInt: "8",
    home: { code: "x", name: "a" },
    tsunami: "nearby",
    weather: "loud",
  },
  {
    home: {
      code: "1221700",
      name: "千葉県柏市",
      quake: { code: "341", name: "千葉県北西部" },
      office: "120000",
      ichiji: "120010",
      lat: 35.8,
      tsunami: [
        { code: "312", name: "東京湾内湾" },
        {},
        { code: "31", name: "x" },
      ],
    },
  },
  { home: { code: "1221700", name: "千葉県柏市", tsunami: [] } },
  { area: { code: "341", name: "千葉県北西部" } },
  {
    eew: "warning",
    quakeMinInt: "4",
    areaMinInt: "3",
    tsunami: "watch",
    volcano: "warning",
    weather: "warning",
  },
  {
    eew: "all",
    quakeMinInt: "5+",
    tsunami: "major",
    volcano: "all",
    weather: "all",
  },
  { eew: "off", tsunami: "off", volcano: "off", weather: "off" },
  { quakeMinInt: "off", areaMinInt: "4" },
  { quakeMinInt: "off", areaMinInt: "3" },
  { quake: "nearby", quakeMin: "3" },
  { quake: "nearby", quakeMin: "4" },
  { quake: "off", quakeMin: "6-" },
  { quakeMin: "8" },
  { quake: "off", quakeMinInt: "3" },
  { advisory: false, weatherSpecial: false, quake: "toString" },
  { home: { code: "1310100", name: "あ".repeat(41) } },
];
cases.normalize = raw.map((input) => ({
  input: input === undefined ? "undefined" : input,
  output: normalizePrefs(input),
}));

// 続けて来た報を、条件の違う送り先に planSends で決めていく (Web Push の push_log と、置き換えられない Webhook の webhook_log)
const homes = {
  matsue: homeAt("3220100"),
  tokyo: homeAt("1310100"),
};
const targets: { key: string; prefs: PushPrefs }[] = [
  { key: "a", prefs: DEFAULT_PREFS },
  {
    key: "b",
    prefs: { ...DEFAULT_PREFS, home: homes.matsue, weather: "everywhere" },
  },
  {
    key: "c",
    prefs: {
      home: homes.tokyo,
      eew: "nearby",
      quake: "nearby",
      tsunami: "nearby",
      volcano: "nearby",
      weather: "nearby",
    },
  },
  {
    key: "d",
    prefs: {
      home: homes.matsue,
      eew: "off",
      quake: "off",
      tsunami: "off",
      volcano: "off",
      weather: "off",
    },
  },
];
function sequence(events: SonaeEvent[]) {
  const db = openDb(":memory:");
  for (const t of targets) {
    db.run(
      "INSERT INTO push_subscriptions (endpoint, subject, p256dh, auth, prefs, label, created_at, updated_at) VALUES (?, 's', '', '', '{}', '', 0, 0)",
      [t.key],
    );
    db.run(
      "INSERT INTO webhooks (subject, url, prefs, created_at, updated_at) VALUES ('s', ?, '{}', 0, 0)",
      [t.key],
    );
  }
  const push = sentLog(db, "push_log");
  const hook = sentLog(db, "webhook_log");
  const ids = Object.fromEntries(targets.map((t, i) => [t.key, i + 1]));
  const steps = events.map((e) => {
    const n0 = noticeOf(e, 0);
    const now = (n0 && Number.isFinite(n0.at) ? n0.at : 0) + 60_000;
    const n = noticeOf(e, now);
    if (!n) return { now, push: [], hook: [] };
    const job = (key: string | number) => (j: Job<unknown>) => ({
      key,
      tag: j.notice.tag,
      renotify: j.renotify,
      prev: j.prev ?? null,
      quota: j.quota ?? null,
    });
    return {
      now,
      push: planSends(db, push, n, targets, (t) => t.key, now).map((j) =>
        job(j.target.key)(j),
      ),
      hook: planSends(
        db,
        hook,
        n,
        targets,
        (t) => ids[t.key] ?? 0,
        now,
        false,
      ).map((j) => job(ids[j.target.key] ?? 0)(j)),
    };
  });
  return {
    steps,
    pushLog: db
      .query(
        "SELECT endpoint, tag, level, digest, sent_at FROM push_log ORDER BY endpoint, tag",
      )
      .all(),
    hookLog: db
      .query(
        "SELECT webhook_id, tag, level, digest, sent_at FROM webhook_log ORDER BY webhook_id, tag",
      )
      .all(),
  };
}
cases.sequence = {
  homes,
  targets,
  runs: Object.fromEntries(
    Object.entries(store)
      .filter(
        ([, c]) =>
          !c.light &&
          c.events
            .flat()
            .some(
              (e) => !["foreign", "outlook", "longperiod"].includes(e.type),
            ),
      )
      .map(([name, c]) => [name, sequence(c.events.flat())]),
  ),
  made: sequence(Object.values(made)),
};

writeGolden("notify", cases);
