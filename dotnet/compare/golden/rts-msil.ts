// TREM-RTS・SeisJS・海しる・潮位観測情報・地名の読みの golden (tests/fixtures/msil と、tests/trem・seisjs・msil・tide-probe.test.ts が組み立てる入力)
import type { Quake, Tsunami, WeatherWarning } from "../../../src/lib/model.ts";
import { READINGS } from "../../../src/lib/server/readings.ts";
import {
  heightOf,
  MSIL_LAYERS,
  parseMsil,
  parseTide,
} from "../../../src/lib/server/sources/msil.ts";
import {
  parseSeis,
  parseSeisList,
} from "../../../src/lib/server/sources/seisjs.ts";
import {
  decodeRts,
  parseStations,
} from "../../../src/lib/server/sources/trem.ts";
import {
  parseTideTime,
  tideTriggers,
} from "../../../src/lib/server/tide-probe.ts";

import { fixture, writeGolden } from "./write.ts";

/** 入力と、Bun 版の出力 (.NET の試験は input を C# の読み手に読ませて output と比べる)。例外なら output は { throws: true } */
const cases: Record<string, { input: unknown; output: unknown }> = {};
const add = (name: string, input: unknown, run: () => unknown) => {
  let output: unknown;
  try {
    output = run() ?? null;
  } catch {
    output = { throws: true };
  }
  cases[name] = { input, output };
};
const entries = (m: Map<string, unknown>) => [...m];

// TREM-RTS の観測点の表
const CSV = [
  "loc_code,id,lat,lon,floor,code,net,time,work",
  "1,125313C,23.3188,121.4564,2,962,3,2026-02-16,1",
  "2,1255670,24.1000,120.6000,1,401,3,2026-02-16,1",
  ",11DFDBC,22.6000,120.3000,1,800,4,2026-02-16,0",
  "3,BAD,x,121,1,1,3,2026-02-16,1",
].join("\n");
const stations: Record<string, string> = {
  doc: CSV,
  crlf: `${CSV.replaceAll("\n", "\r\n")}\r\n`,
  "no-work":
    "id,lat,lon\n A , 35 , 139 \nB,91,0\nC,0,181\n,1,1\nD,1e1,0x10\nE,,\nA,36,140",
  "short-lines": "id,lat,lon,work\nA,35\nB,35,139\nC,35,139,1",
  "no-columns": "a,b\n1,2",
  empty: "",
};
for (const [name, text] of Object.entries(stations))
  add(`trem/stations/${name}`, text, () => entries(parseStations(text)));

// TREM-RTS のスナップショット (base64 の gzip の JSON)
const gz = (v: unknown) =>
  Buffer.from(
    Bun.gzipSync(
      new TextEncoder().encode(typeof v === "string" ? v : JSON.stringify(v)),
    ),
  ).toString("base64");
const snapshots: Record<string, string> = {
  doc: gz({
    source: "core-tnn1",
    ts: 1790619680000,
    stations: {
      "125313C": { i: 3.3, pga: 4.05, alert: 1 },
      X: { i: -3 },
      "2": { i: 1 },
      "10": { i: 2 },
      Y: { pga: 1 },
      Z: null,
    },
    eq: [],
  }),
  duplicate: gz('{"stations":{"A":{"i":1},"B":{"i":2},"A":{"i":3}}}'),
  array: gz({ stations: [{ i: 1 }, null, { i: 2 }] }),
  "no-stations": gz({}),
  "null-stations": gz({ stations: null }),
};
for (const [name, data] of Object.entries(snapshots))
  add(`trem/rts/${name}`, data, () => entries(decodeRts(data)));

// SeisJS の観測点の一覧と観測
const LIST = {
  "a615e761-d26c-482c-9bba-c83e2c4f07cd": {
    enable: true,
    name: "a615e761-d26c-482c-9bba-c83e2c4f07cd",
    location: "臺灣臺南市",
    latitude: 23.0,
    longitude: 120.3,
    high_precision: true,
  },
  "6d39bc1c-b539-4d0b-9d92-ec0acb6a45ea": {
    enable: false,
    latitude: 25.0,
    longitude: 103.0,
  },
  broken: { enable: true, latitude: "x", longitude: 1 },
  "7": { latitude: 35, longitude: 139 },
  hidden: { enable: true, private: true, latitude: 35, longitude: 139 },
  far: { latitude: 91, longitude: 0 },
  nul: null,
};
add("seis/list/doc", LIST, () => entries(parseSeisList(LIST)));
add("seis/list/array", [{ latitude: 1, longitude: 2 }], () =>
  entries(parseSeisList([{ latitude: 1, longitude: 2 }])),
);
add("seis/list/number", 5, () => entries(parseSeisList(5)));
const reading = (over: Record<string, unknown> = {}) => ({
  type: "a615e761-d26c-482c-9bba-c83e2c4f07cd",
  PGA: 0.025,
  CalcShindo: -1.2,
  Shindo: "0",
  latitude: 23.0,
  longitude: 120.3,
  private: false,
  region: "臺灣臺南市",
  ...over,
});
const readings: Record<string, unknown> = {
  doc: reading(),
  heartbeat: { type: "heartbeat", ver: 12, timestamp: 1 },
  pong: { type: "pong" },
  "bad-shindo": reading({ CalcShindo: "x" }),
  private: reading({ private: true }),
  "no-position": reading({ latitude: undefined }),
  "far-position": reading({ longitude: 181 }),
  "no-type": reading({ type: 1 }),
  array: [1],
  nul: null,
};
for (const [name, doc] of Object.entries(readings))
  add(`seis/reading/${name}`, doc, () => parseSeis(doc));

// 海しる
const names = ["gnssa", "volcano", "office", "tide"];
const files = [
  "seabed-crust-deformation-info",
  "marine-volcano-DB",
  "coast-guard-office",
  "tide-station",
];
MSIL_LAYERS.forEach((l, i) => {
  const text = fixture(`msil/${files[i]}.json`);
  add(`msil/${names[i]}/fixture`, text, () => parseMsil(l, text));
});
const [GNSSA, VOLCANO, OFFICE] = MSIL_LAYERS as [
  (typeof MSIL_LAYERS)[number],
  (typeof MSIL_LAYERS)[number],
  (typeof MSIL_LAYERS)[number],
];
const made: Record<string, [typeof GNSSA, unknown]> = {
  "gnssa/odd": [
    GNSSA,
    {
      type: "FeatureCollection",
      features: [
        {
          type: "Feature",
          geometry: { type: "Point", coordinates: [140, 35] },
          properties: { 観測地点名: "A", URL: "javascript:alert(1)" },
        },
        { type: "Feature", geometry: null, properties: { 観測地点名: "B" } },
        {
          type: "Feature",
          geometry: { type: "Point", coordinates: [140.123456789, 35.000004] },
          properties: {
            観測地点名: " C ",
            設置水深_m: "100",
            URL: "https://WWW1.KAIHO.MLIT.GO.JP/a b",
          },
        },
        {
          type: "Feature",
          geometry: { type: "Point", coordinates: [140, "35"] },
          properties: { 観測地点名: "D" },
        },
        {
          type: "Feature",
          geometry: { type: "Point", coordinates: [140, 35] },
          properties: { 観測地点名: "  " },
        },
        {
          type: "Feature",
          geometry: { type: "Point", coordinates: [140, 35] },
        },
        [1],
        null,
      ],
      properties: { exceededTransferLimit: true },
    },
  ],
  "volcano/odd": [
    VOLCANO,
    {
      features: [
        {
          geometry: { type: "Point", coordinates: [139, 34] },
          properties: {
            火山名: "X",
            点名: "X",
            標高_水深: "－１２m",
            URL: '<a HREF = "https://www.kaiho.mlit.go.jp/x">x</a>',
          },
        },
        {
          geometry: { type: "Point", coordinates: [139, 34] },
          properties: {
            火山名: "Y",
            標高_水深: "12.5M",
            URL: '<a href="http://www.kaiho.mlit.go.jp/x">',
          },
        },
        {
          geometry: { type: "Point", coordinates: [139, 34] },
          properties: {
            火山名: "Z",
            標高_水深: 12,
            URL: "https://evil.example/mlit.go.jp/",
          },
        },
      ],
    },
  ],
  "office/odd": [
    OFFICE,
    {
      features: [
        {
          geometry: { type: "Point", coordinates: [139, 34] },
          properties: { 名称: "A", 郵便番号: "100-0001" },
        },
        {
          geometry: { type: "Point", coordinates: [139, 34] },
          properties: { 名称: "B", 郵便番号: "100-0001", 所在地: "東京都" },
        },
      ],
    },
  ],
  "gnssa/no-features": [GNSSA, {}],
  "gnssa/null": [GNSSA, null],
};
for (const [name, [l, doc]] of Object.entries(made)) {
  const text = JSON.stringify(doc);
  add(`msil/${name}`, text, () => parseMsil(l, text));
}
add("msil/broken-json", "{", () => parseMsil(GNSSA, "{"));
const heights = [
  "732m",
  "-81m",
  "‐95m",
  "−14 m",
  " ",
  "不明",
  "1.5m",
  "1.m",
  "－　３m",
  "12M",
  "+3m",
  "--3m",
];
add("msil/height", heights, () => heights.map((h) => heightOf(h) ?? null));

// 潮汐推算の値
const sine = Array.from({ length: 1441 }, (_, i) =>
  Math.round(100 + 80 * Math.cos(((i - 180) / 745) * 2 * Math.PI)),
);
const tides: Record<string, [string, string, string]> = {
  example: ["0114", "2026-01-05", fixture("msil/tide-data-example.json")],
  full: [
    "0114",
    "2026-11-28",
    JSON.stringify({ interval: 60, stationCode: "0114", tide: sine }),
  ],
  local: [
    "0114",
    "2026-11-28",
    JSON.stringify({ time: "2026-11-28T00:00:00", tide: sine }),
  ],
  "local-fraction": [
    "0114",
    "2026-11-28",
    JSON.stringify({ time: " 2026-11-28T00:00:00.5 ", tide: [1, 2] }),
  ],
  "zero-interval": [
    "0114",
    "2026-11-28",
    JSON.stringify({ interval: 0, tide: [1, 2.5] }),
  ],
  "string-interval": [
    "0114",
    "2026-11-28",
    JSON.stringify({ interval: "60", tide: [1, 2] }),
  ],
  empty: ["0114", "2026-11-28", "{}"],
  "bad-value": ["0114", "2026-11-28", JSON.stringify({ tide: [1, "x"] })],
  "one-value": ["0114", "2026-11-28", JSON.stringify({ tide: [1] })],
};
for (const [name, [code, date, text]] of Object.entries(tides))
  add(`tide/${name}`, { code, date, text }, () => parseTide(code, date, text));

// 潮位観測情報
const times = [
  '{"time":"2026-11-16T19:14:45+09:00"}',
  '{"time":"2026-11-16T10:14:45.123Z"}',
  "<html>",
  "{}",
  '{"time":123}',
  '{"time":"2026-11-16T19:14:45"}',
  '{"time":"x"}',
  "null",
];
times.forEach((t, i) => add(`tidetime/${i}`, t, () => parseTideTime(t)));

const NOW = Date.parse("2026-11-16T10:30:00Z");
const tsunami = (grade: string, o: Partial<Tsunami> = {}): Tsunami =>
  ({
    id: "t1",
    eventIds: ["20261116190000"],
    status: "normal",
    issuedAt: "2026-11-16T10:00:00Z",
    areas: [{ name: "岩手県", grade, kindName: "" }],
    observations: [],
    cancelled: false,
    ended: false,
    provisional: false,
    sources: ["jma"],
    updatedAt: "2026-11-16T10:00:00Z",
    ...o,
  }) as Tsunami;
const quake = (o: Partial<Quake> = {}): Quake => ({
  id: "q1",
  status: "normal",
  originTime: "2026-11-16T10:00:00Z",
  areas: [],
  stations: [],
  comments: [],
  foreign: false,
  cancelled: false,
  provisional: false,
  sources: ["jma"],
  reports: [],
  updatedAt: "2026-11-16T10:00:00Z",
  ...o,
});
const warning = (
  code: string,
  level: number,
  o: Partial<WeatherWarning> = {},
): WeatherWarning =>
  ({
    id: `${code}-020000`,
    code,
    office: { code: "020000", name: "岩手県" },
    status: "normal",
    infoType: "発表",
    reportedAt: "2026-11-16T10:00:00Z",
    title: "",
    headline: "",
    areas: [
      {
        code: "0320200",
        name: "宮古市",
        kinds: [{ code: "07", name: "波浪警報", level, status: "発表" }],
      },
    ],
    released: [],
    updatedAt: "2026-11-16T10:00:00Z",
    ...o,
  }) as WeatherWarning;
const states: Record<
  string,
  {
    tsunamis: Tsunami[];
    quakes: Quake[];
    warnings: WeatherWarning[];
    now?: number;
  }
> = {
  none: { tsunamis: [], quakes: [], warnings: [] },
  all: {
    tsunamis: [tsunami("watch")],
    quakes: [quake({ maxInt: "5-" })],
    warnings: [warning("VPWW59", 3)],
  },
  forecast: {
    tsunamis: [tsunami("forecast"), tsunami("major", { ended: true })],
    quakes: [],
    warnings: [],
  },
  "quake-comment": {
    tsunamis: [],
    quakes: [
      quake({ maxInt: "3", comments: ["若干の海面変動が予想されます。"] }),
    ],
    warnings: [],
  },
  "quake-old": {
    tsunamis: [],
    quakes: [quake({ maxInt: "7" })],
    warnings: [],
    now: NOW + 2 * 60 * 60_000,
  },
  "quake-no-origin": {
    tsunamis: [],
    quakes: [
      quake({
        maxInt: "5-?",
        originTime: undefined,
        updatedAt: "2026-11-16T09:00:00Z",
      }),
    ],
    warnings: [],
  },
  "wave-advisory": {
    tsunamis: [],
    quakes: [],
    warnings: [warning("VPWW59", 2), warning("VPWW58", 4)],
  },
};
for (const [name, s] of Object.entries(states))
  add(`triggers/${name}`, s, () => tideTriggers(s, s.now ?? NOW));

add("readings", null, () => READINGS);

writeGolden("rts-msil", cases);
