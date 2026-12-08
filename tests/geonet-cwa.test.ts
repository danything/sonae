import { describe, expect, test } from "bun:test";

import {
  CWA_URL,
  cwaLink,
  cwaSource,
  cwaTime,
  parseCwa,
} from "#lib/server/sources/cwa.ts";
import {
  GEONET_URL,
  geonetSource,
  parseGeonet,
} from "#lib/server/sources/geonet.ts";

import { fixture, sourceContext as context } from "./helpers.ts";

describe("GeoNet", () => {
  test("取り消された地震を除いて、海外の地震の発表に読む", () => {
    const items = parseGeonet(fixture("geonet/quake-mmi4.json"));
    expect(items).toHaveLength(2);
    const item = items[0]?.items[0];
    if (item?.type !== "foreign") throw new Error("海外の地震ではない");
    expect(item.report).toEqual({
      source: "geonet",
      sourceId: "2026p829637",
      url: "https://www.geonet.org.nz/earthquake/2026p829637",
      originTime: "2026-11-03T23:10:49.061Z",
      lat: -42.003051758,
      lon: 172.971298218,
      depthKm: 59.33455657958984,
      magnitude: 4.1,
      place: "20 km south-east of St Arnaud",
    });
    expect(() => parseGeonet("[]")).toThrow();
  });

  test("Accept を付け、2 分ごとに取る", async () => {
    const { ctx, got } = context();
    const accepts: (string | undefined)[] = [];
    const waits: number[] = [];
    const controller = new AbortController();
    const source = geonetSource(ctx, {
      fetch: (async (url: string, init: RequestInit) => {
        expect(url).toBe(GEONET_URL);
        accepts.push((init.headers as Record<string, string>).accept);
        return new Response(fixture("geonet/quake-mmi4.json"));
      }) as typeof fetch,
      sleep: async (ms) => {
        waits.push(ms);
        controller.abort();
      },
    });
    await source.run(controller.signal);
    expect(accepts).toEqual(["application/vnd.geo+json;version=2"]);
    expect(got).toHaveLength(2);
    expect(waits).toEqual([120_000]);
  });
});

describe("中央氣象署 (台湾)", () => {
  test("時刻は台湾の時刻 (UTC+8)", () => {
    expect(cwaTime("2026-11-13 10:20:30")).toBe("2026-11-13T02:20:30.000Z");
    expect(cwaTime("2026-11-13T10:20:30+08:00")).toBe(
      "2026-11-13T02:20:30.000Z",
    );
    expect(cwaTime("不明")).toBeUndefined();
  });

  test("リンクにするのは CWA とその下の名前の https だけ", () => {
    expect(cwaLink("https://scweb.cwa.gov.tw/zh-tw/earthquake/")).toBe(true);
    expect(cwaLink("https://cwa.gov.tw/")).toBe(true);
    expect(cwaLink("https://evilcwa.gov.tw/")).toBe(false);
    expect(cwaLink("http://www.cwa.gov.tw/")).toBe(false);
    expect(cwaLink("https://cwa.gov.tw.example/")).toBe(false);
  });

  test("地震を読み、読めない項目は飛ばす", () => {
    const items = parseCwa(fixture("cwa/made-E-A0015-001.json"));
    expect(items).toHaveLength(1);
    const item = items[0]?.items[0];
    if (item?.type !== "foreign") throw new Error("海外の地震ではない");
    expect(item.report).toMatchObject({
      source: "cwa",
      sourceId: "115123",
      url: "https://scweb.cwa.gov.tw/zh-tw/earthquake/details/2026111310203051123",
      originTime: "2026-11-13T02:20:30.000Z",
      lat: 23.88,
      lon: 121.85,
      depthKm: 15.2,
      magnitude: 5.1,
      magType: "芮氏規模",
    });
    expect(() => parseCwa('{"success":"false"}')).toThrow();
  });

  test("取れなかったとき、授権碼をログにも状態の欄にも出さない", async () => {
    const { ctx } = context();
    const logs: string[] = [];
    const controller = new AbortController();
    const source = cwaSource(ctx, "CWA-SECRET-123", {
      // fetch の例外の文に URL が入る場合
      fetch: (async (url: string) => {
        throw new TypeError(`Unable to connect: ${url}`);
      }) as unknown as typeof fetch,
      log: (m) => logs.push(m),
      sleep: async () => controller.abort(),
    });
    await source?.run(controller.signal);
    expect(logs.join("\n")).not.toContain("CWA-SECRET-123");
    expect(logs.join("\n")).toContain("Authorization=***");
    expect(source?.status().lastError).not.toContain("CWA-SECRET-123");
  });

  test("授権碼が無ければ作らない。あれば query で渡す", async () => {
    const { ctx } = context();
    expect(cwaSource(ctx, undefined)).toBeUndefined();
    expect(cwaSource(ctx, "  ")).toBeUndefined();
    const urls: string[] = [];
    const controller = new AbortController();
    const source = cwaSource(ctx, "CWA-TEST", {
      fetch: (async (url: string) => {
        urls.push(url);
        return new Response(fixture("cwa/made-E-A0015-001.json"));
      }) as typeof fetch,
      sleep: async () => controller.abort(),
    });
    await source?.run(controller.signal);
    expect(urls[0]?.startsWith(`${CWA_URL}?`)).toBe(true);
    expect(new URL(urls[0] ?? "").searchParams.get("Authorization")).toBe(
      "CWA-TEST",
    );
  });
});
