// AXIS (axis-json.ts・axis-jmx.ts) と気象庁ホームページ (bosai) の予備 (jma-bosai-eqvol.ts・jma-bosai-weather.ts) の読み手の golden。
// 試験が作る入力は、出力と一緒に入力も書く ({ in, out })。.NET の試験は同じ入力を読ませて out と比べる
import { readdirSync } from "node:fs";
import { join } from "node:path";

import { XML } from "bun";

import {
  jmxToXml,
  parseAxisJmx,
} from "../../../src/lib/server/sources/axis-jmx.ts";
import {
  parseAxis,
  parseAxisEew,
} from "../../../src/lib/server/sources/axis-json.ts";
import {
  pickToken,
  refreshDue,
  socketUrl,
  tokenExpiry,
} from "../../../src/lib/server/sources/axis.ts";
import {
  bosaiJsonToXml,
  parseBosaiTsunami,
  parseBosaiTsunamiList,
  parseBosaiVolcano,
  parseBosaiVolcanoList,
  tsunamiHeightText,
} from "../../../src/lib/server/sources/jma-bosai-eqvol.ts";
import {
  parseBosaiAreas,
  parseBosaiDenbun,
  parseBosaiInformation,
  parseBosaiWarnings,
} from "../../../src/lib/server/sources/jma-bosai-weather.ts";
import {
  parseWeatherXml,
  WEATHER_CODES,
} from "../../../src/lib/server/sources/jma-weather.ts";
import {
  parseJmaXml,
  WANTED_CODES,
} from "../../../src/lib/server/sources/jma-xml.ts";
import { fixture, writeGolden } from "./write.ts";

const run = (f: () => unknown) => {
  try {
    return f() ?? null;
  } catch (e) {
    return { error: String(e) };
  }
};

const cases: Record<string, unknown> = {};

// ---- AXIS の eew とほかのメッセージ ----
for (const f of [
  "made-forecast.json",
  "made-warning.json",
  "made-forecast-after.json",
  "made-cancel.json",
  "made-jmx-VXSE52.json",
])
  cases[`axis/${f}`] = parseAxis(fixture(`axis/${f}`));

const forecast = () =>
  (
    JSON.parse(fixture("axis/made-forecast.json")) as {
      message: Record<string, unknown>;
    }
  ).message;
const eew = (name: string, patch: (m: Record<string, unknown>) => void) => {
  const m = forecast();
  patch(m);
  cases[`eew/${name}`] = { in: m, out: parseAxisEew(m) };
};
eew(
  "training",
  (m) => ((m.Flag as Record<string, unknown>).is_training = true),
);
eew("assumed", (m) => {
  m.Magnitude = "1.0";
  (m.Hypocenter as Record<string, unknown>).Depth = "10km";
});
eew("over", (m) => {
  m.Intensity = "5弱以上";
  m.Forecast = [
    { Name: "千葉県北西部", Intensity: { From: "5弱", To: "over" } },
    { Name: "埼玉県南部", Intensity: { From: "4", To: "5弱以上" } },
    { Name: "読めない地域", Intensity: { From: "不明", To: "不明" } },
  ];
});
eew("fullwidth", (m) => {
  m.Serial = "１２";
  m.Magnitude = "６．１";
  (m.Hypocenter as Record<string, unknown>).Depth = "ごく浅い";
  (m.Hypocenter as Record<string, unknown>).Coordinate = ["140.1", 95];
});
eew("magnitude-zero", (m) => {
  m.Magnitude = 0;
  (m.Hypocenter as Record<string, unknown>).Depth = "３０ ＫＭ";
  m.Title = "緊急地震速報（警報）";
  (m.Flag as Record<string, unknown>).is_cancel = true;
});
eew("no-zone", (m) => (m.ReportDateTime = "2026-11-30T10:00:20"));

for (const [name, text] of Object.entries({
  hello: " hello\n",
  hb: "hb",
  error: "error: Connection limit exceeded. max=2",
  "error-long": `ERROR ${"x".repeat(300)}`,
  "error-word": "errors",
  other: '{"channel":"quake-one","message":{}}',
  "jmx-skip": '{"channel":"jmx-seismology","message":{"Control":{}}}',
  "no-channel": '{"message":{}}',
  "no-message": '{"channel":"eew"}',
  array: "[1]",
  "eew-short": '{"channel":"eew","message":{"Title":"緊急地震速報（予報）"}}',
  "not-json": "not json",
}))
  cases[`parse/${name}`] = { in: text, out: parseAxis(text) };

// 読めない形のものの鍵 (axis.ts の `unknown-${Bun.hash(text).toString(36)}`)
const hashed = [
  "",
  "a",
  "not json",
  '{"channel":"eew","message":{"Title":"緊急地震速報（予報）"}}',
  "x".repeat(100),
];
cases["hash"] = {
  in: hashed,
  out: hashed.map((s) => Bun.hash(s).toString(36)),
};

// ---- AXIS の気象庁の電文 ----
/** 気象庁 XML を AXIS の jmx-* の message の形にした作り物 (tests/axis-jmx.test.ts の toAxis) */
function toAxis(v: unknown): unknown {
  if (Array.isArray(v)) return v.map(toAxis);
  if (typeof v !== "object" || v === null) return v;
  const out: Record<string, unknown> = {};
  for (const [k, c] of Object.entries(v)) {
    if (k.startsWith("@xmlns")) continue;
    if (k === "#text") out.valueOf_ = c;
    else if (k.startsWith("@")) out[k === "@type" ? "type_" : k.slice(1)] = c;
    else out[k.replace(/^.*:/, "")] = toAxis(c);
  }
  return out;
}
const codeOf = (file: string) => /_([A-Z]{4}\d{2})\.xml$/.exec(file)?.[1] ?? "";
const dir = join(import.meta.dir, "..", "..", "..", "tests", "fixtures", "jma");
for (const file of readdirSync(dir).sort()) {
  const code = codeOf(file);
  if (
    file.startsWith("made-") ||
    !(WANTED_CODES.has(code) || WEATHER_CODES.has(code))
  )
    continue;
  const report = toAxis(
    (XML.parse(fixture(`jma/${file}`)) as { Report: unknown }).Report,
  ) as Record<string, unknown>;
  const message = { ...report, uuid_: `20260101000000_0_${code}_010000` };
  const xml = jmxToXml(message, code);
  const parse = WANTED_CODES.has(code) ? parseJmaXml : parseWeatherXml;
  cases[`jmx/${file}`] = {
    in: message,
    code,
    xml,
    out: run(() => parse(xml, code)),
  };
}
cases["jmx/escape"] = (() => {
  const m = {
    Control: { Title: "a&b" },
    Head: { Headline: { Text: "<x>", Information: [] } },
    Body: {
      Code: { type_: 'q"', valueOf_: "1" },
      Unit: { unit_: "x", valueOf_: 2.5 },
      Empty: null,
      Flag: true,
    },
  };
  return { in: m, code: "VXSE52", xml: jmxToXml(m, "VXSE52") };
})();
const vxse52 = (
  JSON.parse(fixture("axis/made-jmx-VXSE52.json")) as {
    message: Record<string, unknown>;
  }
).message;
for (const [name, uuid] of Object.entries({
  VXSE62: "20260101000000_0_VXSE62_010000",
  VTSE41: "20260101000000_0_VTSE41_010000",
  VPWW55: "20260101000000_0_VPWW55_010000",
  VFSV50: "20260101000000_0_VFSV50_010000",
  uuid: "61c1c5cf-f8e2-3bbd-8f30-b5bad6d5c8a6",
  none: undefined,
}))
  cases[`jmx-skip/${name}`] = {
    in: { ...vxse52, uuid_: uuid },
    out: parseAxisJmx({ ...vxse52, uuid_: uuid }),
  };
cases["jmx-skip/no-head"] = {
  in: { uuid_: "20260101000000_0_VXSE52_010000" },
  out: parseAxisJmx({ uuid_: "20260101000000_0_VXSE52_010000" }),
};
cases["jmx-skip/string"] = { in: "x", out: parseAxisJmx("x") };

// ---- AXIS のトークン ----
const b64 = (v: unknown) =>
  Buffer.from(JSON.stringify(v)).toString("base64url");
const jwt = (exp: unknown) =>
  `${b64({ alg: "HS256", typ: "JWT" })}.${b64({ exp, user: "someone" })}.c2ln`;
const tokens = [
  jwt(1_800_000_000),
  jwt(1_800_000_000.5),
  jwt("x"),
  "abc",
  "a.b.c",
  `a.${b64({ exp: 1 }).slice(0, -1)}!.c`,
  jwt(1_900_000_000),
];
cases["token/expiry"] = {
  in: tokens,
  out: tokens.map((t) => tokenExpiry(t) ?? null),
};
const nows = [
  Date.parse("2026-11-20T00:00:00Z"),
  Date.parse("2026-11-24T15:00:00Z"),
  Date.parse("2026-11-23T14:59:59Z"),
  Date.parse("2026-12-31T15:00:00Z"),
];
cases["token/due"] = {
  in: { tokens, nows },
  out: tokens.map((t) => nows.map((n) => refreshDue(t, n))),
};
cases["token/pick"] = {
  in: tokens,
  out: tokens.map((a) => [
    ...tokens.map((b) => pickToken(a, b)),
    pickToken(a, undefined),
  ]),
};
const servers = [
  "wss://a.example.jp",
  "wss://a.example.jp/",
  "wss://a.example.jp/x?y=1",
  "ws://a.example.jp",
  "https://a",
  "nope",
  "wss://A.Example.JP:443/",
  "wss://a.example.jp:8443",
];
cases["socket-url"] = {
  in: servers,
  out: servers.map((s) => socketUrl(s) ?? null),
};

// ---- bosai の津波・火山 ----
const TSUNAMI_NAME = "20261106195344_20261106193937_VTSE41_0.json";
const TSUNAMI = fixture(`jma-bosai/${TSUNAMI_NAME}`);
const heights = [
  "<0.2",
  ">10",
  "3",
  "3.2",
  "巨大",
  "高い",
  "NaN",
  "",
  " 1 ",
  "1.",
  "0.25",
];
cases["bosai/height"] = { in: heights, out: heights.map(tsunamiHeightText) };
cases["bosai/tsunami-list"] = parseBosaiTsunamiList(
  fixture("jma-bosai/tsunami-list.json"),
);
const tsunamiList = JSON.stringify([
  { json: "x_VTSE99_0.json", rdt: "2026-11-06T19:53:00+09:00" },
  { json: "../a.json", rdt: "2026-11-06T19:53:00+09:00" },
  {
    json: "20261106195344_20261106193937_VTSE52_1.json",
    rdt: "2026-11-06T20:53:00+09:00",
  },
  {
    json: "20261106195344_20261106193937_VTSE51_0.json",
    rdt: "2026-11-06T19:53:00+09:00",
  },
  { json: "20261106195344_20261106193937_VTSE41_0.json", rdt: "x" },
]);
cases["bosai/tsunami-list-made"] = {
  in: tsunamiList,
  out: parseBosaiTsunamiList(tsunamiList),
};
cases["bosai/tsunami"] = parseBosaiTsunami(TSUNAMI, "VTSE41");
const tsunamiPatched = (mh: unknown) => {
  const d = JSON.parse(TSUNAMI) as {
    Body: { Tsunami: { Forecast: { Item: { MaxHeight: unknown }[] } } };
  };
  const item = d.Body.Tsunami.Forecast.Item[0];
  if (item) item.MaxHeight = mh;
  const text = JSON.stringify(d);
  return { in: text, out: run(() => parseBosaiTsunami(text, "VTSE41")) };
};
cases["bosai/tsunami-height-object"] = tsunamiPatched({
  TsunamiHeight: { value: "1" },
});
cases["bosai/tsunami-height-nan"] = tsunamiPatched({
  TsunamiHeight: "NaN",
  Condition: "高い",
});
// 津波情報 (VTSE51) のサンプル電文を bosai の形に直したもの (tests/jma-bosai-eqvol.test.ts の toBosai)
const toBosai = (v: unknown): unknown => {
  if (Array.isArray(v)) return v.map(toBosai);
  if (typeof v !== "object" || v === null) return v;
  const out: Record<string, unknown> = {};
  for (const [k, x] of Object.entries(v as Record<string, unknown>)) {
    if (k.startsWith("@")) continue;
    if (k === "jmx_eb:TsunamiHeight") {
      const h = (Array.isArray(x) ? x[0] : x) as Record<string, string>;
      out.TsunamiHeight =
        typeof h === "string" ? h : (h["#text"] ?? h["@description"]);
      continue;
    }
    const name = k.replace(/^jmx_eb:/, "");
    const textOnly =
      typeof x === "object" &&
      x !== null &&
      !Array.isArray(x) &&
      "#text" in x &&
      Object.keys(x).every((kk) => kk.startsWith("@") || kk === "#text");
    out[name] = textOnly ? (x as Record<string, unknown>)["#text"] : toBosai(x);
  }
  return out;
};
const vtse51 = JSON.stringify(
  toBosai(
    (
      XML.parse(fixture("jma/32-39_11_10_250206_VTSE51.xml")) as {
        Report: unknown;
      }
    ).Report,
  ),
);
cases["bosai/tsunami-vtse51"] = {
  in: vtse51,
  out: parseBosaiTsunami(vtse51, "VTSE51"),
};
const toXml = [
  [{ Name: "<a&b>", enName: "x", Serial: null }, "Area"],
  [{ "bad key": "x", "1a": "y", ok: 3, list: ["p", { q: false }] }, "A"],
] as const;
cases["bosai/json-to-xml"] = {
  in: toXml,
  out: toXml.map(([v, n]) => bosaiJsonToXml(v, n)),
};

const VOLCANO_508 = fixture("jma-bosai/volcano-warning-508.json");
cases["bosai/volcano-508"] = parseBosaiVolcano(VOLCANO_508, "VFVO50");
cases["bosai/volcano-508-as-56"] = run(() =>
  parseBosaiVolcano(VOLCANO_508, "VFVO56"),
);
cases["bosai/volcano-empty"] = run(() => parseBosaiVolcano("{}", "VFVO50"));
const sample = parseJmaXml(
  fixture("jma/45_01_01_200522_VFVO50.xml"),
  "VFVO50",
)[0];
if (sample?.type === "volcano") {
  const x = sample.volcano;
  const bosai = JSON.stringify({
    controlTitle: "噴火警報・予報",
    headTitle: `火山名  ${x.volcanoes[0]?.name}  噴火警報（火口周辺）`,
    reportDatetime: x.reportedAt,
    eventId: x.eventId,
    infoType: x.infoType,
    volcanoInfos: [
      {
        type: "噴火警報・予報（対象火山）",
        items: x.volcanoes.map((a) => ({
          name: a.kind,
          code: a.kindCode,
          condition: a.condition,
          areas: [{ name: a.name, code: a.code }],
        })),
      },
      {
        type: "噴火警報・予報（対象市町村等）",
        items: [
          {
            name: x.warning?.name,
            code: x.warning?.code,
            condition: x.warning?.condition,
            areas: x.cities.map((name, i) => ({
              name,
              code: x.cityCodes?.[i],
            })),
          },
        ],
      },
    ],
    volcanoHeadline: x.headline,
  });
  cases["bosai/volcano-sample"] = {
    in: bosai,
    out: parseBosaiVolcano(bosai, "VFVO50"),
  };
}
cases["bosai/volcano-list"] = parseBosaiVolcanoList(
  fixture("jma-bosai/volcano-warning.json"),
);
const volcanoList = JSON.stringify([
  { eventId: "2", reportDatetime: "2026-11-28T10:00:00+09:00" },
  { eventId: "1", reportDatetime: "2026-11-28T09:00:00+09:00" },
  { eventId: "../x", reportDatetime: "2026-11-28" },
  { eventId: 506, reportDatetime: "2026-11-28T08:00:00+09:00" },
]);
cases["bosai/volcano-list-made"] = {
  in: volcanoList,
  out: parseBosaiVolcanoList(volcanoList),
};

// ---- bosai の警報・注意報と気象防災速報 ----
const AREA = fixture("jma-bosai/area.json");
const MAP = fixture("jma-bosai/warning-map.json");
const areas = parseBosaiAreas(AREA);
const areasOut = (a: typeof areas) => ({
  offices: Object.fromEntries(a.offices),
  class10: Object.fromEntries(a.class10),
  class20: Object.fromEntries(a.class20),
});
const smallArea = JSON.stringify({
  offices: { "1": { name: "a" }, x: { parent: "p" } },
  class10s: { c: { parent: "1" }, d: [] },
  class20s: { e: { name: "" }, f: { name: "F" } },
});
cases["bosai/areas"] = {
  in: smallArea,
  out: areasOut(parseBosaiAreas(smallArea)),
};
cases["bosai/areas-size"] = {
  offices: areas.offices.size,
  class10: areas.class10.size,
  class20: areas.class20.size,
};
cases["bosai/warnings"] = parseBosaiWarnings(MAP, areas);
const patchedMap = (patch: (entries: Record<string, unknown>[]) => void) => {
  const entries = JSON.parse(MAP) as Record<string, unknown>[];
  patch(entries);
  const text = JSON.stringify(entries);
  return { in: text, out: parseBosaiWarnings(text, areas) };
};
cases["bosai/warnings-49"] = patchedMap((es) => {
  const e = es.find((x) => x.dataTypeCode === "VPWW56") as {
    warning: { class20Items: { kinds: unknown[] }[] };
  };
  const item = e.warning.class20Items[0];
  if (item) item.kinds = [{ code: "49", status: "発表" }];
});
cases["bosai/warnings-unknown"] = patchedMap((es) => {
  const e = es[2] as { warning: { class20Items: { kinds: unknown[] }[] } };
  const item = e.warning.class20Items[0];
  if (item) item.kinds = [{ code: "99", status: "発表" }];
  (es[3] as { warning: { class10Items: unknown[] } }).warning.class10Items = [
    { areaCode: "999999" },
  ];
});
cases["bosai/warnings-misc"] = patchedMap((es) => {
  const e = es[0] as Record<string, unknown>;
  e.infoType = "訂正";
  delete e.headlineText;
  (es[1] as Record<string, unknown>).dataTypeCode = "VPWW99";
  (es[4] as Record<string, unknown>).reportDatetime = "x";
});
cases["bosai/information"] = parseBosaiInformation(
  fixture("jma-bosai/information.json"),
);
const info =
  '[{"header":"VPBS50","jsonName":"../../x","datetime":"2026-11-26T19:08:41Z"},{"header":"VPBS50","jsonName":"20261126190843_0_VPBS50_471000","datetime":"2026-11-26T19:08:41Z"},{"header":"VPBS50","jsonName":"20261126200843_0_VPBS50_471000","datetime":"2026-11-26T20:08:41Z"}]';
cases["bosai/information-made"] = {
  in: info,
  out: parseBosaiInformation(info),
};
const DENBUN = fixture("jma-bosai/20261126190843_0_VPBS50_471000.json");
cases["bosai/denbun"] = parseBosaiDenbun(DENBUN);
const denbun = (patch: (d: Record<string, unknown>) => void) => {
  const d = JSON.parse(DENBUN) as Record<string, unknown>;
  patch(d);
  const text = JSON.stringify(d);
  return { in: text, out: run(() => parseBosaiDenbun(text)) };
};
type Head = { headlineInfo: { kind: { condition: string }[] }[] };
cases["bosai/denbun-record"] = denbun((d) => {
  const tag = (d as unknown as Head).headlineInfo[0]?.kind[0];
  if (tag) tag.condition = "記録雨";
});
cases["bosai/denbun-cancel"] = denbun((d) => {
  d.headlineInfo = [];
  d.infoType = "取消";
});
cases["bosai/denbun-no-event"] = denbun((d) => {
  delete d.eventId;
  delete d.headTitle;
});

writeGolden("axis", cases);
