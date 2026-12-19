// 海外の地震と国際津波の読み手 (usgs・emsc・geonet・cwa・ptwc・jma-bosai) の golden。
// .NET の試験 (ForeignGoldenTests.cs) が同じ入力を C# の読み手に読ませて比べる
import {
  cwaLink,
  cwaTime,
  parseCwa,
} from "../../../src/lib/server/sources/cwa.ts";
import { parseEmsc } from "../../../src/lib/server/sources/emsc.ts";
import { parseGeonet } from "../../../src/lib/server/sources/geonet.ts";
import {
  bosaiTsunamiAdvisory,
  parseBosaiTsunamiList,
} from "../../../src/lib/server/sources/jma-bosai.ts";
import { parsePtwc } from "../../../src/lib/server/sources/ptwc.ts";
import { parseUsgs } from "../../../src/lib/server/sources/usgs.ts";
import { fixture, writeGolden } from "./write.ts";

const USGS = fixture("usgs/4.5_day.geojson");
const quarry = JSON.parse(USGS);
quarry.features[0].properties.type = "quarry blast";

const emsc = fixture("emsc/made-messages.jsonl").trim().split("\n");
const noUpdate = JSON.parse(emsc[0] ?? "");
delete noUpdate.data.properties.lastupdate;
const noUpdateFixed = structuredClone(noUpdate);
noUpdateFixed.action = "update";
noUpdateFixed.data.properties.mag = 5.2;
// 数を文字で書いたもの・深さが負・地域が無いもの
const textual = JSON.parse(emsc[0] ?? "");
Object.assign(textual.data.properties, {
  lat: " -1.5e0 ",
  lon: "0x10",
  depth: -7.25,
  mag: "4.50",
  flynn_region: "  ",
  unid: "a/b",
  lastupdate: "壊れた",
});

const PTWC = fixture("ptwc/PHEBAtom.xml");
const ptwcEntry = (link: string, title: string) =>
  `<feed><title>T</title><entry><id>urn:uuid:x</id><updated>2026-11-13T16:43:19Z</updated><title>${title}</title>${link}</entry></feed>`;

const LIST = fixture("jma-bosai/list.json");
const WEPA = fixture("jma-bosai/20261025022014_0_WEPA40_RJTD.txt");
const list = parseBosaiTsunamiList(LIST);
const first = list[0];
if (!first) throw new Error("一覧が空");

const geonet = JSON.parse(fixture("geonet/quake-mmi4.json"));
// M の丸めと鍵の小数 (toFixed) の境目
const geonetEdge = structuredClone(geonet);
for (const [i, f] of geonetEdge.features.entries()) {
  f.properties.magnitude = [4.25, 4.35, 0.05][i];
  f.properties.quality = "best";
  f.geometry.coordinates[1] = [-42.125, 1e-7, -0.001][i];
}

writeGolden("foreign", {
  "usgs/day": parseUsgs(USGS),
  "usgs/quarry": parseUsgs(JSON.stringify(quarry)),
  "emsc/0": parseEmsc(emsc[0] ?? ""),
  "emsc/1": parseEmsc(emsc[1] ?? ""),
  "emsc/2": parseEmsc(emsc[2] ?? ""),
  "emsc/delete": parseEmsc('{"action":"delete"}'),
  "emsc/no-lastupdate": parseEmsc(JSON.stringify(noUpdate)),
  "emsc/no-lastupdate-fixed": parseEmsc(JSON.stringify(noUpdateFixed)),
  "emsc/textual": parseEmsc(JSON.stringify(textual)),
  "geonet/mmi4": parseGeonet(fixture("geonet/quake-mmi4.json")),
  "geonet/edge": parseGeonet(JSON.stringify(geonetEdge)),
  "cwa/made": parseCwa(fixture("cwa/made-E-A0015-001.json")),
  "cwa/time": [
    "2026-11-13 10:20:30",
    "2026-11-13T10:20:30+08:00",
    "2026-11-13 10:20:30Z",
    "2026-11-13 10:20:30.5+0900",
    "不明",
  ].map((s) => cwaTime(s) ?? null),
  "cwa/link": [
    "https://scweb.cwa.gov.tw/zh-tw/earthquake/",
    "https://cwa.gov.tw/",
    "https://evilcwa.gov.tw/",
    "http://www.cwa.gov.tw/",
    "https://cwa.gov.tw.example/",
  ].map(cwaLink),
  "ptwc/feed": parsePtwc(PTWC),
  "ptwc/empty": parsePtwc("<feed><title>x</title></feed>"),
  "ptwc/evil": parsePtwc(
    PTWC.replaceAll(
      "https://www.tsunami.gov/events/PHEB/2026/11/13/26317050/1/WECA42/WECA42.txt",
      "javascript:alert(1)",
    ),
  ),
  "ptwc/http-entities": parsePtwc(
    ptwcEntry(
      '<link href="http://www.tsunami.gov/a.txt" rel="alternate"/>',
      "A &amp; B &#x41;&#66; <b>C</b>",
    ),
  ),
  "jma-bosai/list": list,
  "jma-bosai/advisory": bosaiTsunamiAdvisory(first, WEPA),
  // 一覧のどの項目も同じ本文で (緯度経度・深さ・M の書き方)
  "jma-bosai/advisories": list.map((i) => bosaiTsunamiAdvisory(i, WEPA)),
  "jma-bosai/bare": bosaiTsunamiAdvisory(
    {
      time: "2026-11-01T00:00:00Z",
      fname: "20261301000000_0_WEPA40_RJTD.txt",
      depth: 10.5,
      mag: 6.25,
      lat: "-13.8",
      lon: "-170.1",
    },
    "\r\nTSUNAMI MESSAGE\r\n\r\nEVALUATION\r\n\r\n  NO THREAT  \r\n",
  ),
  "jma-bosai/bad-list": parseBosaiTsunamiList(
    '[{"fname":"../../etc/passwd","time":"x"},{"fname":"20261025022014_10_WEPA40_RJTD.txt","time":"2026-10-25T02:20:00Z"},{"fname":"20261025022014_1_WEPA40_RJTD.txt","time":"2026-10-25T02:20:00Z","epicenter":{"lat":1},"depth":"5"}]',
  ),
});
