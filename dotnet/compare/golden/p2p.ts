// P2P地震情報と Wolfx の読み手の golden (tests/fixtures/p2p・wolfx と、tests/p2p-wolfx.test.ts が組み立てる入力)
import { parseP2p } from "../../../src/lib/server/sources/p2p-json.ts";
import {
  parseWolfx,
  parseWolfxEqlist,
  parseWolfxSpecialEq,
  parseWolfxTsunami,
  wolfxShindo,
} from "../../../src/lib/server/sources/wolfx-json.ts";

import { fixture, writeGolden } from "./write.ts";

type J = Record<string, unknown>;
const json = (path: string) => JSON.parse(fixture(path)) as J;
const AT = "2008-06-14T08:55:00.000Z";

/** 入力と、Bun 版の出力 (.NET の試験は input を C# の読み手に読ませて output と比べる) */
const cases: Record<string, { input: unknown; output: unknown; at?: string }> =
  {};
const p2p = (name: string, input: unknown) => {
  cases[`p2p/${name}`] = { input, output: parseP2p(input) };
};
const wolfx = (name: string, input: unknown) => {
  cases[`wolfx/${name}`] = { input, output: parseWolfx(input) };
};
const eqlist = (name: string, input: unknown, at = AT) => {
  cases[`eqlist/${name}`] = { input, at, output: parseWolfxEqlist(input, at) };
};
const special = (name: string, input: unknown) => {
  cases[`special/${name}`] = { input, output: parseWolfxSpecialEq(input) };
};
const tsunami = (name: string, input: unknown) => {
  cases[`tsunami/${name}`] = { input, output: parseWolfxTsunami(input) };
};

// P2P
const s551 = json("p2p/spec-551.json");
const s552 = json("p2p/spec-552.json");
const s556 = json("p2p/spec-556.json");
p2p("spec-551", s551);
p2p("spec-552", s552);
p2p("spec-556", s556);
p2p("551-no-hypocenter", {
  ...s551,
  issue: { ...(s551.issue as J), type: "ScalePrompt" },
  earthquake: {
    ...(s551.earthquake as J),
    maxScale: 45,
    hypocenter: {
      name: "",
      latitude: -200,
      longitude: -200,
      depth: -1,
      magnitude: -1,
    },
  },
  points: [{ addr: "沖縄本島地方", isArea: true, pref: "沖縄県", scale: 46 }],
});
p2p("552-cancelled", { ...s552, cancelled: true });
const area = (name: string, scaleFrom: number, scaleTo: number) => ({
  pref: "北海道道北",
  name,
  scaleFrom,
  scaleTo,
  kindCode: "10",
  arrivalTime: null,
});
p2p("556-predicted", {
  ...s556,
  areas: [
    area("宗谷地方北部", 40, 45),
    area("上川地方北部", 55, 99),
    area("留萌地方中北部", -1, 50),
    area("網走地方", 45, -1),
    area("上川地方中部", 0, 0),
  ],
});
p2p("556-no-areas", { ...s556, areas: [] });
p2p("556-assumed", {
  ...s556,
  earthquake: { ...(s556.earthquake as J), condition: "仮定震源要素" },
});
p2p("556-test", { ...s556, test: true });
p2p("556-serial-number", {
  ...s556,
  issue: { ...(s556.issue as J), serial: 3 },
});
p2p("556-no-serial", {
  ...s556,
  issue: { ...(s556.issue as J), serial: undefined },
});
p2p("561", { id: "x", code: 561, area: 250 });
p2p("554", { id: "x", code: 554, type: "Full" });
p2p("code-string", { ...s551, code: "551" });

// Wolfx の緊急地震速報
const forecast = json("wolfx/made-forecast.json");
const warning = json("wolfx/made-warning.json");
wolfx("made-heartbeat", json("wolfx/made-heartbeat.json"));
wolfx("made-forecast", forecast);
wolfx("made-warning", warning);
wolfx("predicted", {
  ...warning,
  MaxIntensity: "６強以上",
  WarnArea: [
    { Chiiki: "A", Shindo1: "6強以上", Shindo2: "6強", Type: "警報" },
    { Chiiki: "B", Shindo1: "5弱", Shindo2: "5弱", Type: "警報" },
    { Chiiki: "C", Shindo1: "4", Shindo2: "不明", Type: "予報" },
    { Chiiki: "D", Shindo1: "不明", Shindo2: "不明", Type: "予報" },
  ],
});
wolfx("max-unknown", { ...forecast, MaxIntensity: "不明" });
wolfx("english-types", {
  ...warning,
  WarnArea: (warning.WarnArea as J[]).map((a) => ({
    ...a,
    Type: a.Type === "警報" ? "Warning" : "Forecast",
  })),
});
wolfx("forecast-area", {
  ...forecast,
  WarnArea: [
    { Chiiki: "宗谷地方北部", Shindo1: "4", Shindo2: "3", Type: "予報" },
  ],
});
wolfx("level", {
  ...forecast,
  CodeType: "最大予測震度のみの緊急地震速報",
  Hypocenter: "九州地方",
  Magnitude: 0,
  Magunitude: 0,
  Depth: 10,
  isAssumption: false,
});
wolfx("assumed", {
  ...forecast,
  isAssumption: true,
  Magnitude: 1.0,
  Magunitude: 1.0,
});
wolfx("m0", { ...forecast, Magnitude: 0, Magunitude: 0 });
wolfx("training-cancel", { ...warning, isTraining: true, isCancel: true });
wolfx("sc_eew", { type: "sc_eew", ID: 1 });
wolfx("no-type", (({ type: _, ...rest }) => rest)(forecast));
wolfx("issue-training", { ...forecast, Issue: { Status: "訓練" } });

// 地震情報の一覧
const list = json("wolfx/made-eqlist.json");
eqlist("made-eqlist", list);
eqlist("made-eqlist-later", list, "2008-06-14T09:00:00.000Z");
eqlist("magnitude-changed", {
  ...list,
  No1: { ...(list.No1 as J), magnitude: "7.2" },
});
eqlist("no-time", { type: "jma_eqlist", No1: { Title: "震度速報" } });
eqlist("odd-values", {
  type: "jma_eqlist",
  No3: {
    Title: "震源に関する情報",
    time: "2008/06/14 08:43",
    location: "沖合",
    magnitude: 6.5,
    shindo: "５－",
    depth: "ごく浅い",
    latitude: "３９.０",
    longitude: "-140.9",
    info: '改行\nと"引用"',
  },
  No4: {
    Title: "知らない見出し",
    time_full: "2008/06/14 07:00:00",
    location: "陸",
    magnitude: null,
    shindo: "6強",
    depth: " 40 KM ",
    latitude: "1e3",
    longitude: "140",
  },
});

// 南海トラフ地震臨時情報など
const sp = json("wolfx/made-special-eq.json");
const [r0] = sp.reports as J[];
special("made-special-eq", sp);
special("cancelled", {
  reports: [
    { ...r0, status: "cancelled", notice: "先ほどの情報を取り消します。" },
  ],
});
special("corrected", { reports: [{ ...r0, status: "corrected" }] });
special("training", {
  reports: [{ ...r0, title: "南海トラフ地震臨時情報（訓練）" }],
});
special("no-time", { reports: [{ ...r0, time: null }] });

// 津波
const ts = json("wolfx/made-tsunami.json");
const report = ts.report as J;
tsunami("made-tsunami", ts);
tsunami("wolfx-state", {
  ...ts,
  status: "unknown",
  trusted: false,
  validUntil: "2011-03-11T05:52:29.000Z",
  md5: "other",
});
tsunami("expired", { ...ts, status: "expired", areas: [] });
tsunami("cancelled", {
  ...ts,
  report: { ...report, status: "cancelled", time: "2011-03-11T05:55:00.000Z" },
  areas: [],
});
tsunami("vtse51", { ...ts, report: { ...report, product: "VTSE51" } });
tsunami("no-report", { status: "uninitialized", report: null, areas: [] });
tsunami("unknown-kind", {
  ...ts,
  report: { ...report, title: "津波予報（訓練）" },
  areas: [
    {
      code: "100",
      name: "北海道太平洋沿岸東部",
      level: "forecast",
      kind: "99",
    },
  ],
});

// 震度の書き方の揺れ
const shindo: Record<string, unknown> = {};
for (const s of [
  "5弱",
  "５－",
  "6強",
  "5+",
  "不明",
  "",
  " ７ ",
  "5ー",
  "5−",
  "0",
])
  shindo[s] = wolfxShindo(s) ?? null;

// P2P の Body (JSON.stringify(JSON.parse(text)))。数・文字の逃がし方・鍵の並びを JS と揃える
const bodyText = `{"b":1,"10":2,"2":3,"a":[1.0,1e21,1e-7,123456789012345680000,0.1,-0,5e-324,1.5e300],"s":"\\u3042\\u0001\\n\\"\\\\\\/\\ud800","b":4}`;
const body = { input: bodyText, output: JSON.stringify(JSON.parse(bodyText)) };

// Bun.hash (鍵の要約)。長さの境目 (≦3・≦16・48 の倍数の前後) を通る
const hash: Record<string, string> = {};
for (const n of [
  0, 1, 3, 4, 7, 8, 15, 16, 17, 31, 32, 33, 47, 48, 49, 95, 96, 97, 100, 300,
]) {
  const s = "あa0".repeat(n).slice(0, n);
  hash[s] = Bun.hash(s).toString(16);
}

writeGolden("p2p", { ...cases, shindo, body, hash });
