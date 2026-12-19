// 災害時の通行止め (roads.ts・road-discover.ts) と YouTube のライブカメラ (youtube.ts の usable) の読み手の golden
// (tests/fixtures/roads と、tests/roads.test.ts・road-discover.test.ts・livecams.test.ts が組み立てる入力)
import { LIVECAMS } from "../../../src/lib/map/livecams.ts";
import {
  DISCOVERED_GEOJSON,
  disasterSlugs,
  readDisasterMap,
  roadDiscoverOn,
} from "../../../src/lib/server/sources/road-discover.ts";
import {
  parseRoads,
  roadUrlProblem,
  roadUrls,
} from "../../../src/lib/server/sources/roads.ts";
import {
  usable,
  type YtVideo,
} from "../../../src/lib/server/sources/youtube.ts";

import { fixture, writeGolden } from "./write.ts";

const UPDATED = "2026-07-31T07:00:00.000Z";

/** 入力と、Bun 版の出力 (.NET の試験は input を C# の読み手に読ませて output と比べる)。例外は { error: true } */
const cases: Record<string, { input: unknown; output: unknown }> = {};
const tryRun = (f: () => unknown) => {
  try {
    return f() ?? null;
  } catch {
    return { error: true };
  }
};

// 通れるマップの GeoJSON
const roads = (name: string, text: string) => {
  cases[`roads/${name}`] = {
    input: text,
    output: tryRun(() => parseRoads(text, UPDATED)),
  };
};
const fc = (features: unknown[]) =>
  JSON.stringify({ type: "FeatureCollection", features });
const line = (
  properties: unknown,
  coordinates: unknown = [
    [139.1, 35.1],
    [139.2, 35.2],
  ],
) => ({
  type: "Feature",
  properties,
  geometry: { type: "LineString", coordinates },
});
roads("dourokisei", fixture("roads/dourokisei.geojson"));
roads("etc", fixture("roads/ETC2.0_speed_data.geojson"));
roads(
  "bom-multi",
  `﻿${fc([
    {
      type: "Feature",
      properties: {
        路線名: "国道1号",
        規制内容: "全面通行止め",
        _color: "#ff0000",
      },
      geometry: {
        type: "MultiLineString",
        coordinates: [
          [
            [139.123456789, 35.1],
            [139.2, 35.2],
          ],
          [[139.3, 35.3]],
          "x",
          [
            [139.4, 35.4, 12],
            [139.5, 35.5],
            [139, "a"],
          ],
        ],
      },
    },
  ])}`,
);
roads("empty-object", "{}");
// properties が文字だと `in` が投げる
roads("properties-string", fc([line("文字")]));
roads("properties-number", fc([line(5)]));
roads("properties-array", fc([line([1]), line({ 0: 1 })]));
roads("properties-bool", fc([line(true)]));
roads("not-json", "<html>");
roads("null", "null");
roads("features-object", `{"features":{}}`);
roads(
  "edge",
  fc([
    null,
    1,
    [],
    { type: "Feature" },
    line({ 規制内容: "全面通行止め" }, [[139, 35]]),
    line({ 規制内容: "全面通行止め" }, [
      [139, 35],
      [Number.NaN, 1],
      [-0.000001, -0.000004],
      [1e-6, 2.5e-5],
    ]),
    {
      type: "Feature",
      properties: { 規制内容: "全面通行止め" },
      geometry: { type: "MultiLineString", coordinates: [[[1, 2]]] },
    },
    {
      type: "Feature",
      properties: { 規制内容: "全面通行止め" },
      geometry: { type: "Point", coordinates: [1, 2] },
    },
    // 区間・路線・延長の書き方
    line({
      道路種別: " 国道 ",
      規制開始_内容: "　全面通行止　",
      始点: "A",
      終点: "A",
      規制延長_Km: " 1.50 ",
      延長_Km: 3,
      規制理由: "  ",
      規制開始_日時: 20260728,
    }),
    line({ 規制内容: "全面通行止め", 始点住所: "八代市宮地町", 終点: "B" }),
    line({ 規制内容: "全面通行止め", 終点住所: "八代市泉町" }),
    line({ 規制内容: "全面通行止め", 県名: "熊本県", 市町村名: 12 }),
    line({
      規制内容: "全面通行止め",
      市町村名: "八代市",
      延長_Km: "abc",
      規制延長_Km: "",
    }),
    line({
      規制内容: "全面通行止め",
      延長_Km: "0x10",
      路線名: Number.POSITIVE_INFINITY,
    }),
    line({ 規制内容: "全面通行止め", 延長_Km: "1e3", 路線名: 1.5 }),
    // 採らない規制
    line({ 規制内容: "片側交互通行" }),
    line({ 規制内容: "全面通行止め解除" }),
    line({ 規制内容: "全面通行止め", 規制解除_日時: "2026/7/30" }),
    line({ 規制内容: "全面通行止め", _color: "#a0a0a0" }),
    line({ 規制内容: "全面通行止め", _color: "#8f8f8f" }),
    line({ 規制内容: "全面通行止め", _color: "a0a0b5" }),
    line({ 規制内容: "全面通行止め", _color: "#a0a0b0" }),
    line({ 規制種別: "災害" }),
    line({ 路線名: null }),
    // 速度の色
    line({ _color: "#0000FF" }),
    line({ _color: "#ff9900" }),
    line({ _color: "#5f00a1" }),
    line({ _color: "#c1d05f" }),
    line({ _color: "#c161cf" }),
    line({ _color: "#808080" }),
    line({ _color: "#ff99" }),
    line({ _color: 255 }),
    line({}),

    line(null),
  ]),
);

// 道路局のトップページ
const slugs = (name: string, html: string) => {
  cases[`slugs/${name}`] = {
    input: html,
    output: tryRun(() => disasterSlugs(html)),
  };
};
slugs("index", fixture("roads/road-index.html"));
slugs(
  "links",
  `<title>道路 - 国土交通省</title>
      <a href="http://www.mlit.go.jp/road/saigai/r9a/">a</a>
      <a href="/road/saigai/r9b/index.html?x=1#y">b</a>
      <a href="https://www.mlit.go.jp/road/saigai/test/index.html">試し</a>
      <a href="https://www.qsr.mlit.go.jp/road/saigai/r9c/">地方整備局</a>
      <a href="https://www.mlit.go.jp/road/saigai/R9D/">大文字</a>
      <a href="https://www.mlit.go.jp/road/saigai/r9a/map/map.html">地図</a>
      <a href="https://www.mlit.go.jp/road/saigai/r9a/">重なり</a>`,
);
slugs(
  "edge",
  `<TITLE>x</TITLE><title>国土交通省 道路局</title><title>道路局 - 国土交通省</title>
      <a HREF = ' road/saigai/r9e/ '>相対</a>
      <a href="saigai/r9f/">相対 2</a>
      <a href="//www.mlit.go.jp/road/saigai/r9g/index.html">プロトコル相対</a>
      <a href="ftp://www.mlit.go.jp/road/saigai/r9h/">ftp</a>
      <a href="javascript:void(0)">js</a>
      <a href="https://WWW.MLIT.GO.JP/road/saigai/r9i/">大文字のホスト</a>
      <a href="https://www.mlit.go.jp:443/road/saigai/r9j/">ポート</a>
      <a href="https://www.mlit.go.jp/road/saigai/r9k/index.htm">htm</a>
      <a href="https://www.mlit.go.jp/road/saigai/r9_l-1/">記号</a>
      <a href="https://www.mlit.go.jp/road/saigai/r9m">末尾なし</a>
      <a href="https://www.mlit.go.jp/road/saigai/%72%39n/">逃がし</a>
      <a href="https://www.mlit.go.jp/road/./saigai/r9o/">点</a>
      <a href="https://u:p@www.mlit.go.jp/road/saigai/r9p/">利用者</a>
      <a href="https://[::1]/road/saigai/r9q/">壊れた</a>
      <a href=https://www.mlit.go.jp/road/saigai/r9r/>引用符なし</a>`,
);
slugs(
  "many",
  `<title>道路 - 国土交通省</title>${Array.from({ length: 12 }, (_, i) => `<a href="/road/saigai/s${i}/">${i}</a>`).join("")}`,
);
slugs(
  "none",
  `<title>道路 - 国土交通省</title><a href="/road/index.html">x</a>`,
);
slugs("no-title", "<html>メンテナンス中</html>");

// 地図のページ
const map = (name: string, html: string, slug: string) => {
  cases[`map/${name}`] = {
    input: { html, slug },
    output: tryRun(() => readDisasterMap(html, slug)),
  };
};
map("kumamoto", fixture("roads/kumamoto-map.html"), "r8kumamoto");
map(
  "shapes",
  `<title>道路：令和９年テスト豪雨　通れるマップ - 国土交通省</title><script>
      var a = './json/dourokisei.geojson';
      var b = './json/tukoujisseki.geojson';
      var c = './json/gsimap1.geojson';
      var d = 'https://example.com/road/saigai/x/map/json/dourokisei.geojson';
      var e = '../../r9z/map/json/dourokisei.geojson';
      var f = 'http://www.mlit.go.jp/road/saigai/r9x/map/json/dourokisei.geojson';
      var g = './json/ETC2.0_speed_data_2.geojson';
      var h = "./json/dourokisei.geojson";
      var i = './json/sub/dourokisei.geojson';
      var j = 'json/dourokiseiA-1.geojson';
      var k = '/road/saigai/r9x/map/json/ETC2.0_speed_data.geojson';
      var l = './json/dourokisei .geojson';
      var m = './json/dourokise%69.geojson';
      var n = './js%6Fn/ETC2.0_speed_data.geojson?v=%41';
    </script>`,
  "r9x",
);
map("empty", "<title></title>", "r9y");
map("no-title", "<p>x</p>", "r9y");
map(
  "titles",
  "<title> 道路 ： 災害 マップ  -  国土交通省 </title><title>2</title>",
  "r9w",
);
map("only-map", "<title>道路：通れるマップ - 国土交通省</title>", "r9v");
map("no-suffix", "<title>令和9年大雨</title>", "r9u");

// URL の登録
const problem: Record<string, unknown> = {};
for (const u of [
  "https://www.mlit.go.jp/road/saigai/r8kumamoto/map/json/dourokisei.geojson",
  "https://www.qsr.mlit.go.jp/x.geojson",
  "https://GO.JP/x",
  "https://www.MLIT.go.jp/x",
  "https://ago.jp/x",
  "https://go.jp.example.com/x",
  "http://www.mlit.go.jp/x",
  "https://example.com/x",
  "https://mlit.go.jp.example.com/x",
  "https://u:p@www.mlit.go.jp/x",
  "https://u@www.mlit.go.jp/x",
  "https://www.mlit.go.jp:8443/x",
  "HTTPS://www.mlit.go.jp/x",
  "x",
  "",
  "/road/index.html",
  "https://",
  "ftp://www.mlit.go.jp/x",
])
  problem[u] = roadUrlProblem(u) ?? null;

const kumamoto =
  "https://www.mlit.go.jp/road/saigai/r8kumamoto/map/json/dourokisei.geojson";
const etc =
  "https://www.mlit.go.jp/road/saigai/r8kumamoto/map/json/ETC2.0_speed_data.geojson";
const urls: Record<string, unknown> = {};
for (const env of [
  `${kumamoto}, ${etc}\n${kumamoto} http://x.go.jp/a`,
  "",
  " , ,\t",
  Array.from({ length: 12 }, (_, i) => `https://a${i}.go.jp/x`).join(","),
  `https://a.go.jp/x,https://a.go.jp/x\u3000https://b.go.jp/y`,
])
  urls[env] = roadUrls(env);

const discoverOn: Record<string, boolean> = {};
for (const env of ["", " OFF ", "off", "Off\n", "no", "0", "false"])
  discoverOn[env] = roadDiscoverOn(env);

const geojson: Record<string, boolean> = {};
for (const u of [
  kumamoto,
  etc,
  "https://www.mlit.go.jp/road/saigai/r8kumamoto/map/json/x/dourokisei.geojson",
  "https://www.mlit.go.jp/road/saigai/r8kumamoto/map/json/tukoujisseki.geojson",
  "https://www.mlit.go.jp/road/saigai/R8/map/json/dourokisei.geojson",
  "https://www.mlit.go.jp/road/saigai/r8/map/json/dourokisei.geojson\n",
  "http://www.mlit.go.jp/road/saigai/r8/map/json/dourokisei.geojson",
])
  geojson[u] = DISCOVERED_GEOJSON.test(u);

// YouTube の動画を出してよいか
const cam = LIVECAMS.find((c) => c.id === "oshima-motomachi");
if (!cam) throw new Error("表に元町港がありません");
const live = (id: unknown, over: Record<string, unknown> = {}) => ({
  id,
  snippet: {
    channelId: cam.channel,
    title: "元町港（大島）",
    liveBroadcastContent: "live",
  },
  status: { privacyStatus: "public", embeddable: true, madeForKids: false },
  ...over,
});
const snip = (o: Record<string, unknown>) => ({
  snippet: { ...live("x").snippet, ...o },
});
const videos: Record<string, unknown> = {
  live: live("wOvC84yodk4"),
  ended: live("wOvC84yodk4", snip({ liveBroadcastContent: "none" })),
  other: live("wOvC84yodk4", snip({ channelId: "UCxxxxxxxxxxxxxxxxxxxxxx" })),
  title: live("wOvC84yodk4", snip({ title: "三池港（三宅島）" })),
  "no-title": live("wOvC84yodk4", snip({ title: undefined })),
  unlisted: live("wOvC84yodk4", {
    status: { privacyStatus: "unlisted", embeddable: true },
  }),
  "no-embed": live("wOvC84yodk4", {
    status: { privacyStatus: "public", embeddable: false },
  }),
  "embed-text": live("wOvC84yodk4", {
    status: { privacyStatus: "public", embeddable: "true" },
  }),
  kids: live("wOvC84yodk4", {
    status: { privacyStatus: "public", embeddable: true, madeForKids: true },
  }),
  "kids-unknown": live("wOvC84yodk4", {
    status: { privacyStatus: "public", embeddable: true },
  }),
  "no-status": live("wOvC84yodk4", { status: undefined }),
  "no-snippet": live("wOvC84yodk4", { snippet: undefined }),
  bad: live("bad"),
  "id-number": live(12345678901),
  "id-12": live("wOvC84yodk4x"),
};
const usableCases: Record<string, unknown> = {};
for (const [name, v] of Object.entries(videos))
  usableCases[name] = { input: v, output: usable(v as YtVideo, cam) };

writeGolden("roads", {
  ...cases,
  problem,
  urls,
  discoverOn,
  geojson,
  usable: usableCases,
});
