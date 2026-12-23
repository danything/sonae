import { afterEach, beforeEach, describe, expect, test } from "bun:test";

import { noticeOf } from "#lib/notify.ts";
import { DEFAULT_PREFS, normalizePrefs } from "#lib/push.ts";

import { type PageData, publicReader } from "../../src/web/boot.ts";
import { placesSection } from "../../src/web/settings/places.ts";
import { Alerter } from "../../src/web/state/alerter.ts";
import { Live, type Snapshot } from "../../src/web/state/live.ts";
import { registration } from "../../src/web/state/push-client.ts";

import { NOW, quake } from "../events.ts";
import { useDom } from "./dom.ts";

useDom();

class FakeSource extends EventTarget {
  static all: FakeSource[] = [];
  closed = false;
  constructor(readonly url: string) {
    super();
    FakeSource.all.push(this);
  }
  close() {
    this.closed = true;
  }
  send(type: string, data = "") {
    this.dispatchEvent(new MessageEvent(type, { data }));
  }
}

const real = globalThis.EventSource;
beforeEach(() => {
  FakeSource.all = [];
  globalThis.EventSource = FakeSource as unknown as typeof EventSource;
});
afterEach(() => {
  globalThis.EventSource = real;
  document.documentElement.removeAttribute("data-public");
});

const status = (state: string, at: string) =>
  JSON.stringify([{ id: "jma", state, lastAt: at }]);

function start() {
  const live = new Live();
  const stop = live.connect();
  return { live, stop, es: FakeSource.all[0]! };
}

describe("公開モードの SSE", () => {
  test("状況の時刻が進んだだけでは読み直さない", () => {
    document.documentElement.setAttribute("data-public", "");
    const { live, stop, es } = start();
    es.send("open");
    es.send("status", status("ok", "1"));
    expect(live.connected).toBe(true);
    const seen = live.changes;
    es.send("status", status("ok", "2"));
    expect(live.changes).toBe(seen);
    es.send("status", status("down", "2"));
    expect(live.changes).toBe(seen + 1);
    stop();
  });

  test("家族用は、開いたらつながったとみなし、状況が届くたびに読み直す", () => {
    const { live, stop, es } = start();
    es.send("open");
    expect(live.connected).toBe(true);
    const seen = live.changes;
    es.send("status", status("ok", "1"));
    es.send("status", status("ok", "2"));
    expect(live.changes).toBe(seen + 2);
    stop();
  });
});

test("誰が見ても同じ分は、番号が進んだときだけ別の URL から読む", async () => {
  let seq = 5;
  const asked: string[] = [];
  const fake = (async (u: string) => {
    asked.push(u);
    return Response.json(
      u.startsWith("/api/snapshot")
        ? { lastSeq: seq, quakes: [seq] }
        : { snapshot: { lastSeq: seq, statuses: ["s"], relay: [] } },
    );
  }) as unknown as typeof fetch;
  const first = { lastSeq: 5, quakes: [5] } as unknown as Snapshot;
  const read = publicReader(first, fake);
  const url = new URL("http://localhost/?home=1");
  const quakes = (d: PageData) => d.snapshot.quakes as unknown as number[];

  expect(quakes(await read(url))).toEqual([5]);
  seq = 6;
  const next = await read(url);
  expect(quakes(next)).toEqual([6]);
  expect(next.snapshot.statuses as unknown).toEqual(["s"]);
  await read(url);
  expect(asked).toEqual([
    "/api/page?home=1&view=1",
    "/api/page?home=1&view=1",
    "/api/snapshot?seq=6",
    "/api/page?home=1&view=1",
  ]);
});

test("緊急地震速報を止めたら、覚えられた古い答えが来ても出さず、読んでいるものを止める", async () => {
  const site = (rev: number, eew: boolean) => ({
    rev,
    notice: null,
    eew,
    push: "on" as const,
  });
  const live = new Live();
  live.setSite(site(1, true));
  let stopped = 0;
  const none = () => {};
  const end = live.connect(none, none, none, none, none, () => stopped++);
  const es = FakeSource.all[0]!;
  const eews = [{ eventId: "1" }];
  const snapshot = { lastSeq: 5, eews } as unknown as Snapshot;
  live.seed(snapshot);
  expect(live.eews).toHaveLength(1);
  const seen = live.changes;
  es.send("site", JSON.stringify(site(1, true)));
  expect(live.changes).toBe(seen);
  es.send("site", JSON.stringify(site(2, false)));
  expect([live.changes, live.eews.length, stopped]).toEqual([seen + 1, 0, 1]);
  live.seed(snapshot);
  expect(live.eews).toHaveLength(0);
  es.send("site", JSON.stringify(site(3, true)));
  expect(stopped).toBe(1);
  end();

  // 番号が同じでも、切り替えが替わったら共通の分を読み直す
  const asked: string[] = [];
  const fake = (async (u: string) => {
    asked.push(u);
    return Response.json(
      u.startsWith("/api/snapshot")
        ? { lastSeq: 5 }
        : {
            snapshot: { lastSeq: 5, statuses: [], relay: [] },
            site: site(3, true),
          },
    );
  }) as unknown as typeof fetch;
  const read = publicReader(snapshot, fake, 2);
  await read(new URL("http://localhost/"));
  await read(new URL("http://localhost/"));
  expect(asked).toEqual([
    "/api/page?view=1",
    "/api/snapshot?seq=5&site=3",
    "/api/page?view=1",
  ]);
});

test("Web Push の登録に、人が付けた地域の名前とブラウザの名前を入れない", () => {
  const place = { code: "1020100", name: "群馬県前橋市", label: "実家" };
  const prefs = normalizePrefs({ ...DEFAULT_PREFS, places: [place] });
  const sub = { toJSON: () => ({ endpoint: "https://fcm.googleapis.com/x" }) };
  expect(JSON.stringify(registration(sub, prefs))).toContain("実家");
  document.documentElement.setAttribute("data-public", "");
  const sent = registration(sub, prefs);
  expect(sent.label).toBe("");
  expect(sent.prefs.places?.[0]?.name).toBe("群馬県前橋市");
  expect(JSON.stringify(sent)).not.toContain("実家");
});

test("お出かけ先 (Web Push のためのもの) は家族用にだけ出す", () => {
  const alerter = new Alerter();
  const draw = () => {
    const box = document.createElement("div");
    box.append(
      placesSection({
        alerter,
        prefs: () => alerter.prefs,
        prefGroups: () => [],
        make: () => null,
        save: () => {},
      }),
    );
    return box.textContent;
  };
  expect(draw()).toContain("現在地を今日だけ追加");
  document.documentElement.setAttribute("data-public", "");
  expect(draw()).toContain("ほかの地域");
  expect(draw()).not.toContain("お出かけ先");
});

test("「読み上げを聞く」も、CDN とブラウザが覚えられる GET で音を取る", async () => {
  document.documentElement.setAttribute("data-public", "");
  const asked: [string, string][] = [];
  const realFetch = globalThis.fetch;
  globalThis.fetch = ((url: string, init?: RequestInit) => {
    asked.push([init?.method ?? "GET", url]);
    return Promise.resolve(new Response("", { status: 404 }));
  }) as typeof fetch;
  try {
    const a = new Alerter();
    a.speech = {
      available: true,
      defaultSpeaker: 21,
      voice: 21,
      voices: [],
      rev: "a1",
    };
    a.listen([noticeOf(quake(), NOW)!], "/");
    await new Promise((r) => setTimeout(r, 20));
  } finally {
    globalThis.fetch = realFetch;
  }
  expect(asked.length).toBeGreaterThan(0);
  for (const [method, url] of asked) {
    expect(method).toBe("GET");
    expect(url).toStartWith("/api/speech?voice=21&rev=a1&text=");
  }
});
