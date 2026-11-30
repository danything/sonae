import { describe, expect, test } from "bun:test";

import { Backoff } from "#lib/backoff.ts";
import type { Eew } from "#lib/model.ts";
import { mergeEew } from "#lib/server/merge.ts";
import { parseAxis, parseAxisEew } from "#lib/server/sources/axis-json.ts";
import {
  AXIS_SERVER_LIST,
  AXIS_TOKEN_REFRESH,
  axisSource,
  type AxisTokenStore,
  pickToken,
  refreshDue,
  socketUrl,
  tokenExpiry,
} from "#lib/server/sources/axis.ts";
import type { EewReport } from "#lib/server/sources/types.ts";
import { parseWolfx } from "#lib/server/sources/wolfx-json.ts";

// 情報源のサーバーは立てない。WebSocket と fetch を差し替える
import {
  FakeSocket,
  fixture,
  json,
  sourceContext as context,
} from "./helpers.ts";

const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
/** 止める合図が来るまで待つ sleep (張り直しと、トークンを替えるかを次に確かめるまでの待ちを、テストの間は進めない) */
const untilAbort = (_ms: number, signal: AbortSignal) =>
  new Promise<void>((r) => {
    if (signal.aborted) return r();
    signal.addEventListener("abort", () => r(), { once: true });
  });

/** 有効期限 (秒) を持つ作り物の JWT。署名は確かめないので中身は何でもよい */
function jwt(expSec: number, name = "someone"): string {
  const b64 = (v: unknown) =>
    Buffer.from(JSON.stringify(v)).toString("base64url");
  return `${b64({ alg: "HS256", typ: "JWT" })}.${b64({ exp: expSec, user: name })}.c2ln`;
}

const eewOf = (file: string): EewReport => {
  const m = parseAxis(fixture(`axis/${file}`));
  if (m.type !== "eew") throw new Error(`eew ではない: ${m.type}`);
  return m.report;
};

describe("AXIS の緊急地震速報を読む", () => {
  test("予報: 震源・M・深さ・最大予測震度・地域ごとの予測震度。警報の地域は持たない", () => {
    const m = parseAxis(fixture("axis/made-forecast.json"));
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.key).toBe("20261130100010-forecast-4");
    expect(m.report).toEqual({
      source: "axis",
      eventId: "20261130100010",
      serial: 4,
      issuedAt: "2026-11-30T10:00:20+09:00",
      kind: "forecast",
      final: false,
      cancelled: false,
      status: "normal",
      assumed: false,
      originTime: "2026-11-30T10:00:05+09:00",
      hypocenter: { name: "千葉県北西部", lat: 35.6, lon: 140.1, depthKm: 60 },
      magnitude: 5.2,
      warnAreas: [],
      areas: ["千葉県北西部"],
      maxInt: "4",
      areaInts: [{ name: "千葉県北西部", upper: "4", lower: "3" }],
    });
  });

  test("警報の電文: 警報だけの報数なので印を付ける。「5弱」を 5- に読む", () => {
    const r = eewOf("made-warning.json");
    expect(r.kind).toBe("warning");
    expect(r.serial).toBe(1);
    expect(r.warningTelegram).toBe(true);
    expect(r.maxInt).toBe("5-");
    expect(r.warnAreas).toEqual([]);
    expect(r.areas).toEqual(["千葉県北西部", "埼玉県南部", "東京都２３区"]);
    expect(r.areaInts).toEqual([
      { name: "千葉県北西部", upper: "5-" },
      { name: "埼玉県南部", upper: "4" },
      { name: "東京都２３区", upper: "4", lower: "3" },
    ]);
  });

  test("取消・最終報・訓練の印", () => {
    const c = eewOf("made-cancel.json");
    expect(c.cancelled).toBe(true);
    expect(c.final).toBe(true);
    expect(c.magnitude).toBeUndefined();
    expect(c.maxInt).toBeUndefined();
    const v = json("axis/made-forecast.json");
    (v.message as { Flag: Record<string, unknown> }).Flag.is_training = true;
    const m = parseAxisEew(v.message);
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.report.status).toBe("training");
  });

  test("仮定震源 (M1.0・深さ 10km の決まった値) は M と深さを持たない", () => {
    const v = json("axis/made-forecast.json");
    const msg = v.message as Record<string, unknown>;
    msg.Magnitude = "1.0";
    (msg.Hypocenter as Record<string, unknown>).Depth = "10km";
    const m = parseAxisEew(msg);
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.report.assumed).toBe(true);
    expect(m.report.magnitude).toBeUndefined();
    expect(m.report.hypocenter?.depthKm).toBeUndefined();
    expect(m.report.hypocenter?.name).toBe("千葉県北西部");
  });

  test("「〜程度以上」(To が over か「以上」付き) を over にする", () => {
    const v = json("axis/made-forecast.json");
    const msg = v.message as Record<string, unknown>;
    msg.Intensity = "5弱以上";
    msg.Forecast = [
      { Name: "千葉県北西部", Intensity: { From: "5弱", To: "over" } },
      { Name: "埼玉県南部", Intensity: { From: "4", To: "5弱以上" } },
      { Name: "読めない地域", Intensity: { From: "不明", To: "不明" } },
    ];
    const m = parseAxisEew(msg);
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.report.maxInt).toBe("5-");
    expect(m.report.maxIntOver).toBe(true);
    expect(m.report.areaInts).toEqual([
      { name: "千葉県北西部", upper: "5-", over: true },
      { name: "埼玉県南部", upper: "5-", lower: "4", over: true },
    ]);
  });

  test("文字のメッセージ・ほかのチャンネル・形の違うもの", () => {
    expect(parseAxis("hello")).toEqual({ type: "hello" });
    expect(parseAxis("hb")).toEqual({ type: "heartbeat" });
    expect(parseAxis("error: Connection limit exceeded. max=2")).toEqual({
      type: "error",
      text: "error: Connection limit exceeded. max=2",
    });
    expect(parseAxis('{"channel":"quake-one","message":{}}')).toEqual({
      type: "other",
      channel: "quake-one",
    });
    expect(
      parseAxis('{"channel":"jmx-seismology","message":{"Control":{}}}'),
    ).toMatchObject({ type: "jmx", message: { type: "skip" } });
    expect(parseAxis("not json").type).toBe("unknown");
    expect(parseAxis('{"message":{}}').type).toBe("unknown");
    expect(
      parseAxis('{"channel":"eew","message":{"Title":"緊急地震速報（予報）"}}')
        .type,
    ).toBe("unknown");
  });
});

describe("AXIS の速報をまとめる", () => {
  const NOW = "2026-11-30T01:00:30.000Z";
  const step = (prev: Eew | undefined, r: EewReport) =>
    mergeEew(prev, r, NOW) ?? prev;

  test("予報の第 4 報の後の警報の電文 (第 1 報) は、報数で捨てずに警報にする。続きの予報で最終報", () => {
    let e = step(undefined, eewOf("made-forecast.json"));
    expect(e?.kind).toBe("forecast");
    e = step(e, eewOf("made-warning.json"));
    expect(e?.kind).toBe("warning");
    expect(e?.serial).toBe(4);
    expect(e?.areas).toEqual(["千葉県北西部", "埼玉県南部", "東京都２３区"]);
    expect(e).not.toHaveProperty("warningTelegram");
    // 同じ警報の電文を二度受けても変わらない
    expect(mergeEew(e, eewOf("made-warning.json"), NOW)).toBeNull();
    e = step(e, eewOf("made-forecast-after.json"));
    expect(e?.serial).toBe(5);
    expect(e?.kind).toBe("warning");
    expect(e?.final).toBe(true);
    expect(e?.maxInt).toBe("5-");
    e = step(e, eewOf("made-cancel.json"));
    expect(e?.cancelled).toBe(true);
    // 取消の後は何も採らない
    expect(mergeEew(e, eewOf("made-warning.json"), NOW)).toBeNull();
  });

  test("警報の電文が先に来ても、後の予報の報数で進む", () => {
    let e = step(undefined, eewOf("made-warning.json"));
    expect(e?.kind).toBe("warning");
    expect(e).not.toHaveProperty("warningTelegram");
    e = step(e, eewOf("made-forecast-after.json"));
    expect(e?.serial).toBe(5);
    expect(e?.kind).toBe("warning");
  });

  test("Wolfx の同じ報と合わせると、警報の地域は Wolfx から埋まり、源は両方", () => {
    const w = parseWolfx(json("wolfx/made-warning.json"));
    if (w.type !== "eew") throw new Error("eew ではない");
    // 同じ地震識別番号・報数にそろえる
    const wolfx: EewReport = {
      ...w.report,
      eventId: "20261130100010",
      serial: 5,
    };
    let e = step(undefined, eewOf("made-forecast-after.json"));
    e = step(e, wolfx);
    expect(e?.sources).toEqual(["axis", "wolfx"]);
    expect(e?.warnAreas.length).toBeGreaterThan(0);
  });

  test("警報の電文の取消は、報数に関わらず採る", () => {
    let e = step(undefined, eewOf("made-forecast-after.json"));
    const v = json("axis/made-warning.json");
    (v.message as { Flag: Record<string, unknown> }).Flag.is_cancel = true;
    const m = parseAxisEew(v.message);
    if (m.type !== "eew") throw new Error("eew ではない");
    e = step(e, m.report);
    expect(e?.cancelled).toBe(true);
  });
});

describe("AXIS のトークン", () => {
  const NOW = Date.parse("2026-11-20T00:00:00Z");

  test("有効期限を読む。読めなければ undefined", () => {
    expect(tokenExpiry(jwt(1_800_000_000))).toBe(1_800_000_000_000);
    expect(tokenExpiry("abc")).toBeUndefined();
    expect(tokenExpiry("a.!!!.c")).toBeUndefined();
  });

  test("替えに行くのは、有効期限まで 7 日を切ってから。期限が読めなければ日本時間の月末で決める", () => {
    expect(refreshDue(jwt((NOW + 10 * 86_400_000) / 1000), NOW)).toBe(false);
    expect(refreshDue(jwt((NOW + 6 * 86_400_000) / 1000), NOW)).toBe(true);
    // 11/20 は月末まで 10 日 (読めないトークン)
    expect(refreshDue("x", NOW)).toBe(false);
    // 11/25 10:00 (日本時間) は月末まで 7 日を切っている
    expect(refreshDue("x", Date.parse("2026-11-25T01:00:00Z"))).toBe(true);
    // 日本時間の 12/1 0:30 は、もう 12 月 (月末まで 30 日ほど)
    expect(refreshDue("x", Date.parse("2026-11-30T15:30:00Z"))).toBe(false);
  });

  test("環境変数のものと覚えたもののうち、有効期限の遅いほうを使う", () => {
    const old = jwt(1_700_000_000);
    const late = jwt(1_800_000_000);
    expect(pickToken(old, undefined)).toBe(old);
    expect(pickToken(old, late)).toBe(late);
    expect(pickToken(late, old)).toBe(late);
    expect(pickToken("unreadable", late)).toBe(late);
    expect(pickToken(late, "unreadable")).toBe(late);
  });

  test("接続先は wss だけ。パスが無ければ /socket を付ける", () => {
    expect(socketUrl("wss://ws.example.jp")).toBe("wss://ws.example.jp/socket");
    expect(socketUrl("wss://ws.example.jp/socket")).toBe(
      "wss://ws.example.jp/socket",
    );
    expect(socketUrl("ws://ws.example.jp")).toBeUndefined();
    expect(socketUrl("https://ws.example.jp")).toBeUndefined();
    expect(socketUrl(42)).toBeUndefined();
  });
});

/** メモリのトークンの置き場 */
function memoryTokens(): AxisTokenStore & {
  saved?: string;
  at?: number;
} {
  const s: AxisTokenStore & { saved?: string; at?: number } = {
    token: () => s.saved,
    saveToken: (t) => {
      s.saved = t;
    },
    refreshedAt: () => s.at,
    markRefresh: (at) => {
      s.at = at;
    },
  };
  return s;
}

describe("AXIS の情報源", () => {
  test("トークンが空なら作らない (何も取得しない)", () => {
    const { ctx } = context();
    let called = 0;
    const fakeFetch = (async () => {
      called++;
      return new Response("{}");
    }) as unknown as typeof fetch;
    // undefined を渡すと、既定の引数で環境変数 (bun が読む .env を含む) の AXIS_TOKEN を使う。空の文字列で試す
    expect(axisSource(ctx, "", undefined, { fetch: fakeFetch })).toBe(
      undefined,
    );
    expect(called).toBe(0);
  });

  test("接続先の一覧を取り、ヘッダーでトークンを送ってつなぐ。hello の後から読み、hb を送る。トークンはログに出さない", async () => {
    const { ctx, got } = context();
    const token = jwt(Date.now() / 1000 + 20 * 86_400);
    const logs: string[] = [];
    const calls: { url: string; auth?: string }[] = [];
    const fakeFetch = (async (
      input: string | URL | Request,
      init?: RequestInit,
    ) => {
      const url = String(input);
      calls.push({
        url,
        auth: (init?.headers as Record<string, string>)?.authorization,
      });
      if (url === AXIS_SERVER_LIST)
        return Response.json({
          status: "return available servers list",
          servers: ["wss://ws.example.jp"],
        });
      return new Response(null, { status: 500 });
    }) as unknown as typeof fetch;
    let socket: FakeSocket | undefined;
    let opened: { url: string; headers: Record<string, string> } | undefined;
    const ac = new AbortController();
    const src = axisSource(ctx, token, memoryTokens(), {
      fetch: fakeFetch,
      log: (m) => logs.push(m),
      sleep: untilAbort,
      heartbeatMs: 10,
      connect: (url, headers) => {
        opened = { url, headers };
        socket = new FakeSocket();
        queueMicrotask(() => socket?.fire("open"));
        return socket;
      },
    });
    if (!src) throw new Error("作られなかった");
    const run = src.run(ac.signal);
    await tick(5);
    expect(calls[0]).toEqual({
      url: AXIS_SERVER_LIST,
      auth: `Bearer ${token}`,
    });
    // 有効期限が先なので、トークンを替えに行かない
    expect(calls.some((c) => c.url === AXIS_TOKEN_REFRESH)).toBe(false);
    expect(opened?.url).toBe("wss://ws.example.jp/socket");
    expect(opened?.headers.authorization).toBe(`Bearer ${token}`);
    // hello の前の JSON は読まない
    socket?.fire("message", { data: fixture("axis/made-forecast.json") });
    expect(got).toHaveLength(0);
    socket?.fire("message", { data: "hello" });
    socket?.fire("message", { data: fixture("axis/made-forecast.json") });
    socket?.fire("message", { data: fixture("axis/made-forecast.json") });
    socket?.fire("message", {
      data: '{"channel":"jmx-seismology","message":{}}',
    });
    expect(got).toHaveLength(1);
    expect(got[0]).toMatchObject({
      source: "axis",
      key: "20261130100010-forecast-4",
      code: "eew",
    });
    expect(got[0]?.body).toContain("千葉県北西部");
    expect(src.status().lastMessageAt).toBeTruthy();
    await tick(30);
    expect(socket?.sent.length).toBeGreaterThan(0);
    expect(new Set(socket?.sent)).toEqual(new Set(["hb"]));
    // 形の違う速報は、訳を付けて原文を残す
    socket?.fire("message", {
      data: '{"channel":"eew","message":{"Title":"緊急地震速報（予報）"}}',
    });
    expect(got[1]?.items).toEqual([]);
    expect(got[1]?.error).toContain("形が違います");
    ac.abort();
    await run;
    expect(logs.join("\n")).not.toContain(token);
    expect(JSON.stringify(src.status())).not.toContain(token);
  });

  test("同時接続の上限を超えたメッセージを受けたら切って、状態に出す", async () => {
    const { ctx } = context();
    const fakeFetch = (async () =>
      Response.json({
        servers: ["wss://ws.example.jp"],
      })) as unknown as typeof fetch;
    const sockets: FakeSocket[] = [];
    const ac = new AbortController();
    const src = axisSource(
      ctx,
      jwt(Date.now() / 1000 + 20 * 86_400),
      undefined,
      {
        fetch: fakeFetch,
        log: () => {},
        sleep: untilAbort,
        connect: () => {
          const s = new FakeSocket();
          sockets.push(s);
          queueMicrotask(() => s.fire("open"));
          return s;
        },
      },
    );
    if (!src) throw new Error("作られなかった");
    const run = src.run(ac.signal);
    await tick(5);
    sockets[0]?.fire("message", {
      data: "error: Connection limit exceeded. max=2",
    });
    expect(sockets[0]?.closed).toBe(true);
    expect(src.status().state).toBe("retrying");
    expect(src.status().lastError).toContain("Connection limit exceeded");
    // 張り直しは待ちの後 (テストの sleep は止めるまで進まない)
    expect(sockets).toHaveLength(1);
    ac.abort();
    await run;
  });

  test("続かない接続 (hello の前でも後でも) が続いたら、接続先の一覧を取り直す。その間は「停止」にしない", async () => {
    const { ctx } = context();
    let lists = 0;
    const fakeFetch = (async (input: string | URL | Request) => {
      if (String(input) !== AXIS_SERVER_LIST)
        return new Response(null, { status: 500 });
      lists++;
      // 2 回目はトークンが受け付けられない (期限切れなど)
      return lists === 1
        ? Response.json({ servers: ["wss://ws.example.jp"] })
        : new Response("unauthorized", { status: 401 });
    }) as unknown as typeof fetch;
    let sockets = 0;
    const states: string[] = [];
    const ac = new AbortController();
    const src = axisSource(
      ctx,
      jwt(Date.now() / 1000 + 20 * 86_400),
      undefined,
      {
        fetch: fakeFetch,
        log: () => {},
        onStatus: (st) => states.push(st.state),
        // 張り直しの短い待ちはすぐ進め、長い待ち (一覧を取り直すまでと、トークンを替えるかを次に確かめるまで) は止めるまで待つ
        sleep: (ms, signal) =>
          ms < 60_000 ? Promise.resolve() : untilAbort(ms, signal),
        backoff: new Backoff(1, 1),
        maxFailedConnects: 2,
        connect: () => {
          sockets++;
          const s = new FakeSocket();
          // つながってすぐ切れる (1 本目は hello の後、2 本目は hello の前に)
          const hello = sockets === 1;
          queueMicrotask(() => {
            s.fire("open");
            if (hello) s.fire("message", { data: "hello" });
            s.close();
          });
          return s;
        },
      },
    );
    if (!src) throw new Error("作られなかった");
    const run = src.run(ac.signal);
    await tick(20);
    expect(sockets).toBe(2);
    expect(lists).toBe(2);
    expect(src.status().lastError).toContain("トークンが受け付けられません");
    expect(states).not.toContain("stopped");
    ac.abort();
    await run;
  });

  test("トークンを替える所で DB に書けなくても、受信は止めない", async () => {
    const { ctx } = context();
    const store = memoryTokens();
    store.markRefresh = () => {
      throw new Error("database is locked");
    };
    const logs: string[] = [];
    const fakeFetch = (async () =>
      Response.json({
        servers: ["wss://ws.example.jp"],
      })) as unknown as typeof fetch;
    let sockets = 0;
    const ac = new AbortController();
    const src = axisSource(
      ctx,
      jwt(Date.parse("2026-11-30T15:00:00Z") / 1000),
      store,
      {
        fetch: fakeFetch,
        log: (m) => logs.push(m),
        now: () => Date.parse("2026-11-27T00:00:00Z"),
        sleep: untilAbort,
        connect: () => {
          sockets++;
          const s = new FakeSocket();
          queueMicrotask(() => s.fire("open"));
          return s;
        },
      },
    );
    if (!src) throw new Error("作られなかった");
    const run = src.run(ac.signal);
    await tick(5);
    expect(sockets).toBe(1);
    expect(logs.join("\n")).toContain("database is locked");
    ac.abort();
    await run;
  });

  test("トークンが受け付けられなければ、つながずに 6 時間待つ", async () => {
    const { ctx } = context();
    const waits: number[] = [];
    const fakeFetch = (async () =>
      new Response("unauthorized", { status: 401 })) as unknown as typeof fetch;
    let connected = 0;
    const ac = new AbortController();
    const src = axisSource(
      ctx,
      jwt(Date.now() / 1000 + 20 * 86_400),
      undefined,
      {
        fetch: fakeFetch,
        log: () => {},
        sleep: (ms, signal) => {
          waits.push(ms);
          return untilAbort(ms, signal);
        },
        connect: () => {
          connected++;
          return new FakeSocket();
        },
      },
    );
    if (!src) throw new Error("作られなかった");
    const run = src.run(ac.signal);
    await tick(5);
    expect(connected).toBe(0);
    expect(src.status().state).toBe("retrying");
    expect(src.status().lastError).toContain("トークンが受け付けられません");
    expect(waits).toContain(6 * 60 * 60_000);
    ac.abort();
    await run;
  });

  test("月末が近ければトークンを替えて覚え、起こし直した後も使う。替えに行くのは 1 日に 1 回まで", async () => {
    const { ctx } = context();
    const now = Date.parse("2026-11-27T00:00:00Z");
    const old = jwt(Date.parse("2026-11-30T15:00:00Z") / 1000, "old");
    const fresh = jwt(Date.parse("2026-12-31T15:00:00Z") / 1000, "new");
    const calls: { url: string; auth?: string }[] = [];
    const fakeFetch = (async (
      input: string | URL | Request,
      init?: RequestInit,
    ) => {
      const url = String(input);
      calls.push({
        url,
        auth: (init?.headers as Record<string, string>)?.authorization,
      });
      if (url === AXIS_TOKEN_REFRESH)
        return Response.json({ status: "generate a new token", token: fresh });
      return new Response(null, { status: 503 });
    }) as unknown as typeof fetch;
    const store = memoryTokens();
    const logs: string[] = [];
    const ac = new AbortController();
    const src = axisSource(ctx, old, store, {
      fetch: fakeFetch,
      log: (m) => logs.push(m),
      now: () => now,
      sleep: untilAbort,
      connect: () => new FakeSocket(),
    });
    if (!src) throw new Error("作られなかった");
    const run = src.run(ac.signal);
    await tick(5);
    const refreshCalls = calls.filter((c) => c.url === AXIS_TOKEN_REFRESH);
    expect(refreshCalls).toEqual([
      { url: AXIS_TOKEN_REFRESH, auth: `Bearer ${old}` },
    ]);
    expect(store.saved).toBe(fresh);
    expect(store.at).toBe(now);
    expect(logs.join("\n")).not.toContain(fresh);
    ac.abort();
    await run;

    // 起こし直しても、覚えた新しいトークン (期限は翌月末) を使い、替えに行かない
    calls.length = 0;
    const ac2 = new AbortController();
    const again = axisSource(ctx, old, store, {
      fetch: fakeFetch,
      log: () => {},
      now: () => now + 60_000,
      sleep: untilAbort,
      connect: () => new FakeSocket(),
    });
    if (!again) throw new Error("作られなかった");
    const run2 = again.run(ac2.signal);
    await tick(5);
    expect(calls.some((c) => c.url === AXIS_TOKEN_REFRESH)).toBe(false);
    expect(calls[0]?.auth).toBe(`Bearer ${fresh}`);
    ac2.abort();
    await run2;

    // 古いトークンのままでも、前に替えに行ってから 1 日たつまでは呼ばない
    calls.length = 0;
    store.saved = undefined;
    const ac3 = new AbortController();
    const third = axisSource(ctx, old, store, {
      fetch: fakeFetch,
      log: () => {},
      now: () => now + 60 * 60_000,
      sleep: untilAbort,
      connect: () => new FakeSocket(),
    });
    if (!third) throw new Error("作られなかった");
    const run3 = third.run(ac3.signal);
    await tick(5);
    expect(calls.some((c) => c.url === AXIS_TOKEN_REFRESH)).toBe(false);
    ac3.abort();
    await run3;
  });
});
