import { describe, expect, test } from "bun:test";
import { readdirSync } from "node:fs";
import { join } from "node:path";

import { XML } from "bun";

import type { SonaeEvent } from "#lib/model.ts";
import {
  JMX_CODES,
  jmxToXml,
  parseAxisJmx,
} from "#lib/server/sources/axis-jmx.ts";
import { parseAxis } from "#lib/server/sources/axis-json.ts";
import { AXIS_SERVER_LIST, axisSource } from "#lib/server/sources/axis.ts";
import {
  parseWeatherXml,
  WEATHER_CODES,
} from "#lib/server/sources/jma-weather.ts";
import { parseJmaXml, WANTED_CODES } from "#lib/server/sources/jma-xml.ts";
import { jmaSource } from "#lib/server/sources/jma.ts";
import type { Incoming, SourceContext } from "#lib/server/sources/types.ts";

import {
  codeOf,
  FakeSocket,
  fixture,
  memoryStore,
  sourceContext,
} from "./helpers.ts";

const DATA = "https://www.data.jma.go.jp/developer/xml/data/";
const VXSE52_KEY = `${DATA}20080613234615_0_VXSE52_010000.xml`;
const VXSE52_XML = "32-35_06_01_240613_VXSE52.xml";

const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const untilAbort = (_ms: number, signal: AbortSignal) =>
  new Promise<void>((r) => {
    if (signal.aborted) return r();
    signal.addEventListener("abort", () => r(), { once: true });
  });
const b64 = (v: unknown) =>
  Buffer.from(JSON.stringify(v)).toString("base64url");
/** 有効期限が先の作り物の JWT (トークンを替えに行かない) */
const TOKEN = `${b64({ alg: "HS256" })}.${b64({ exp: Date.now() / 1000 + 30 * 86_400 })}.c2ln`;

/**
 * 気象庁 XML を、AXIS の `jmx-*` の `message` の形にした作り物 (試験のため)。AXIS の文書と公開されている受信の例で
 * 確かめた形に合わせる: 名前空間の前置きを落とし、属性は先頭が小文字のキー (`type` は `type_`)、属性のある要素の文字は
 * `valueOf_`、`uuid_` に電文のファイル名。並びにするかどうかは AXIS では型で決まるが、戻すときは区別しないので、
 * ここでは XML のとおり (幾つもあれば並び)
 */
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
function axisMessage(xml: string, uuid: string): Record<string, unknown> {
  const report = toAxis(XML.parse(xml).Report) as Record<string, unknown>;
  return { ...report, uuid_: uuid };
}

/** 気象庁の XML の試験の電文 (種別が名前から読めて、sonae が取るもの) */
const files = readdirSync(join(import.meta.dir, "fixtures", "jma")).filter(
  (f) =>
    !f.startsWith("made-") &&
    (WANTED_CODES.has(codeOf(f)) || WEATHER_CODES.has(codeOf(f))),
);

describe("AXIS の気象庁の電文を XML に戻す", () => {
  test.each(files)(
    "%s: 戻した XML を読むと、元の XML を読んだものと同じ",
    (file) => {
      const code = codeOf(file);
      const xml = fixture(`jma/${file}`);
      const parse = WANTED_CODES.has(code) ? parseJmaXml : parseWeatherXml;
      const back = jmxToXml(
        axisMessage(xml, `20260101000000_0_${code}_010000`),
        code,
      );
      expect(parse(back, code)).toEqual(parse(xml, code));
    },
  );

  test("AXIS の形 (空の並び・時刻の書き方・空の報数) の作り物を読むと、同じ電文の XML を読んだものと同じ", () => {
    const m = parseAxis(fixture("axis/made-jmx-VXSE52.json"));
    if (m.type !== "jmx" || m.message.type !== "jmx")
      throw new Error("気象庁の電文として読めなかった");
    expect(m.channel).toBe("jmx-seismology");
    expect(m.message).toMatchObject({
      source: "jma",
      key: VXSE52_KEY,
      code: "VXSE52",
    });
    const items = parseJmaXml(m.message.xml, "VXSE52");
    expect(items).toEqual(parseJmaXml(fixture(`jma/${VXSE52_XML}`), "VXSE52"));
    expect(items[0]).toMatchObject({
      type: "quake",
      eventId: "20080614084350",
      report: { magnitude: 7, hypocenter: { name: "岩手県内陸南部" } },
    });
  });

  test('文字の中の & < > " を戻す。属性の名前は type_ だけを戻す。null と空の並びは要素を出さない', () => {
    const xml = jmxToXml(
      {
        Control: { Title: "a&b" },
        Head: { Headline: { Text: "<x>", Information: [] } },
        Body: {
          Code: { type_: 'q"', valueOf_: "1" },
          Unit: { unit_: "x", valueOf_: "2" },
          Empty: null,
        },
      },
      "VXSE52",
    );
    expect(xml).toContain("<Title>a&amp;b</Title>");
    expect(xml).toContain("<Text>&lt;x&gt;</Text>");
    expect(xml).toContain('<Code type="q&quot;">1</Code>');
    expect(xml).toContain('<Unit unit_="x">2</Unit>');
    expect(xml).not.toContain("Empty");
    expect(xml).not.toContain("Information");
  });

  test("読むのは確かめた種別だけ。ほかの種別・鍵の作れないもの・Control か Head の無いものは読まない", () => {
    expect([...JMX_CODES]).toEqual(["VXSE51", "VXSE52", "VXSE53", "VXSE61"]);
    const msg = axisMessage(fixture(`jma/${VXSE52_XML}`), "");
    // AXIS が要素を落とすと分かった長周期地震動の観測情報・確かめていない津波・気象・火山・sonae が取らない種別
    for (const code of ["VXSE62", "VTSE41", "VPWW55", "VFVO56", "VFSV50"])
      expect(
        parseAxisJmx({ ...msg, uuid_: `20260101000000_0_${code}_010000` }),
      ).toMatchObject({ type: "skip", quiet: true });
    // 文書の例 (2017 年) の UUID の形
    expect(
      parseAxisJmx({ ...msg, uuid_: "61c1c5cf-f8e2-3bbd-8f30-b5bad6d5c8a6" }),
    ).toMatchObject({ type: "skip" });
    expect(parseAxisJmx({ ...msg, uuid_: undefined }).type).toBe("skip");
    expect(parseAxisJmx("x").type).toBe("skip");
    expect(parseAxisJmx({ uuid_: "20260101000000_0_VXSE52_010000" }).type).toBe(
      "skip",
    );
  });
});

/** 本物の store につないだ受け口 */
function storeContext() {
  const { store } = memoryStore();
  const events: SonaeEvent[] = [];
  const got: Incoming[] = [];
  const ctx: SourceContext = {
    seen: (s, k) => store.seen(s, k),
    emit(m) {
      got.push(m);
      events.push(...store.ingest(m));
    },
  };
  return { store, ctx, events, got };
}

/** AXIS の源を起こし、hello の後にメッセージを渡す */
async function axisDeliver(ctx: SourceContext, messages: string[]) {
  const logs: string[] = [];
  const ac = new AbortController();
  let socket: FakeSocket | undefined;
  const fakeFetch = (async (input: string | URL | Request) =>
    String(input) === AXIS_SERVER_LIST
      ? Response.json({ servers: ["wss://ws.example.jp"] })
      : new Response(null, { status: 500 })) as unknown as typeof fetch;
  const src = axisSource(ctx, TOKEN, undefined, {
    fetch: fakeFetch,
    log: (m) => logs.push(m),
    sleep: untilAbort,
    connect: () => {
      socket = new FakeSocket();
      queueMicrotask(() => socket?.fire("open"));
      return socket;
    },
  });
  if (!src) throw new Error("作られなかった");
  const run = src.run(ac.signal);
  await tick(5);
  socket?.fire("message", { data: "hello" });
  for (const data of messages) socket?.fire("message", { data });
  ac.abort();
  await run;
  return { logs, src };
}

/** 気象庁の高頻度フィードを 1 回読む。電文を取得した数を返す */
async function jmaOnce(ctx: SourceContext) {
  const feed = `<?xml version="1.0" encoding="utf-8"?>
<feed xmlns="http://www.w3.org/2005/Atom"><entry><title>震源に関する情報</title>
<id>${VXSE52_KEY}</id><updated>2008-06-13T23:46:15Z</updated>
<link type="application/xml" href="${VXSE52_KEY}"/></entry></feed>`;
  let telegrams = 0;
  const ac = new AbortController();
  const fakeFetch = (async (input: string | URL | Request) => {
    const url = String(input);
    if (url.endsWith("eqvol.xml") || url.endsWith("eqvol_l.xml"))
      return new Response(feed);
    telegrams++;
    return new Response(fixture(`jma/${VXSE52_XML}`));
  }) as unknown as typeof fetch;
  await jmaSource(ctx, {
    feedUrl: "https://example.invalid/eqvol.xml",
    longFeedUrl: "https://example.invalid/eqvol_l.xml",
    fetch: fakeFetch,
    log: () => {},
    sleep: async () => ac.abort(),
  }).run(ac.signal);
  return telegrams;
}

describe("AXIS と気象庁のフィードの同じ電文", () => {
  test("AXIS が先: 気象庁の源と同じ鍵で入り、気象庁のフィードは同じ電文を取得しない", async () => {
    const { store, ctx, events, got } = storeContext();
    await axisDeliver(ctx, [fixture("axis/made-jmx-VXSE52.json")]);
    // AXIS の源には同じ鍵で受けた時刻だけ (原文なし)、気象庁の源に電文
    expect(
      got.map((m) => [m.source, m.key, m.items.length, m.body === undefined]),
    ).toEqual([
      ["axis", VXSE52_KEY, 0, true],
      ["jma", VXSE52_KEY, 1, false],
    ]);
    expect(store.seen("axis", VXSE52_KEY)).toBe(true);
    expect(got[1]).toMatchObject({
      source: "jma",
      key: VXSE52_KEY,
      code: "VXSE52",
    });
    // 原文は AXIS の JSON のまま
    expect(got[1]?.body).toContain('"jmx-seismology"');
    expect(events.map((e) => e.type)).toEqual(["quake"]);
    expect(store.seen("jma", VXSE52_KEY)).toBe(true);
    expect(await jmaOnce(ctx)).toBe(0);
    expect(events).toHaveLength(1);
  });

  test("気象庁のフィードが先: AXIS で後から着いた同じ電文は入れず、AXIS の源に受けた時刻だけを残す", async () => {
    const { ctx, events, got, store } = storeContext();
    expect(await jmaOnce(ctx)).toBe(1);
    expect(events.map((e) => e.type)).toEqual(["quake"]);
    await axisDeliver(ctx, [fixture("axis/made-jmx-VXSE52.json")]);
    expect(got.map((m) => [m.source, m.items.length])).toEqual([
      ["jma", 1],
      ["axis", 0],
    ]);
    expect(store.seen("axis", VXSE52_KEY)).toBe(true);
    expect(events).toHaveLength(1);
  });

  test("どちらから受けても、入るものは同じ", async () => {
    const a = storeContext();
    await axisDeliver(a.ctx, [fixture("axis/made-jmx-VXSE52.json")]);
    const b = storeContext();
    await jmaOnce(b.ctx);
    expect(a.events.map((e) => e.data)).toEqual(b.events.map((e) => e.data));
  });

  test("同じ電文が AXIS で 2 回来ても 1 回だけ入る", async () => {
    const { ctx, events } = storeContext();
    const text = fixture("axis/made-jmx-VXSE52.json");
    await axisDeliver(ctx, [text, text]);
    expect(events).toHaveLength(1);
  });

  test("読まない種別は捨て、ログにも出さない。形の違うものはログに出す", async () => {
    const { ctx, got } = sourceContext();
    const msg = JSON.parse(fixture("axis/made-jmx-VXSE52.json")) as {
      message: Record<string, unknown>;
    };
    const as = (channel: string, uuid: unknown) =>
      JSON.stringify({ channel, message: { ...msg.message, uuid_: uuid } });
    const { logs } = await axisDeliver(ctx, [
      as("jmx-seismology", "20080613234615_0_VXSE62_010000"),
      as("jmx-meteorology", "20260101000000_0_VPWW53_250000"),
      as("jmx-volcanology", "20260101000000_0_VFVO56_010000"),
      as("jmx-meteorology", "61c1c5cf-f8e2-3bbd-8f30-b5bad6d5c8a6"),
    ]);
    expect(got).toHaveLength(0);
    expect(logs.filter((l) => l.includes("uuid_"))).toHaveLength(1);
    expect(logs.some((l) => l.includes("VPWW53"))).toBe(false);
  });

  test("戻した XML が読めなければ、気象庁の源には入れず (気象庁のフィードが取得する)、AXIS の源に原文を残す", async () => {
    const { ctx, got, store } = storeContext();
    const msg = JSON.parse(fixture("axis/made-jmx-VXSE52.json")) as {
      channel: string;
      message: { Head: Record<string, unknown> };
    };
    msg.message.Head.ReportDateTime = "";
    await axisDeliver(ctx, [JSON.stringify(msg)]);
    expect(got).toHaveLength(1);
    expect(got[0]?.source).toBe("axis");
    expect(got[0]?.key).toBe(VXSE52_KEY);
    expect(got[0]?.body).toContain('"jmx-seismology"');
    expect(got[0]?.error).toContain("ReportDateTime");
    expect(store.seen("jma", VXSE52_KEY)).toBe(false);
    expect(await jmaOnce(ctx)).toBe(1);
  });

  test("トークンが無ければ AXIS の源は作らず、気象庁のフィードはそのまま取る", async () => {
    const { ctx } = storeContext();
    // undefined を渡すと環境変数の AXIS_TOKEN を使うので、空の文字列で試す
    expect(axisSource(ctx, "")).toBeUndefined();
    expect(await jmaOnce(ctx)).toBe(1);
  });
});
