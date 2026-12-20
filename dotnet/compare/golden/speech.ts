// 読み上げの原稿 (src/lib/readout.ts の readoutOf・readoutCandidates) の golden。
// 入力は通知の golden (notify.json) のイベントと送り先の条件 (Store の golden のイベントと tests/events.ts の作り物) と、
// tests/readout.test.ts の作り物。.NET の試験 (SpeechGoldenTests.cs) が同じ通知を C# の Readout に通して比べる
import { readFileSync } from "node:fs";
import { join } from "node:path";

import type { Advisory, SonaeEvent, Volcano } from "../../../src/lib/model.ts";
import { type Notice, noticeOf, noticesFor } from "../../../src/lib/notify.ts";
import type { PushPrefs } from "../../../src/lib/push.ts";
import {
  clean,
  FIXED_TEXTS,
  listOf,
  readoutCandidates,
  readoutOf,
  sentences,
} from "../../../src/lib/readout.ts";
import { NOW, eew, quake, tsunami } from "../../../tests/events.ts";
import { writeGolden } from "./write.ts";

const ROOT = join(import.meta.dir, "..", "..", "..");
const read = (group: string) =>
  JSON.parse(
    readFileSync(
      join(ROOT, "dotnet", "tests", "Sonae.Tests", "Golden", `${group}.json`),
      "utf8",
    ),
  ) as Record<string, unknown>;
const store = read("store") as Record<string, { events: SonaeEvent[][] }>;
const notify = read("notify") as Record<
  string,
  {
    ref?: { name: string; step: number; i: number };
    event?: SonaeEvent;
    now: number;
    prefs: Record<string, PushPrefs>;
  }
>;

/** 1 つの通知の原稿。気象の通知は、現在地の通知 (here) にしたものも */
function scripts(n: Notice) {
  const weather = n.event.type === "warning" || n.event.type === "weather";
  return {
    readout: readoutOf(n),
    candidates: readoutCandidates(n),
    ...(weather ? { here: readoutOf({ ...n, here: true }) } : {}),
  };
}

function outputs(e: SonaeEvent, now: number, prefs: Record<string, PushPrefs>) {
  const n = noticeOf(e, now);
  return {
    notice: n ? scripts(n) : null,
    per: n
      ? Object.fromEntries(
          Object.entries(prefs).map(([name, p]) => [
            name,
            noticesFor(n, p).map(scripts),
          ]),
        )
      : {},
  };
}

const cases: Record<string, unknown> = {};

for (const [name, c] of Object.entries(notify)) {
  if (!name.includes(":")) continue;
  const e = c.ref ? store[c.ref.name]?.events[c.ref.step]?.[c.ref.i] : c.event;
  if (!e) throw new Error(`イベントがありません: ${name}`);
  cases[name] = outputs(e, c.now, c.prefs);
}

// tests/readout.test.ts の作り物
const advisory: Advisory = {
  id: "a1",
  code: "VYSE50",
  eventId: "x",
  title: "南海トラフ地震臨時情報",
  serialName: "巨大地震注意",
  status: "normal",
  infoType: "発表",
  reportedAt: "2026-11-14T00:05:00Z",
  headline:
    "南海トラフ地震の想定震源域では、大規模地震の発生可能性が平常時と比べて相対的に高まっていると考えられます。",
  text: "",
  cancelled: false,
  updatedAt: "2026-11-14T00:05:00Z",
};
const eruption: Volcano = {
  id: "VFVO56-1",
  code: "VFVO56",
  eventId: "20261114090000_306",
  status: "normal",
  infoType: "発表",
  reportedAt: "2026-11-14T00:05:00Z",
  eventTime: "2026-11-14T00:04:00Z",
  title: "噴火速報",
  headline: "＜浅間山で噴火が発生＞",
  volcanoes: [{ code: "306", name: "浅間山", kind: "噴火" }],
  cities: [],
  cancelled: false,
  updatedAt: "2026-11-14T00:05:00Z",
};
const watch = Array.from({ length: 12 }, (_, i) => ({
  name: `地域${i + 1}`,
  grade: "watch" as const,
  kindName: "津波注意報",
}));
const made: Record<string, SonaeEvent> = {
  "eew-warning": eew({
    kind: "warning",
    hypocenter: { name: "日向灘" },
    magnitude: 7.1,
    warnAreas: ["宮崎県南部平野部", "鹿児島県大隅"],
    maxInt: "6-",
  }),
  "eew-forecast": eew({ maxInt: "4" }),
  "eew-assumed": eew({ assumed: true, magnitude: undefined }),
  "eew-many": eew({
    kind: "warning",
    warnAreas: Array.from({ length: 11 }, (_, i) => `地域（${i}）`),
  }),
  "quake-depth": quake({
    hypocenter: { name: "千葉県北西部", depthKm: 60 },
    comments: [
      "この地震による津波の心配はありません。",
      "＊印は気象庁以外の震度観測点についての情報です。",
    ],
  }),
  "quake-shallow": quake({
    hypocenter: { name: "千葉県北西部", depthKm: 0 },
    magnitude: null,
    magnitudeText: "Ｍ８を超える巨大地震",
  }),
  "quake-scale": quake({
    hypocenter: undefined,
    magnitude: undefined,
    maxInt: "5-",
    areas: [
      { name: "宮崎県南部平野部", int: "5-" },
      { name: "宮崎県北部平野部", int: "4" },
      { name: "大分県南部", int: "3" },
    ],
  }),
  "quake-unreceived": quake({
    maxInt: "5-?",
    areas: [
      { name: "石川県能登", int: "5-?" },
      { name: "石川県加賀", int: "5-" },
      { name: "富山県東部", int: "4" },
    ],
  }),
  "tsunami-big": tsunami({
    headline:
      "東日本大震災クラスの津波が来襲します。\n大津波警報・津波警報を発表しました。",
    areas: [
      { name: "岩手県", grade: "major", kindName: "大津波警報" },
      { name: "宮城県", grade: "major", kindName: "大津波警報" },
      { name: "青森県太平洋沿岸", grade: "warning", kindName: "津波警報" },
      ...watch,
    ],
  }),
  advisory: { seq: 9, type: "advisory", data: advisory },
  aftershock: {
    seq: 9,
    type: "advisory",
    data: {
      ...advisory,
      code: "VYSE60",
      title: "北海道・三陸沖後発地震注意情報",
      serialName: undefined,
    },
  },
  eruption: { seq: 9, type: "volcano", data: eruption },
  "eruption-no-headline": {
    seq: 9,
    type: "volcano",
    data: { ...eruption, headline: "" },
  },
  "volcano-warning": {
    seq: 9,
    type: "volcano",
    data: {
      ...eruption,
      code: "VFVO50",
      title: "噴火警報（居住地域）",
      headline: "＜浅間山に噴火警報（居住地域）を発表＞ 居住地域に影響。",
    },
  },
};
for (const [name, e] of Object.entries(made))
  cases[`readout:${name}`] = { event: e, now: NOW, ...outputs(e, NOW, {}) };

// 字の整え方
cases.text = {
  fixed: FIXED_TEXTS,
  clean: [
    "東京都２３区（島しょ部を除く）",
    "（ａＢ．）「」『』<x>＜y＞",
    " 前 後\u3000\ufeff",
    "a、、b、",
    "a、。b",
  ].map((s) => [s, clean(s)]),
  sentences: ["一。二。三", "。。", " 一 。 二 "].map((s) => [s, sentences(s)]),
  listOf: [
    listOf(["a", "b", "a"]),
    listOf(Array.from({ length: 11 }, (_, i) => `x${i}`)),
    listOf(
      Array.from({ length: 12 }, (_, i) => `y${i}`),
      "市町村",
    ),
  ],
};

writeGolden("speech", cases);
