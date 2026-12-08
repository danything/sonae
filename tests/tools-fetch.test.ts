import { describe, expect, test } from "bun:test";
import { deflateRawSync } from "node:zlib";

import {
  fetchBytes,
  nextTry,
  PARTIAL_MAX_BYTES,
  RETRY_AFTER_MAX_MS,
  retryAfterMs,
  TRIES,
  WAIT_MS,
} from "../tools/areas/fetch.ts";
import { readZip } from "../tools/areas/zip.ts";

// tools/areas/fetch.ts の試し直しの判断 (気象庁などから下地のデータを取る道具)
describe("nextTry", () => {
  const status = (s: number, retryAfter: string | null = null) => ({
    status: s,
    retryAfter,
  });

  test("5xx と 408 は間を空けて試し直す", () => {
    for (const s of [500, 502, 504, 408])
      expect(nextTry(status(s), 1)).toEqual({ retry: true, waitMs: WAIT_MS });
  });

  test("ほかの 4xx はすぐ失敗にする", () => {
    for (const s of [400, 403, 404, 410]) {
      const next = nextTry(status(s), 1);
      expect(next.retry).toBe(false);
    }
  });

  test("429・503 は Retry-After の秒に従う", () => {
    expect(nextTry(status(429, "30"), 1)).toEqual({
      retry: true,
      waitMs: 30_000,
    });
    expect(nextTry(status(503, "0"), 1)).toEqual({ retry: true, waitMs: 1000 });
    expect(nextTry(status(503), 1)).toEqual({ retry: true, waitMs: WAIT_MS });
  });

  test("Retry-After の日時に従う", () => {
    const now = Date.parse("2026-12-08T00:00:00Z");
    expect(
      nextTry(status(429, "Tue, 08 Dec 2026 00:01:00 GMT"), 1, now),
    ).toEqual({ retry: true, waitMs: 60_000 });
  });

  test("Retry-After が上限より長ければ待たずに諦める", () => {
    const s = String(RETRY_AFTER_MAX_MS / 1000 + 1);
    expect(nextTry(status(429, s), 1).retry).toBe(false);
    expect(nextTry(status(503, "86400"), 1).retry).toBe(false);
  });

  test("つながらない・応答が返らないときは試し直す", () => {
    expect(nextTry({ error: "TimeoutError", received: 0 }, 1)).toEqual({
      retry: true,
      waitMs: WAIT_MS,
    });
  });

  test("途中まで受けてから切れたら、始めから取り直さない", () => {
    expect(
      nextTry({ error: "TimeoutError", received: PARTIAL_MAX_BYTES + 1 }, 1)
        .retry,
    ).toBe(false);
  });

  test("大きさの上限・リダイレクトは試し直さない", () => {
    expect(nextTry({ fatal: "上限を超えた" }, 1).retry).toBe(false);
  });

  test(`${TRIES} 回目のあとは試し直さない`, () => {
    expect(nextTry(status(500), TRIES).retry).toBe(false);
    expect(nextTry(status(429, "1"), TRIES).retry).toBe(false);
    expect(nextTry({ error: "TypeError", received: 0 }, TRIES).retry).toBe(
      false,
    );
  });
});

describe("retryAfterMs", () => {
  test("無い・読めない値は undefined", () => {
    expect(retryAfterMs(null)).toBeUndefined();
    expect(retryAfterMs("")).toBeUndefined();
    expect(retryAfterMs("soon")).toBeUndefined();
  });

  test("過ぎた日時は 0", () => {
    const now = Date.parse("2026-12-08T00:00:00Z");
    expect(retryAfterMs("Mon, 07 Dec 2026 00:00:00 GMT", now)).toBe(0);
  });
});

// 試し直さない場面だけを試す (試し直すと 15 秒待つ)
describe("fetchBytes", () => {
  const URL_ = "https://example.jp/a.zip";
  const calls: string[] = [];
  const get = (res: () => Response) => async (url: string) => {
    calls.push(url);
    return res();
  };
  const stream = (chunks: number[]) =>
    new ReadableStream<Uint8Array>({
      start(c) {
        for (const n of chunks) c.enqueue(new Uint8Array(n));
        c.close();
      },
    });

  test("本文を返す", async () => {
    const body = await fetchBytes(URL_, {
      seconds: 5,
      get: get(() => new Response("abc")),
    });
    expect(new TextDecoder().decode(body)).toBe("abc");
  });

  test("https でない URL は取りに行かない", async () => {
    calls.length = 0;
    await expect(
      fetchBytes("http://example.jp/a", {
        seconds: 5,
        get: get(() => new Response("x")),
      }),
    ).rejects.toThrow("https");
    expect(calls).toEqual([]);
  });

  test("リダイレクトは追わず、1 回で諦める", async () => {
    calls.length = 0;
    await expect(
      fetchBytes(URL_, {
        seconds: 5,
        get: get(
          () =>
            new Response(null, {
              status: 302,
              headers: { location: "http://evil.example/" },
            }),
        ),
      }),
    ).rejects.toThrow("evil.example");
    expect(calls).toEqual([URL_]);
  });

  test("404 は 1 回で諦める", async () => {
    calls.length = 0;
    await expect(
      fetchBytes(URL_, {
        seconds: 5,
        get: get(() => new Response("", { status: 404 })),
      }),
    ).rejects.toThrow("HTTP 404");
    expect(calls).toEqual([URL_]);
  });

  test("content-length が上限を超えたら読まない", async () => {
    calls.length = 0;
    await expect(
      fetchBytes(URL_, {
        seconds: 5,
        maxMB: 1,
        get: get(
          () => new Response("x", { headers: { "content-length": "2000000" } }),
        ),
      }),
    ).rejects.toThrow("上限");
    expect(calls).toEqual([URL_]);
  });

  test("content-length が無くても、読みながら上限で切る", async () => {
    calls.length = 0;
    await expect(
      fetchBytes(URL_, {
        seconds: 5,
        maxMB: 1,
        get: get(() => new Response(stream([600_000, 600_000]))),
      }),
    ).rejects.toThrow("上限");
    expect(calls).toEqual([URL_]);
  });
});

/** ファイル 1 つの zip を組む (unpacked は中央ディレクトリに書く戻した大きさ) */
function zipOf(data: Buffer, unpacked = data.length): Buffer {
  const raw = deflateRawSync(data);
  const name = Buffer.from("a.txt");
  const local = Buffer.alloc(30);
  local.writeUInt32LE(0x04034b50, 0);
  local.writeUInt16LE(8, 8);
  local.writeUInt32LE(raw.length, 18);
  local.writeUInt32LE(unpacked, 22);
  local.writeUInt16LE(name.length, 26);
  const central = Buffer.alloc(46);
  central.writeUInt32LE(0x02014b50, 0);
  central.writeUInt16LE(8, 10);
  central.writeUInt32LE(raw.length, 20);
  central.writeUInt32LE(unpacked, 24);
  central.writeUInt16LE(name.length, 28);
  central.writeUInt32LE(0, 42);
  const at = local.length + name.length + raw.length;
  const eocd = Buffer.alloc(22);
  eocd.writeUInt32LE(0x06054b50, 0);
  eocd.writeUInt16LE(1, 8);
  eocd.writeUInt16LE(1, 10);
  eocd.writeUInt32LE(central.length + name.length, 12);
  eocd.writeUInt32LE(at, 16);
  return Buffer.concat([local, name, raw, central, name, eocd]);
}

describe("readZip", () => {
  const data = Buffer.from("sonae ".repeat(1000));

  test("戻す", () => {
    const [e] = readZip(zipOf(data));
    expect(e?.name).toBe("a.txt");
    expect(e?.data().equals(data)).toBe(true);
  });

  test("中央ディレクトリの大きさより多くは戻さない", () => {
    const [e] = readZip(zipOf(data, 100));
    expect(() => e?.data()).toThrow();
  });

  test("戻した大きさが中央ディレクトリより小さければ止める", () => {
    const [e] = readZip(zipOf(data, data.length + 1));
    expect(() => e?.data()).toThrow("中央ディレクトリと違います");
  });

  test("1 GB を超えるものは戻さない", () => {
    const [e] = readZip(zipOf(data, 2_000_000_000));
    expect(() => e?.data()).toThrow("上限を超えます");
  });
});
