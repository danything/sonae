import { afterEach, describe, expect, test } from "bun:test";

import type { SourceStatus } from "#lib/model.ts";
import { DEFAULT_PREFS } from "#lib/push.ts";

import type { App } from "../../src/web/app.ts";
import { mount as mountAbout } from "../../src/web/dialogs/about.ts";
import { mount as mountDialogs } from "../../src/web/dialogs/index.ts";
import {
  aboutHref,
  closeDialogs,
  dialogOpen,
  kmoniMiniPref,
  kmoniOpen,
  miniShown,
  openDialog,
  pushOpen,
  setKmoniMini,
} from "../../src/web/dialogs/state.ts";
import { statusList } from "../../src/web/dialogs/status-list.ts";
import { when } from "../../src/web/dialogs/when.ts";
import { h } from "../../src/web/h.ts";
import { mount as mountKmoni } from "../../src/web/kmoni/dialog.ts";
import {
  mount as mountMini,
  mountKmoniSlot,
} from "../../src/web/kmoni/mini.ts";
import { mount as mountPush } from "../../src/web/settings/push.ts";
import { webhookSection } from "../../src/web/settings/webhook.ts";
import { root, signal } from "../../src/web/signal.ts";
import type { Alerter } from "../../src/web/state/alerter.ts";
import type { KmoniFeed } from "../../src/web/state/kmoni-feed.ts";

import { useDom } from "./dom.ts";

useDom();

const realFetch = globalThis.fetch;
afterEach(() => {
  globalThis.fetch = realFetch;
  document.body.innerHTML = "";
});

/** 道ごとの答えを返す偽の fetch (呼ばれた道と method を控える) */
function fakeFetch(routes: Record<string, unknown>): string[] {
  const asked: string[] = [];
  globalThis.fetch = (async (u: string, init?: RequestInit) => {
    const path = String(u);
    asked.push(`${init?.method ?? "GET"} ${path}`);
    const body = routes[path];
    if (body === undefined) return new Response("", { status: 404 });
    return new Response(JSON.stringify(body), {
      headers: { "content-type": "application/json" },
    });
  }) as unknown as typeof fetch;
  return asked;
}

const tick = () => new Promise((r) => setTimeout(r, 0));

const status = (over: Partial<SourceStatus> = {}): SourceStatus =>
  ({
    id: "p2p",
    state: "connected",
    transport: "websocket",
    lastError: "",
    ...over,
  }) as SourceStatus;

describe("when", () => {
  test("真の間だけ描き、偽になったら外す", () => {
    const on = signal(false);
    const div = root(() =>
      h(
        "div",
        null,
        "a",
        when(
          () => on.value,
          () => h("b", null, "b"),
        ),
        "c",
      ),
    );
    expect(div.textContent).toBe("ac");
    on.value = true;
    expect(div.innerHTML).toBe("a<b>b</b><!---->c");
    on.value = false;
    expect(div.textContent).toBe("ac");
  });
});

describe("受信の状態", () => {
  test("情報源が無ければ「受信を開始していません」、あれば行を出す", () => {
    const statuses = signal<SourceStatus[]>([]);
    const connected = signal(true);
    const dl = root(() =>
      statusList({
        connected: () => connected.value,
        statuses: () => statuses.value,
        relay: () => [],
      }),
    );
    expect(dl.getAttribute("class")).toBe("side-list status c-status");
    expect(dl.textContent).toContain("受信を開始していません");
    statuses.value = [status()];
    expect(dl.textContent).not.toContain("受信を開始していません");
    expect(dl.querySelectorAll(".side-item")).toHaveLength(2);
    connected.value = false;
    expect(dl.querySelector("dd")?.className).toBe("side-sub bad");
    expect(dl.querySelector("dd")?.textContent).toBe("再接続しています");
  });
});

describe("窓の開け閉め", () => {
  test("開く関数と、自動で開くときに閉じる関数", () => {
    expect(dialogOpen.value).toBe(false);
    openDialog("push");
    openDialog("kmoni");
    expect([pushOpen.value, kmoniOpen.value, dialogOpen.value]).toEqual([
      true,
      true,
      true,
    ]);
    closeDialogs();
    expect(dialogOpen.value).toBe(false);
  });

  test("出典と注意のリンクはいまの query を残す", () => {
    expect(aboutHref(new URL("http://localhost/?q=a1"))).toBe("/?q=a1&about=1");
  });

  test("小さな枠を隠したのを端末に覚える", () => {
    setKmoniMini(false);
    expect(localStorage.getItem("sonae.kmoni.mini")).toBe("off");
    setKmoniMini(true);
    expect(kmoniMiniPref.value).toBe(true);
    expect(localStorage.getItem("sonae.kmoni.mini")).toBeNull();
  });
});

describe("出典と注意", () => {
  test("AXIS を受けている間だけ注意文と出典を足し、読み上げの声の出典も出す", () => {
    const statuses = signal<SourceStatus[]>([]);
    const credits = signal<string[]>([]);
    const open = signal(false);
    const dispose = mountAbout(document.body, {
      open: () => open.value,
      onclose: () => {},
      connected: () => true,
      statuses: () => statuses.value,
      relay: () => [],
      voiceCredits: () => credits.value,
    });
    const q = (id: string) => document.querySelector(`[data-testid="${id}"]`);
    const dialog = document.querySelector("dialog");
    expect(dialog?.getAttribute("aria-labelledby")).toBe("about-title");
    expect(dialog?.getAttribute("class")).toBe("c-about");
    expect(q("axis-notice")).toBeNull();
    expect(q("map-legend")?.children.length).toBeGreaterThan(0);
    expect(q("credits")?.textContent).not.toContain("読み上げの声");
    statuses.value = [status({ id: "axis", state: "connecting" } as never)];
    credits.value = ["VOICEVOX:剣崎雌雄"];
    expect(q("axis-notice")).not.toBeNull();
    expect(document.body.textContent).toContain("AXIS (合同会社プリオリス)");
    expect(q("voice-credit")?.textContent).toBe(
      "読み上げの声: VOICEVOX:剣崎雌雄",
    );
    dispose();
    expect(document.querySelector("dialog")).toBeNull();
  });

  test("閉じたら、開いているときだけ onclose を呼ぶ", () => {
    const open = signal(true);
    let closed = 0;
    mountAbout(document.body, {
      open: () => open.value,
      onclose: () => closed++,
      connected: () => true,
      statuses: () => [],
      relay: () => [],
      voiceCredits: () => [],
    });
    const dialog = document.querySelector("dialog") as HTMLDialogElement;
    expect(dialog.open).toBe(true);
    (document.querySelector(".modal-foot button") as HTMLElement).click();
    expect(closed).toBe(1);
    open.value = false;
    dialog.dispatchEvent(new Event("close"));
    expect(closed).toBe(1);
  });
});

/** 偽の強震モニタの仕組み (読まない) */
function fakeFeed() {
  const s = {
    shown: signal<{ url: string; at: string } | null>(null),
    playing: signal(true),
    failing: signal(false),
    still: signal(false),
    opened: 0,
  };
  const feed = {
    get shown() {
      return s.shown.value;
    },
    get playing() {
      return s.playing.value;
    },
    set playing(v: boolean) {
      s.playing.value = v;
    },
    get still() {
      return s.still.value;
    },
    get failing() {
      return s.failing.value;
    },
    opened() {
      s.opened++;
    },
  } as KmoniFeed;
  return { s, feed };
}

describe("強震モニタの窓", () => {
  test("開いている間だけ図を出し、開くたびに opened を呼び、▶/⏸ で止める", () => {
    const { s, feed } = fakeFeed();
    const open = signal(false);
    const mini = signal(true);
    mountKmoni(document.body, {
      open: () => open.value,
      onclose: () => (open.value = false),
      feed,
      mini: () => mini.value,
      setMini: (on) => (mini.value = on),
    });
    const q = (id: string) =>
      document.querySelector<HTMLElement>(`[data-testid="${id}"]`);
    expect(q("kmoni-figure")).toBeNull();
    open.value = true;
    expect(s.opened).toBe(1);
    expect(q("kmoni-figure")).not.toBeNull();
    expect(q("kmoni-shindo")).toBeNull();
    s.shown.value = {
      url: "https://example.invalid/a.gif",
      at: "2026-12-20T00:00:01.000Z",
    };
    expect(q("kmoni-shindo")?.getAttribute("src")).toBe(
      "https://example.invalid/a.gif",
    );
    expect(q("kmoni-time")?.textContent).toContain("地表のリアルタイム震度・");
    expect(q("kmoni-play")?.getAttribute("aria-label")).toBe(
      "自動の再読み込みを止める",
    );
    q("kmoni-play")?.click();
    expect(s.playing.value).toBe(false);
    expect(q("kmoni-play")?.getAttribute("aria-label")).toBe(
      "1 秒ごとに再読み込み",
    );
    s.failing.value = true;
    expect(q("kmoni-fail")?.textContent).toContain("の画像を出しています");
    const pref = q("kmoni-mini-pref") as HTMLInputElement;
    expect(pref.checked).toBe(true);
    pref.checked = false;
    pref.dispatchEvent(new Event("change"));
    expect(mini.value).toBe(false);
  });
});

describe("小さな強震モニタ", () => {
  test("止まっていれば ▶、読めていなければ注意、隠すボタンは渡したときだけ", () => {
    const { s, feed } = fakeFeed();
    const hide = signal<(() => void) | undefined>(undefined);
    let opened = 0;
    mountMini(document.body, {
      feed,
      onopen: () => opened++,
      onhide: () => hide.value,
    });
    const q = (id: string) =>
      document.querySelector<HTMLElement>(`[data-testid="${id}"]`);
    expect(q("kmoni-mini-play")).toBeNull();
    expect(q("kmoni-mini-hide")).toBeNull();
    s.playing.value = false;
    q("kmoni-mini-play")?.click();
    expect(s.playing.value).toBe(true);
    expect(q("kmoni-mini-play")).toBeNull();
    s.failing.value = true;
    expect(q("kmoni-mini-fail")).not.toBeNull();
    expect(
      document.querySelector(".open")?.getAttribute("aria-label"),
    ).toContain("読めていません");
    let hidden = 0;
    hide.value = () => hidden++;
    q("kmoni-mini-hide")?.click();
    expect(hidden).toBe(1);
    (document.querySelector(".open") as HTMLElement).click();
    expect(opened).toBe(1);
  });

  test("置き場所は、出すときだけ枠を足す (スマホの形は地図のタブだけ)", () => {
    const mapTab = signal(false);
    const slot = mountKmoniSlot(document.body, {
      eew: () => false,
      phone: () => true,
      mapTab: () => mapTab.value,
    });
    expect(document.querySelector(".kmoni-slot")).toBeNull();
    expect(miniShown.value).toBe(false);
    mapTab.value = true;
    expect(slot.slot.value?.className).toBe("kmoni-slot");
    expect(miniShown.value).toBe(true);
    expect(document.querySelector('[data-testid="kmoni-mini-hide"]')).not.toBe(
      null,
    );
    slot.dispose();
    expect(document.querySelector(".kmoni-slot")).toBeNull();
    expect(miniShown.value).toBe(false);
  });
});

describe("Webhook の節", () => {
  test("開いたら読み、ホストだけを並べる", async () => {
    const asked = fakeFetch({
      "/api/webhooks": {
        webhooks: [
          { id: 1, host: "discord.com", lastStatus: null, lastSentAt: null },
        ],
      },
    });
    const open = signal(false);
    const frag = root(() =>
      webhookSection({ open: () => open.value, prefs: () => DEFAULT_PREFS }),
    );
    document.body.append(frag);
    expect(document.querySelector('[data-testid="webhook-list"]')).toBeNull();
    open.value = true;
    await tick();
    await tick();
    expect(asked).toContain("GET /api/webhooks");
    expect(
      document.querySelector('[data-testid="webhook-list"] .host')?.textContent,
    ).toBe("discord.com");
  });
});

describe("通知の窓", () => {
  const alerter = (): Alerter =>
    ({
      settings: { notify: false, sound: false, speech: false },
      prefs: { ...DEFAULT_PREFS },
      here: null,
      speech: undefined,
      permission: "default",
      notifying: false,
      alerting: false,
      canSpeak: true,
      voicevox: false,
      voiceId: undefined,
      lastAskMs: undefined,
      credits: [],
      refreshPermission() {},
      setPrefs(this: { prefs: unknown }, p: unknown) {
        this.prefs = p;
      },
      setSettings() {},
      preview() {},
    }) as unknown as Alerter;

  test("開いたら読み、VAPID の鍵が無ければそう出す。条件を変えたら端末に覚える", async () => {
    fakeFetch({
      "/api/push": { enabled: false },
      "/api/webhooks": { webhooks: [] },
      "/areas/cities.json": {},
      "/areas/quake-areas.geojson": { features: [] },
    });
    const a = alerter();
    const open = signal(false);
    mountPush(document.body, {
      open: () => open.value,
      onclose: () => (open.value = false),
      alerter: a,
    });
    expect(document.querySelector("dialog")?.getAttribute("class")).toBe(
      "c-push",
    );
    expect(document.body.textContent).toContain("読んでいます…");
    open.value = true;
    for (let i = 0; i < 5; i++) await tick();
    expect(document.body.textContent).toContain(
      "サーバーに VAPID の鍵が入っていないので",
    );
    expect(document.body.textContent).toContain(
      "オンにすると、通知の許可を聞きます。",
    );
    const eew = document.querySelector<HTMLSelectElement>(
      '[data-testid="scope-eew"]',
    ) as HTMLSelectElement;
    expect(eew.value).toBe(DEFAULT_PREFS.eew);
    eew.value = "off";
    eew.dispatchEvent(new Event("change", { bubbles: true }));
    expect((a.prefs as { eew: string }).eew).toBe("off");
    expect(
      document.querySelector('[data-testid="prefs-status"]')?.textContent,
    ).toContain("保存しました");
  });
});

describe("窓の組 (dialogs)", () => {
  test("about=1 で開き、閉じたら about を外した URL に置き換える。data-dialog-open のボタンで開く", async () => {
    fakeFetch({
      "/api/push": { enabled: false },
      "/api/webhooks": { webhooks: [] },
    });
    const url = signal(new URL("http://localhost/?q=a1&about=1"));
    const went: [string, unknown][] = [];
    const app = {
      data: signal({ user: { subject: "u", name: "名前" }, snapshot: {} }),
      router: {
        url,
        goto: async (href: string, o: unknown) => {
          went.push([href, o]);
          url.value = new URL(href, "http://localhost/");
        },
      },
      live: { seeded: true, connected: true, statuses: [], relay: [] },
      alerter: {
        settings: { notify: false, sound: false, speech: false },
        prefs: { ...DEFAULT_PREFS },
        permission: "default",
        credits: [],
        refreshPermission() {},
        setPrefs() {},
      },
    } as unknown as App;
    document.body.innerHTML = `<button data-dialog-open="push" id="p"><span id="in">通知</span></button><div data-mount="dialogs"></div>`;
    const el = document.querySelector("[data-mount]") as HTMLElement;
    const dispose = mountDialogs(el, app);
    const dialogs = [...el.querySelectorAll("dialog")];
    expect(dialogs.map((d) => d.getAttribute("aria-labelledby"))).toEqual([
      "about-title",
      "kmoni-title",
      "push-title",
    ]);
    expect(dialogs[0]?.open).toBe(true);
    dialogs[0]?.close();
    await tick();
    expect(went).toEqual([["/?q=a1", { reset: false, replace: true }]]);
    expect(dialogs[0]?.open).toBe(false);
    (document.getElementById("in") as HTMLElement).click();
    expect(pushOpen.value).toBe(true);
    expect(dialogs[2]?.open).toBe(true);
    dialogs[2]?.close();
    expect(pushOpen.value).toBe(false);
    dispose();
    expect(el.children).toHaveLength(0);
  });
});
