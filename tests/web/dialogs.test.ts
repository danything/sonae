import { afterEach, beforeEach, describe, expect, test } from "bun:test";

import { DEFAULT_PREFS } from "#lib/push.ts";

import type { App } from "../../src/web/app.ts";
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
import { when } from "../../src/web/when.ts";
import { h } from "../../src/web/h.ts";
import { mount as mountKmoni } from "../../src/web/kmoni/dialog.ts";
import {
  mount as mountMini,
  mountKmoniSlot,
} from "../../src/web/kmoni/mini.ts";
import { mount as mountPush } from "../../src/web/settings/push.ts";
import { webhookSection } from "../../src/web/settings/webhook.ts";
import { root, signal } from "../../src/web/signal.ts";
import { type Alerter, alerter } from "../../src/web/state/alerter.ts";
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
  const fakeAlerter = (): Alerter =>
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
      lastAskMs: undefined,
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
    const a = fakeAlerter();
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

describe("Web Push に登録してあるブラウザの「通知」の窓", () => {
  const endpoint = "https://fcm.googleapis.com/fcm/send/a";
  const names = ["PushManager", "Notification"] as const;
  const real = names.map((n) => Object.getOwnPropertyDescriptor(window, n));
  const worker = Object.getOwnPropertyDescriptor(navigator, "serviceWorker");
  const put = (o: object, name: string, value: unknown) =>
    Object.defineProperty(o, name, { configurable: true, value });
  const back = (o: object, name: string, d?: PropertyDescriptor) =>
    d ? Object.defineProperty(o, name, d) : Reflect.deleteProperty(o, name);
  let subscribed = true;
  /** サーバーが覚えている条件と、読む答えを止めておく鍵 */
  let saved = DEFAULT_PREFS;
  let gate: Promise<void>;
  beforeEach(() => {
    localStorage.clear();
    alerter.prefs = { ...DEFAULT_PREFS };
    subscribed = true;
    saved = { ...DEFAULT_PREFS, eew: "nearby" };
    gate = Promise.resolve();
    const sub = {
      endpoint,
      options: { applicationServerKey: new Uint8Array([1]).buffer },
      toJSON: () => ({ endpoint }),
      unsubscribe: async () => !(subscribed = false),
    };
    const reg = {
      pushManager: { getSubscription: async () => (subscribed ? sub : null) },
    };
    put(navigator, "serviceWorker", {
      ready: Promise.resolve(reg),
      getRegistration: async () => reg,
    });
    put(window, "PushManager", class {});
    put(
      window,
      "Notification",
      Object.assign(class {}, {
        permission: "granted",
        requestPermission: async () => "granted",
      }),
    );
    globalThis.fetch = (async (u: string, init?: RequestInit) => {
      if (u !== "/api/push") return new Response("", { status: 404 });
      if (init?.method === "PUT") {
        saved = JSON.parse(String(init.body)).prefs;
        return new Response("{}");
      }
      if (init?.method === "DELETE") return new Response("", { status: 500 });
      await gate;
      return Response.json({
        enabled: true,
        publicKey: "AQ",
        subscriptions: [{ endpoint, label: "", prefs: saved, createdAt: 0 }],
      });
    }) as unknown as typeof fetch;
  });
  afterEach(() => {
    for (const [i, n] of names.entries()) back(window, n, real[i]);
    back(navigator, "serviceWorker", worker);
    alerter.prefs = { ...DEFAULT_PREFS };
    localStorage.clear();
  });
  const open = () =>
    mountPush(document.body, { open: () => true, onclose: () => {}, alerter });
  const settle = async () => {
    for (let i = 0; i < 20; i++) await tick();
  };

  test("登録を読んでいる間に替えた条件を、前の条件で戻さずに送る", async () => {
    let read = () => {};
    gate = new Promise((r) => (read = r));
    const dispose = open();
    await settle();
    const eew = document.querySelector(
      '[data-testid="scope-eew"]',
    ) as HTMLSelectElement;
    eew.value = "off";
    eew.dispatchEvent(new Event("change", { bubbles: true }));
    read();
    await settle();
    expect(eew.value).toBe("off");
    expect(saved.eew).toBe("off");
    dispose();
  });

  test("解除の結果の文が残る", async () => {
    const dispose = open();
    await settle();
    const eew = document.querySelector(
      '[data-testid="scope-eew"]',
    ) as HTMLSelectElement;
    expect(eew.value).toBe("nearby");
    [...document.querySelectorAll("button")]
      .find((b) => b.textContent === "解除")
      ?.click();
    await settle();
    expect(document.body.textContent).toContain("解除できませんでした (500)");
    dispose();
  });
});

describe("窓の組 (dialogs)", () => {
  test("サーバーが描いた「出典と注意」をそのまま使い、about=1 で開き、閉じたら about を外した URL に置き換える。つながらずに閉じても、また開ける。強震モニタと通知は描く。data-dialog-open のボタンで開く", async () => {
    fakeFetch({
      "/api/push": { enabled: false },
      "/api/webhooks": { webhooks: [] },
    });
    const url = signal(new URL("http://localhost/?q=a1&about=1"));
    const went: [string, unknown][] = [];
    let offline = true;
    const app = {
      data: signal({ user: { subject: "u", name: "名前" }, snapshot: {} }),
      router: {
        url,
        goto: async (href: string, o: unknown) => {
          went.push([href, o]);
          if (offline) throw new Error("offline");
          url.value = new URL(href, "http://localhost/");
        },
      },
      live: { seeded: true, connected: true, statuses: [], relay: [] },
      alerter: {
        settings: { notify: false, sound: false, speech: false },
        prefs: { ...DEFAULT_PREFS },
        permission: "default",
        refreshPermission() {},
        setPrefs() {},
      },
    } as unknown as App;
    document.body.innerHTML = `<button data-dialog-open="push" id="p"><span id="in">通知</span></button><div data-mount="dialogs"><dialog class="c-about" closedby="any" aria-labelledby="about-title"><button type="button" class="modal-backdrop"></button><article class="modal-box"><div class="modal-foot"><button type="button" class="secondary">閉じる</button></div></article></dialog></div>`;
    const el = document.querySelector("[data-mount]") as HTMLElement;
    const about = el.querySelector("dialog.c-about");
    const dispose = mountDialogs(el, app);
    const dialogs = [...el.querySelectorAll("dialog")];
    expect(dialogs.map((d) => d.getAttribute("aria-labelledby"))).toEqual([
      "about-title",
      "kmoni-title",
      "push-title",
    ]);
    expect(dialogs[0]).toBe(about as HTMLDialogElement);
    expect(dialogs[1]?.querySelector("article")).not.toBeNull();
    expect(dialogs[0]?.open).toBe(true);
    const close = el.querySelector(".modal-foot button") as HTMLElement;
    close.click();
    await tick();
    expect(dialogOpen.value).toBe(false);
    url.value = new URL(url.value);
    expect(dialogs[0]?.open).toBe(true);
    offline = false;
    went.length = 0;
    close.click();
    await tick();
    expect(went).toEqual([["/?q=a1", { reset: false, replace: true }]]);
    expect(dialogs[0]?.open).toBe(false);
    (document.getElementById("in") as HTMLElement).click();
    expect(pushOpen.value).toBe(true);
    expect(dialogs[2]?.open).toBe(true);
    dialogs[2]?.close();
    expect(pushOpen.value).toBe(false);
    dispose();
    expect([...el.children]).toEqual([about as Element]);
  });
});
