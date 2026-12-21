/**
 * 通知の判定と読み上げの原稿を、サーバーの試験と同じ golden (tests/Sonae.Tests/Golden の notify.json・speech.json) と比べる。
 * 画面 (開いているときの音・読み上げ・通知。`#lib/alert.ts`) は TS の判定を、Web Push と Webhook はサーバー (Notify.cs・Readout.cs) の
 * 判定を使うので、同じ表を両方の試験で読み、食い違いに気づけるようにする。振る舞いを変えるときは、golden を手で直し、両方を通す
 */
import { describe, expect, test } from "bun:test";

import type { SonaeEvent } from "#lib/model.ts";
import {
  decide,
  type Notice,
  noticeOf,
  noticesFor,
  matches,
  payloadOf,
} from "#lib/notify.ts";
import { normalizePrefs } from "#lib/push.ts";
import { readoutCandidates, readoutOf } from "#lib/readout.ts";

type Json = Record<string, unknown>;

const dir = new URL("./Sonae.Tests/Golden/", import.meta.url);
const load = async (name: string): Promise<Record<string, Json>> =>
  (await Bun.file(new URL(`${name}.json`, dir)).json()) as Record<string, Json>;
const [notify, store, speech] = await Promise.all([
  load("notify"),
  load("store"),
  load("speech"),
]);

/** JSON にしたときの形 (undefined の項目を落とす) */
const plain = (v: unknown): unknown =>
  v === undefined ? null : JSON.parse(JSON.stringify(v));

/** golden の通知の形 (元のイベントは持たない) */
const noticeJson = (n: Notice | null) => {
  if (!n) return null;
  const { event: _, ...rest } = n;
  return plain(rest);
};

/** golden の 1 件のイベント (store の golden を指すものと、作り物をそのまま持つもの) */
function eventOf(c: Json): SonaeEvent {
  const r = c.ref as { name: string; step: number; i: number } | undefined;
  if (!r) return c.event as SonaeEvent;
  const events = store[r.name]?.events as SonaeEvent[][];
  return events[r.step]![r.i]!;
}

const cases = Object.keys(notify).filter((n) => n.includes(":"));

describe("通知の判定 (notify.json)", () => {
  // 件数が 0 で通らないように
  test("golden を読めている", () => expect(cases.length).toBeGreaterThan(100));

  test.each(cases)("%s", (name) => {
    const c = notify[name]!;
    const now = c.now as number;
    const n = noticeOf(eventOf(c), now);
    expect(noticeJson(n)).toEqual(c.notice as never);
    expect(noticeOf(eventOf(c), now + 24 * 60 * 60_000) !== null).toBe(
      c.stale as boolean,
    );
    if (!n) return;
    const per = c.per as Record<string, Json[]>;
    for (const [pname, raw] of Object.entries(c.prefs as Json)) {
      const p = normalizePrefs(raw);
      const want = per[pname]!;
      const got = noticesFor(n, p);
      expect(got.length).toBe(want.length);
      got.forEach((m: Notice, i) => {
        const w = want[i]!;
        const digest = w.digest as string;
        expect(noticeJson(m)).toEqual(w.notice as never);
        expect(matches(m, p)).toBe(w.matches as boolean);
        expect(plain(decide(m, p, undefined, digest))).toEqual(
          w.first as never,
        );
        expect(
          plain(decide(m, p, { level: m.level - 1, digest: "x" }, digest)),
        ).toEqual(w.lower as never);
        expect(plain(decide(m, p, { level: m.level, digest }, digest))).toEqual(
          w.same as never,
        );
        expect(plain(payloadOf(m, true))).toEqual(w.payload as never);
      });
    }
  });
});

/** 原稿 (警報・注意報と気象の報は、現在地の形も) */
function scripts(n: Notice): Json {
  const o: Json = { readout: readoutOf(n), candidates: readoutCandidates(n) };
  if (n.event.type === "warning" || n.event.type === "weather")
    o.here = readoutOf({ ...n, here: true });
  return o;
}

const speechCases = Object.keys(speech).filter((n) => n.includes(":"));

describe("読み上げの原稿 (speech.json)", () => {
  test("golden を読めている", () =>
    expect(speechCases.length).toBeGreaterThan(100));

  test.each(speechCases)("%s", (name) => {
    const own = speech[name]!;
    const c = name.startsWith("readout:") ? own : notify[name]!;
    const n = noticeOf(eventOf(c), c.now as number);
    const per: Json = {};
    if (n)
      for (const [pname, raw] of Object.entries((c.prefs ?? {}) as Json))
        per[pname] = noticesFor(n, normalizePrefs(raw)).map(scripts);
    expect({ notice: n ? scripts(n) : null, per }).toEqual({
      notice: own.notice,
      per: own.per,
    } as never);
  });
});
