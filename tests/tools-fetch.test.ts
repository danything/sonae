import { describe, expect, test } from "bun:test";

import {
  nextTry,
  PARTIAL_MAX_BYTES,
  RETRY_AFTER_MAX_MS,
  retryAfterMs,
  TRIES,
  WAIT_MS,
} from "../tools/areas/fetch.ts";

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
