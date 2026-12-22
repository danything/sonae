import { describe, expect, test } from "bun:test";

import type { Quake, SonaeEvent, WeatherWarning } from "#lib/model.ts";
import { noticeOf } from "#lib/notify.ts";

import { effect, root } from "../../src/web/signal.ts";
import { Alerter } from "../../src/web/state/alerter.ts";
import { createKmoniFeed } from "../../src/web/state/kmoni-feed.ts";
import {
  type Live,
  Live as LiveClass,
  type Snapshot,
} from "../../src/web/state/live.ts";
import { trackHere } from "../../src/web/state/push-client.ts";
import { alerter } from "../../src/web/state/alerter.ts";
import { NOW, quake, warningEvent } from "../events.ts";

import { useDom } from "./dom.ts";

useDom();

const empty = (over: Partial<Snapshot> = {}): Snapshot => ({
  lastSeq: 0,
  eews: [],
  quakes: [],
  tsunamis: [],
  advisories: [],
  foreignQuakes: [],
  volcanoes: [],
  volcanoLevels: [],
  longPeriods: [],
  warnings: [],
  weatherInfos: [],
  outlooks: [],
  statuses: [],
  relay: [],
  ...over,
});

const warning = (over: Partial<WeatherWarning> = {}): WeatherWarning => ({
  id: "130000-1",
  code: "VPWW55",
  office: { code: "130000", name: "東京都" },
  status: "normal",
  infoType: "発表",
  reportedAt: "2026-11-14T09:00:00+09:00",
  title: "東京都気象警報・注意報",
  headline: "",
  areas: [],
  released: [],
  updatedAt: "2026-11-14T00:00:00Z",
  ...over,
});

describe("live", () => {
  test("seed は新しいほうだけを入れ、読む effect を 1 回だけ走らせる", () => {
    const live: Live = new LiveClass();
    let runs = 0;
    const dispose = root((d) => {
      effect(() => {
        runs++;
        void live.quakes;
        void live.eews;
      });
      return d;
    });
    const q = quake().data as never;
    live.seed(empty({ lastSeq: 5, quakes: [q] }));
    live.seed(empty({ lastSeq: 3 }));
    expect(live.quakes).toEqual([q]);
    expect(live.seeded).toBe(true);
    expect(runs).toBe(2);
    dispose();
  });

  test("apply は新しい番号だけを入れ、地震を時刻の新しい順に並べる", () => {
    const live = new LiveClass();
    const a = {
      ...quake({ id: "a", originTime: "2026-11-14T09:00:00+09:00" }),
      seq: 1,
    } as SonaeEvent;
    const b = {
      ...quake({ id: "b", originTime: "2026-11-14T10:00:00+09:00" }),
      seq: 2,
    } as SonaeEvent;
    expect(live.apply(a)).toBe(true);
    expect(live.apply(b)).toBe(true);
    expect(live.apply(a)).toBe(false);
    expect(live.quakes.map((q) => q.id)).toEqual(["b", "a"]);
  });

  test("府県予報区の警報・注意報が全部解除されたら、解除を控える", () => {
    const live = new LiveClass();
    live.seed(
      empty({
        warnings: [
          warning({
            areas: [{ code: "1310100", name: "千代田区", kinds: [] } as never],
          }),
        ],
      }),
    );
    live.apply({ ...warningEvent(warning()), seq: 1 });
    expect(live.warnings).toEqual([]);
    expect(live.liftedOffices["130000"]?.office.name).toBe("東京都");
  });

  test("connect は SSE の報を入れて知らせ、切れたら知らせて止める", () => {
    const sources: FakeSource[] = [];
    class FakeSource extends EventTarget {
      constructor(public url: string) {
        super();
        sources.push(this);
      }
      close() {}
    }
    const prev = globalThis.EventSource;
    globalThis.EventSource = FakeSource as unknown as typeof EventSource;
    const live = new LiveClass();
    live.seed(empty({ lastSeq: 7 }));
    const events: SonaeEvent[] = [];
    const health: boolean[] = [];
    const stop = live.connect(
      () => {},
      (e) => events.push(e),
      (ok) => health.push(ok),
    );
    const es = sources[0] as FakeSource;
    expect(es.url).toBe("/api/stream?after=7");
    es.dispatchEvent(new Event("open"));
    expect(live.connected).toBe(true);
    const data = quake().data as Quake;
    es.dispatchEvent(
      new MessageEvent("quake", {
        data: JSON.stringify(data),
        lastEventId: "8",
      }),
    );
    expect(events.map((e) => e.seq)).toEqual([8]);
    expect(live.quakes.map((q) => q.id)).toEqual([data.id]);
    es.dispatchEvent(new Event("error"));
    expect(live.connected).toBe(false);
    expect(health).toEqual([true, false]);
    stop();
    globalThis.EventSource = prev;
  });
});

describe("alerter", () => {
  test("覚えた設定を読み、条件を書くと端末に覚える", () => {
    localStorage.setItem(
      "sonae.alert",
      JSON.stringify({ notify: false, sound: true, speech: false }),
    );
    // 声の一覧は読めないことにする (外へつながない)
    const prevFetch = globalThis.fetch;
    globalThis.fetch = (async () =>
      new Response("", { status: 404 })) as unknown as typeof fetch;
    const a = new Alerter();
    const stop = a.start();
    expect(a.settings.sound).toBe(true);
    // 操作の前で自動再生も許していないので、音を鳴らせない
    expect(a.blocked).toBe(true);
    const seen: boolean[] = [];
    const dispose = root((d) => {
      effect(() => {
        seen.push(a.blocked);
      });
      return d;
    });
    a.unlock(false);
    expect(seen).toEqual([true, false]);
    a.setPrefs({ ...a.prefs });
    expect(localStorage.getItem("sonae.alert.prefs")).toBe(
      JSON.stringify(a.prefs),
    );
    dispose();
    stop();
    globalThis.fetch = prevFetch;
  });
});

describe("読み上げを聞く", () => {
  test("音が遅ければ待っていると分かり、取れなければ残りも端末の読み上げで読む", async () => {
    const g = globalThis as unknown as Record<string, unknown>;
    const spoken: string[] = [];
    g.SpeechSynthesisUtterance = class {
      volume = 1;
      onend: (() => void) | undefined;
      constructor(public text: string) {}
    };
    g.speechSynthesis = {
      speaking: false,
      getVoices: () => [],
      cancel: () => {},
      speak: (u: { text: string; onend?: () => void }) => {
        if (!u.text) return;
        spoken.push(u.text);
        setTimeout(() => u.onend?.(), 0);
      },
    };
    const realFetch = globalThis.fetch;
    const asked: string[] = [];
    const answers: ((r: Response) => void)[] = [];
    globalThis.fetch = ((_: string, init: RequestInit) => {
      asked.push((JSON.parse(String(init.body)) as { text: string }).text);
      return new Promise<Response>((r) => answers.push(r));
    }) as unknown as typeof fetch;
    const wait = (ms: number) => new Promise((r) => setTimeout(r, ms));
    const a = new Alerter();
    a.speech = { available: true, defaultSpeaker: 21, voice: 21, voices: [] };
    const n = noticeOf(quake(), NOW);
    if (!n) throw new Error("通知になりません");
    a.listen([n], n.url);
    expect([a.reading, a.listening, a.waiting]).toEqual([true, true, false]);
    await wait(350);
    expect(a.waiting).toBe(true);
    // 1 つ目が合成してよい文に無い (404)。残りは音が取れても端末の声のまま
    answers[0]?.(new Response("", { status: 404 }));
    for (const r of answers.slice(1)) r(new Response("wav"));
    await wait(100);
    expect(spoken).toEqual(asked);
    expect([a.reading, a.listening, a.waiting]).toEqual([false, false, false]);
    expect(a.readingOf).toBeNull();
    globalThis.fetch = realFetch;
    delete g.speechSynthesis;
    delete g.SpeechSynthesisUtterance;
  });
});

describe("kmoni-feed", () => {
  test("出していない間は読まず、出したら 1 秒ごとに読み、読めた 1 枚を出す", async () => {
    const made: FakeImage[] = [];
    class FakeImage {
      onload: (() => void) | null = null;
      onerror: (() => void) | null = null;
      referrerPolicy = "";
      private s = "";
      constructor() {
        made.push(this);
      }
      get src() {
        return this.s;
      }
      set src(v: string) {
        this.s = v;
        if (v) queueMicrotask(() => this.onload?.());
      }
    }
    const prev = globalThis.Image;
    globalThis.Image = FakeImage as unknown as typeof Image;
    const { signal } = await import("../../src/web/signal.ts");
    const active = signal(false);
    let feed!: ReturnType<typeof createKmoniFeed>;
    const dispose = root((d) => {
      feed = createKmoniFeed(() => active.value);
      return d;
    });
    await new Promise((r) => setTimeout(r, 20));
    expect(made).toHaveLength(0);
    active.value = true;
    await new Promise((r) => setTimeout(r, 1100));
    expect(made.length).toBeGreaterThanOrEqual(1);
    expect(feed.shown?.url).toContain("lmoni.bosai.go.jp");
    active.value = false;
    expect(feed.shown).toBeNull();
    dispose();
    globalThis.Image = prev;
  });
});

describe("push-client", () => {
  test("位置が無ければ現在地の市町村等を空にする", async () => {
    alerter.here = { code: "1310100" } as never;
    await trackHere(undefined);
    expect(alerter.here).toBeNull();
  });
});
