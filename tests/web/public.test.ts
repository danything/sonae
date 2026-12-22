import { afterEach, beforeEach, describe, expect, test } from "bun:test";

import { fullWait } from "#lib/connection.ts";
import { noticeOf } from "#lib/notify.ts";

import { placesSection } from "../../src/web/settings/places.ts";
import { Alerter } from "../../src/web/state/alerter.ts";
import { Live } from "../../src/web/state/live.ts";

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
  test("満員なら混んでいると分かる形で閉じ、画面に戻ってもすぐ張り直さない", () => {
    document.documentElement.setAttribute("data-public", "");
    const { live, stop, es } = start();
    es.send("open");
    expect(live.connected).toBe(false);
    es.send("full");
    expect(es.closed).toBe(true);
    expect(live.full).toBe(true);
    window.dispatchEvent(new Event("online"));
    expect(FakeSource.all).toHaveLength(1);
    stop();
  });

  test("状況の時刻が進んだだけでは読み直さない", () => {
    document.documentElement.setAttribute("data-public", "");
    const { live, stop, es } = start();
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

  test("つなぎ直すまで 30〜90 秒空ける", () => {
    expect(fullWait(() => 0)).toBe(30_000);
    expect(fullWait(() => 1)).toBe(90_000);
  });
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
