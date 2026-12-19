// 保存 (store.ts) の golden。読み手で作った Incoming の列を Bun 版の Store に入れ、返ったイベントの列と
// 読み出し (quakes・tsunamis など) を書く。入力 (steps) も golden に入れ、.NET の試験 (StoreGoldenTests.cs) が
// 同じ列を C# の読み手と Store に通して比べる。時刻は固定 (NOW)
import { readdirSync } from "node:fs";
import { join } from "node:path";

import { openDb } from "../../../src/lib/server/db.ts";
import { parseCwa } from "../../../src/lib/server/sources/cwa.ts";
import { parseEmsc } from "../../../src/lib/server/sources/emsc.ts";
import { parseGeonet } from "../../../src/lib/server/sources/geonet.ts";
import {
  parseWeatherXml,
  WEATHER_CODES,
} from "../../../src/lib/server/sources/jma-weather.ts";
import {
  parseJmaXml,
  WANTED_CODES,
} from "../../../src/lib/server/sources/jma-xml.ts";
import { parseP2p } from "../../../src/lib/server/sources/p2p-json.ts";
import type {
  Incoming,
  Normalized,
} from "../../../src/lib/server/sources/types.ts";
import { parseUsgs } from "../../../src/lib/server/sources/usgs.ts";
import {
  parseWolfx,
  parseWolfxEqlist,
  parseWolfxSpecialEq,
  parseWolfxTsunami,
} from "../../../src/lib/server/sources/wolfx-json.ts";
import { Store } from "../../../src/lib/server/store.ts";
import { fixture, writeGolden } from "./write.ts";

const NOW = "2026-11-13T00:00:00.000Z";

/**
 * 1 つの入力。kind で読み手を選ぶ。text (か tests/fixtures の下の file) は電文、input は JSON の値。
 * key を書けば鍵をそれにする。pick は読んだ列の最後 (last)・最初 (first) だけを使う
 */
interface Step {
  kind: string;
  key?: string;
  code?: string;
  text?: string;
  file?: string;
  input?: Record<string, unknown>;
  at?: string;
  pick?: "last" | "first";
}

const tryItems = (f: () => Normalized[]) => {
  try {
    return f();
  } catch {
    return [];
  }
};

function incomings(step: Step): Incoming[] {
  const s = step.file ? { ...step, text: fixture(step.file) } : step;
  const keyed = (rows: { key: string; item: Normalized }[], code: string) =>
    (s.pick === "last"
      ? rows.slice(-1)
      : s.pick === "first"
        ? rows.slice(0, 1)
        : rows
    ).map((r) => ({
      source: "wolfx" as const,
      key: s.key ?? r.key,
      code,
      items: [r.item],
    }));
  switch (s.kind) {
    case "jma":
    case "weather": {
      const text = s.text ?? "";
      const code = s.code ?? "";
      return [
        {
          source: s.kind === "jma" ? "jma" : "jma-weather",
          key: s.key ?? "",
          code,
          body: text,
          items: tryItems(() =>
            s.kind === "jma"
              ? parseJmaXml(text, code)
              : parseWeatherXml(text, code),
          ),
        },
      ];
    }
    case "p2p":
      return [
        {
          source: "p2p",
          key: s.key ?? "",
          code: String(s.input?.code),
          body: JSON.stringify(s.input),
          items: parseP2p(s.input),
        },
      ];
    case "wolfx": {
      const m = parseWolfx(s.input);
      if (m.type !== "eew") return [];
      return [
        {
          source: "wolfx",
          key: s.key ?? m.key,
          code: "jma_eew",
          items: [{ type: "eew", report: m.report }],
        },
      ];
    }
    case "eqlist":
      return keyed(parseWolfxEqlist(s.input, s.at ?? NOW), "jma_eqlist");
    case "special":
      return keyed(parseWolfxSpecialEq(s.input), "jma_special_eq");
    case "tsunami":
      return keyed(parseWolfxTsunami(s.input), "jma_tsunami");
    case "usgs":
      return parseUsgs(s.text ?? "");
    case "geonet":
      return parseGeonet(s.text ?? "");
    case "cwa":
      return parseCwa(s.text ?? "");
    case "emsc": {
      const m = parseEmsc(s.text ?? "");
      return m ? [m] : [];
    }
  }
  throw new Error(`知らない kind: ${s.kind}`);
}

/** light: イベントと読み出しの地震の、報の並び (reports) と観測点 (stations) を書かない (golden を小さくする。jma-all に全部ある) */
const strip = (data: unknown) => {
  const {
    reports: _r,
    stations: _s,
    ...rest
  } = data as Record<string, unknown>;
  return rest;
};

function run(steps: Step[], now = NOW, light = false) {
  const store = new Store(openDb(":memory:"), () => now);
  const events = steps.map((s) =>
    incomings(s)
      .flatMap((m) => store.ingest(m))
      .map((e) => (light ? { ...e, data: strip(e.data) } : e)),
  );
  const volcanoes = store.volcanoes();
  const infos = store.weatherInfos();
  const typhoons = [
    ...new Set(infos.filter((i) => i.kind === "typhoon").map((i) => i.series)),
  ];
  return {
    now,
    light,
    steps,
    events,
    reads: {
      quakes: store.quakes().map((q) => (light ? strip(q) : q)),
      tsunamis: store.tsunamis(),
      eews: store.eews(20, true),
      advisories: store.advisories(),
      volcanoes,
      volcanoLevels: store.volcanoLevels(),
      volcanoAsh: volcanoes.map((v) => store.volcanoAsh(v.id) ?? null),
      longPeriods: store.longPeriods(),
      currentWarnings: store.warnings(),
      outlooks: store.outlooks(),
      weatherInfos: infos,
      typhoonTracks: typhoons.map((s) => store.typhoonTrack(s)),
      typhoonProbabilities: typhoons.map(
        (s) => store.typhoonProbability(s) ?? null,
      ),
      foreignQuakes: store.foreignQuakes(),
      lastSeq: store.lastSeq(),
      eventsAfter: store.eventsAfter(0).map((e) => [e.seq, e.type]),
    },
  };
}

// --- 入力を作る道具 (tests/store.test.ts と同じ作り物) ---

const json = (path: string) =>
  JSON.parse(fixture(path)) as Record<string, unknown>;
const codeOf = (file: string) =>
  file.includes("VXKOii")
    ? "VXKO53"
    : (/_([A-Z]{4}\d{2})\.xml$/.exec(file)?.[1] ?? "");
const jma = (file: string): Step => ({
  kind: "jma",
  key: file,
  code: codeOf(file),
  file: `jma/${file}`,
});
const weather = (file: string): Step => ({
  kind: "weather",
  key: file,
  code: codeOf(file),
  file: `jma/${file}`,
});
const p2p = (input: Record<string, unknown>, key: string): Step => ({
  kind: "p2p",
  key,
  input,
});
const wolfx = (input: Record<string, unknown>, key?: string): Step => ({
  kind: "wolfx",
  key,
  input,
});

const p2pIwate = () => {
  const v = json("p2p/spec-551.json");
  v.issue = {
    source: "気象庁",
    time: "2008/06/14 08:50:00",
    type: "ScaleAndDestination",
    correct: "None",
  };
  v.earthquake = {
    ...(v.earthquake as object),
    time: "2008/06/14 08:43:00",
    hypocenter: {
      name: "岩手県内陸南部",
      latitude: 39.1,
      longitude: 140.9,
      depth: 10,
      magnitude: 6.9,
    },
    maxScale: 60,
  };
  return p2p(v, "p2p-q");
};
const p2pScaleOnly = () => {
  const v = json("p2p/spec-551.json");
  v.issue = {
    source: "気象庁",
    time: "2008/06/14 08:45:00",
    type: "ScalePrompt",
    correct: "None",
  };
  v.earthquake = {
    ...(v.earthquake as object),
    time: "2008/06/14 08:43:00",
    hypocenter: {
      name: "",
      latitude: -200,
      longitude: -200,
      depth: -1,
      magnitude: -1,
    },
    maxScale: 60,
  };
  v.points = [
    { addr: "岩手県内陸南部", isArea: true, pref: "岩手県", scale: 60 },
  ];
  return p2p(v, "p2p-scale");
};
const wolfxIwate = (
  magnitude = "7.0",
  receivedAt = "2008-06-14T08:52:00+09:00",
): Step => {
  const v = json("wolfx/made-eqlist.json");
  v.No1 = { ...(v.No1 as object), magnitude };
  return { kind: "eqlist", input: v, at: receivedAt, pick: "last" };
};
const xml = () => jma("32-35_06_04_240613_VXSE53.xml");

const forecast = json("wolfx/made-forecast.json");
const warning = json("wolfx/made-warning.json");
const p2pWarning = { ...json("p2p/spec-556.json"), id: "p2p-1" };
const p2pWarning2 = {
  ...p2pWarning,
  issue: { ...(p2pWarning.issue as object), serial: "2" },
};

const tsunamiJson = json("wolfx/made-tsunami.json");
const tsunamiReport = tsunamiJson.report as Record<string, unknown>;
const wolfxTsunami = (over: Record<string, unknown> = {}): Step => ({
  kind: "tsunami",
  input: { ...tsunamiJson, ...over },
});
const p2pTsunami = (time: string, key: string) =>
  p2p(
    {
      ...json("p2p/spec-552.json"),
      issue: { source: "気象庁", time, type: "Focus" },
    },
    key,
  );
const special = (): Step => ({
  kind: "special",
  input: json("wolfx/made-special-eq.json"),
});
/** 南海トラフ地震臨時情報 (VYSE50) の行だけ */
const specialFirst = (key?: string): Step => ({
  ...special(),
  key,
  pick: "first",
});

const lp = fixture("jma/78_01_01_240613_VXSE62.xml");
const lpLater = lp
  .replace(
    "<ReportDateTime>2020-11-21T02:33:10+09:00",
    "<ReportDateTime>2020-11-21T02:43:10+09:00",
  )
  .replace("<Serial>1</Serial>", "<Serial>2</Serial>");
const lpCancel = lpLater
  .replace(
    "<ReportDateTime>2020-11-21T02:43:10+09:00",
    "<ReportDateTime>2020-11-21T02:53:10+09:00",
  )
  .replace("<InfoType>発表</InfoType>", "<InfoType>取消</InfoType>")
  .replace(/<Body[\s\S]*<\/Body>/, "<Body></Body>");
const lpStep = (text: string, key: string): Step => ({
  kind: "jma",
  key,
  code: "VXSE62",
  text,
});

// --- 場面 ---

const cases: Record<string, unknown> = {};

// 気象庁の XML の全部 (地震火山と気象をそれぞれ、受ける種別だけ。ファイル名の順)
const dir = join(import.meta.dir, "..", "..", "..", "tests", "fixtures", "jma");
const files = readdirSync(dir)
  .filter((f) => f.endsWith(".xml") && f !== "made-feed.xml")
  .sort();
cases["jma-all"] = run(
  files.filter((f) => WANTED_CODES.has(codeOf(f))).map(jma),
);
cases["weather-all"] = run(
  files.filter((f) => WEATHER_CODES.has(codeOf(f))).map(weather),
);
// 解説の情報も 3 日の窓に入る時刻で
cases["weather-all-2025-07"] = run(
  files.filter((f) => WEATHER_CODES.has(codeOf(f))).map(weather),
  "2025-07-01T00:00:00.000Z",
);
cases["weather-all-reversed"] = run(
  files
    .filter((f) => WEATHER_CODES.has(codeOf(f)))
    .reverse()
    .map(weather),
);

// 海外の地震
const emsc = fixture("emsc/made-messages.jsonl").trim().split("\n");
cases["foreign-all"] = run([
  { kind: "usgs", file: "usgs/4.5_day.geojson" },
  ...emsc.map((text) => ({ kind: "emsc", text })),
  { kind: "geonet", file: "geonet/quake-mmi4.json" },
  { kind: "cwa", file: "cwa/made-E-A0015-001.json" },
  // 同じ発表をもう一度 (中身が変わらなければイベントは出ない)
  { kind: "usgs", file: "usgs/4.5_day.geojson" },
]);

// tests/store.test.ts の場面
cases["eew/serial"] = run([
  wolfx(forecast),
  wolfx(warning),
  p2p(p2pWarning, "p2p-1"),
  p2p(p2pWarning2, "p2p-2"),
]);
cases["eew/wolfx-then-p2p"] = run([wolfx(warning), p2p(p2pWarning2, "p2p-2")]);
cases["eew/twice"] = run([wolfx(warning), wolfx(warning)]);
cases["eew/reverse"] = run([wolfx(warning), wolfx(forecast)]);
cases["eew/warning-stays"] = run([
  wolfx(warning),
  wolfx({ ...forecast, Serial: 3 }),
]);
cases["eew/cancel"] = run([
  wolfx(warning),
  wolfx({ ...warning, Serial: 3, isCancel: true }),
  wolfx({ ...warning, Serial: 4 }),
]);
cases["eew/training"] = run([
  wolfx(forecast),
  wolfx({ ...warning, Serial: 5, isTraining: true }),
]);

cases["quake/scale-then-hypo"] = run([
  jma("32-35_01_01_100806_VXSE51.xml"),
  jma("32-35_03_02_240613_VXSE61.xml"),
]);
cases["quake/cancel"] = run(
  [
    jma("32-35_06_01_240613_VXSE52.xml"),
    jma("32-35_06_04_240613_VXSE53.xml"),
    jma("32-35_06_02_100915_VXSE52.xml"),
    jma("32-35_06_06_100915_VXSE53.xml"),
  ],
  NOW,
  true,
);
cases["quake/p2p-then-xml"] = run([p2pIwate(), xml()], NOW, true);
const orders: [string, (() => Step)[]][] = [
  ["wolfx-p2p-xml", [wolfxIwate, p2pIwate, xml]],
  ["wolfx-xml-p2p", [wolfxIwate, xml, p2pIwate]],
  ["p2p-wolfx-xml", [p2pIwate, wolfxIwate, xml]],
  ["p2p-xml-wolfx", [p2pIwate, xml, wolfxIwate]],
  ["xml-wolfx-p2p", [xml, wolfxIwate, p2pIwate]],
  ["xml-p2p-wolfx", [xml, p2pIwate, wolfxIwate]],
];
for (const [name, steps] of orders)
  cases[`quake/order/${name}`] = run(
    steps.map((s) => s()),
    NOW,
    true,
  );
cases["quake/wolfx-p2p-wolfx-xml"] = run(
  [
    wolfxIwate("7.0"),
    p2pIwate(),
    wolfxIwate("7.1", "2008-06-14T08:54:00+09:00"),
    xml(),
    wolfxIwate("7.1", "2008-06-14T08:54:00+09:00"),
  ],
  NOW,
  true,
);
cases["quake/scale-only/p2p-wolfx-xml"] = run(
  [p2pScaleOnly(), wolfxIwate(), xml()],
  NOW,
  true,
);
cases["quake/scale-only/wolfx-p2p-xml"] = run(
  [wolfxIwate(), p2pScaleOnly(), xml()],
  NOW,
  true,
);
cases["quake/p2p-hypo"] = run([wolfxIwate("7.1"), p2pIwate()]);
cases["quake/training"] = run([jma("32-35_01_03_240613_VXSE53.xml")]);

cases["tsunami/41-52-41"] = run([
  jma("32-39_11_02_250206_VTSE41.xml"),
  jma("61_11_01_250206_VTSE52.xml"),
  jma("32-39_11_13_250206_VTSE41.xml"),
]);
cases["tsunami/p2p-xml-p2p"] = run([
  p2pTsunami("2011/03/11 14:49:30", "p2p-t1"),
  jma("32-39_11_02_250206_VTSE41.xml"),
  p2pTsunami("2011/03/11 15:00:00", "p2p-t2"),
]);
cases["tsunami/wolfx-xml-wolfx"] = run([
  wolfxTsunami(),
  jma("32-39_11_02_250206_VTSE41.xml"),
  wolfxTsunami({
    report: { ...tsunamiReport, id: "later", time: "2011-03-11T06:00:00.000Z" },
  }),
]);
const iwateForecast = [
  { code: "210", name: "岩手県", level: "forecast", kind: "71" },
];
cases["tsunami/wolfx-resend"] = run([
  wolfxTsunami(),
  wolfxTsunami({ areas: iwateForecast }),
  wolfxTsunami({
    report: { ...tsunamiReport, id: "newer", time: "2011-03-11T06:00:00.000Z" },
    areas: iwateForecast,
  }),
]);
cases["tsunami/wolfx-then-p2p"] = run([
  wolfxTsunami(),
  p2pTsunami("2011/03/11 14:49:00", "p2p-w1"),
]);
cases["tsunami/p2p-then-wolfx"] = run([
  p2pTsunami("2011/03/11 14:49:00", "p2p-w2"),
  wolfxTsunami(),
]);
cases["tsunami/2-days"] = run([
  p2pTsunami("2011/03/11 03:00:00", "p2p-t1"),
  p2pTsunami("2011/03/13 06:00:00", "p2p-t2"),
  p2pTsunami("2011/03/13 07:00:00", "p2p-t3"),
]);
cases["tsunami/cancel"] = run([jma("38-39_03_01_210805_VTSE41.xml")]);

cases["advisory/kinds"] = run([
  jma("74_01_01_200512_VYSE50.xml"),
  jma("42_01_01_100514_VZSE40.xml"),
]);
cases["advisory/wolfx-then-xml"] = run([
  specialFirst(),
  jma("74_01_01_200512_VYSE50.xml"),
  specialFirst("again"),
]);
cases["advisory/xml-then-wolfx"] = run([
  jma("74_01_01_200512_VYSE50.xml"),
  specialFirst(),
]);
cases["advisory/special-all"] = run([special()]);

cases["events/seq"] = run([
  jma("32-35_01_01_100806_VXSE51.xml"),
  jma("32-35_03_02_240613_VXSE61.xml"),
  jma("74_01_01_200512_VYSE50.xml"),
]);
cases["longperiod/replace-cancel"] = run([
  lpStep(lp, "a"),
  lpStep(lpLater, "b"),
  lpStep(lp, "c"),
  lpStep(lpCancel, "d"),
]);

// 訂正と取消 (電文の InfoType を書き換えた作り物)
const patched = (
  kind: "jma" | "weather",
  file: string,
  infoType: string,
  key: string,
): Step => ({
  kind,
  key,
  code: codeOf(file),
  text: fixture(`jma/${file}`).replace(
    /<InfoType>発表<\/InfoType>/,
    `<InfoType>${infoType}</InfoType>`,
  ),
});
const fixes = (kind: "jma" | "weather", file: string) => [
  (kind === "jma" ? jma : weather)(file),
  patched(kind, file, "訂正", "fix-1"),
  patched(kind, file, "訂正", "fix-2"),
  patched(kind, file, "取消", "cancel-1"),
  patched(kind, file, "取消", "cancel-2"),
];
cases["fix/warning"] = run(fixes("weather", "15_17_01_251222_VPWW55.xml"));
cases["fix/bosai"] = run(fixes("weather", "82_01_02_250630_VPBS50.xml"));
cases["fix/tornado"] = run(fixes("weather", "57_03_01_240401_VPFT50.xml"));
cases["fix/volcano"] = run(fixes("jma", "45_01_01_200522_VFVO50.xml"));
cases["fix/ash"] = run(fixes("jma", "66_01_02_210514_VFVO54.xml"));

writeGolden("store", cases);
