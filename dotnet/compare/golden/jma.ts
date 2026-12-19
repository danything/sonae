// 気象庁防災情報 XML の読み手 (jma-xml.ts・jma-weather.ts・jma-typhoon.ts) の golden。
// tests/fixtures/jma の全部の電文を parseJmaXml と parseWeatherXml の両方に読ませ、フィードの読み (parseFeed) も書く
import { readdirSync } from "node:fs";
import { join } from "node:path";

import { parseWeatherXml } from "../../../src/lib/server/sources/jma-weather.ts";
import {
  parseFeed,
  parseJmaXml,
} from "../../../src/lib/server/sources/jma-xml.ts";
import { fixture, writeGolden } from "./write.ts";

/** 種別をファイル名から取る (tests/helpers.ts の codeOf)。サンプルの VXKOii はフィードでは VXKO50〜89 の 1 つ */
const codeOf = (file: string) =>
  file.includes("VXKOii")
    ? "VXKO53"
    : (/_([A-Z]{4}\d{2})\.xml$/.exec(file)?.[1] ?? "");

const run = (f: () => unknown) => {
  try {
    return f();
  } catch (e) {
    return { error: String(e) };
  }
};

const cases: Record<string, unknown> = {};
const dir = join(import.meta.dir, "..", "..", "..", "tests", "fixtures", "jma");
for (const file of readdirSync(dir).sort()) {
  if (!file.endsWith(".xml") || file === "made-feed.xml") continue;
  const xml = fixture(`jma/${file}`);
  cases[`jma/${file}`] = run(() => parseJmaXml(xml, codeOf(file)));
  cases[`weather/${file}`] = run(() => parseWeatherXml(xml, codeOf(file)));
}

// 試験が作る入力
cases["typhoonprob"] = parseWeatherXml(
  fixture("jma/made-76_01_01_200630_VPTA50-4areas.xml"),
  "VPTA50",
);
const SAKI = fixture("jma/69_01_01_241031_VPFW60.xml");
cases["outlook-url"] = parseWeatherXml(
  SAKI,
  "VPFW60",
  "https://example.invalid/data/20241014020000_0_VPFW60_370000.xml",
);
const lp = fixture("jma/78_01_01_240613_VXSE62.xml");
cases["longperiod-foreign-url"] = parseJmaXml(
  lp.replace(/<URI>[^<]*<\/URI>/, "<URI>https://example.com/x</URI>"),
  "VXSE62",
);
cases["warning-special"] = parseWeatherXml(
  fixture("jma/15_17_01_251222_VPWW55.xml").replace(
    /<Name>レベル３大雨警報<\/Name>\s*<Code>03<\/Code>/g,
    "<Name>レベル５大雨特別警報</Name><Code>33</Code>",
  ),
  "VPWW55",
);
cases["ash-cancel"] = parseJmaXml(
  fixture("jma/66_01_02_210514_VFVO54.xml")
    .replace(
      /<Name>やや多量の降灰<\/Name>(\s*)<Code>72<\/Code>/g,
      "<Name>多量の降灰</Name>$1<Code>73</Code>",
    )
    .replace("<InfoType>発表</InfoType>", "<InfoType>取消</InfoType>"),
  "VFVO54",
);
cases["empty-report"] = parseJmaXml(
  "<Report><Control><Status>通常</Status></Control><Head><ReportDateTime>2008-06-14T08:00:00+09:00</ReportDateTime></Head></Report>",
  "VXSE53",
);
cases["no-report"] = run(() => parseJmaXml("<Feed/>", "VXSE53"));
cases["no-time"] = run(() =>
  parseWeatherXml("<Report><Head/></Report>", "VPOA50"),
);
// 空白・CDATA・実体・属性つきの文字 (Bun.XML の compact の形に寄せる所)
cases["text-shapes"] = parseJmaXml(
  `<?xml version="1.0"?>
<Report xmlns="urn:x" xmlns:jmx_eb="urn:eb">
  <Control><Status> 通常 </Status></Control>
  <Head>
    <Title>  地震・津波に関するお知らせ  </Title>
    <ReportDateTime>2010-05-14T10:00:00+09:00</ReportDateTime>
    <EventID>  </EventID>
    <Headline><Text><![CDATA[  見出し&lt;  ]]></Text></Headline>
  </Head>
  <Body>
    <Text type="本文">
  一行目&amp;
  二行目
</Text>
  </Body>
</Report>`,
  "VZSE40",
);

cases["feed/made-feed.xml"] = parseFeed(fixture("jma/made-feed.xml"));
cases["feed/inline"] = parseFeed(
  `<?xml version="1.0" encoding="utf-8"?><feed xmlns="http://www.w3.org/2005/Atom">
<entry><title>a</title><id>urn:1</id><updated>2026-11-21T00:00:00Z</updated><link type="application/xml" href="https://example.invalid/data/20241014020000_0_VPFW60_370000.xml"/></entry>
<entry><title>b</title><id>urn:2</id><link href="https://example.invalid/x.xml"/><link href="https://example.invalid/y_VXSE53_z.xml"/></entry>
<entry><title>c</title><id> urn:3 </id></entry>
<entry><title>d</title></entry>
</feed>`,
);

writeGolden("jma", cases);
