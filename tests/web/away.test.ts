import { afterEach, beforeEach, expect, test } from "bun:test";

import { DEFAULT_PREFS, normalizePrefs } from "#lib/push.ts";

import { placesSection } from "../../src/web/settings/places.ts";
import { alerter } from "../../src/web/state/alerter.ts";
import {
  answerAway,
  awayNote,
  awayOffer,
  watchAway,
} from "../../src/web/state/away.ts";
import { root } from "../../src/web/signal.ts";
import { setAway } from "../../src/web/state/push-client.ts";

import { useDom } from "./dom.ts";

useDom();

const place = (code: string, name: string) => ({
  code,
  name,
  quake: null,
  office: null,
  ichiji: null,
  tsunami: [],
});
const kochi = place("3920100", "高知県高知市");
const muroto = place("3920200", "高知県室戸市");

const realFetch = globalThis.fetch;
const realWorker = Object.getOwnPropertyDescriptor(navigator, "serviceWorker");
let subscribed = true;
let calls: { path: string; body: Record<string, unknown> }[] = [];
let stop: (() => void) | undefined;
const tick = async () => {
  for (let i = 0; i < 20; i++) await new Promise((r) => setTimeout(r, 0));
};

beforeEach(() => {
  localStorage.clear();
  subscribed = true;
  calls = [];
  awayOffer.value = null;
  alerter.here = null;
  alerter.keepAway(null);
  alerter.prefs = normalizePrefs({ ...DEFAULT_PREFS, home: kochi });
  Object.defineProperty(navigator, "serviceWorker", {
    configurable: true,
    value: {
      getRegistration: async () => ({
        pushManager: {
          getSubscription: async () =>
            subscribed ? { endpoint: "https://push.example/a" } : null,
        },
      }),
    },
  });
  globalThis.fetch = (async (path: string, init: RequestInit) => {
    calls.push({ path, body: JSON.parse(String(init.body)) });
    return Response.json({ ok: true });
  }) as unknown as typeof fetch;
});
afterEach(() => {
  stop?.();
  stop = undefined;
  // 結果の文を残さない (状態はほかの試験と同じもの)
  void answerAway(false);
  alerter.keepAway(null);
  alerter.here = null;
  alerter.prefs = normalizePrefs(DEFAULT_PREFS);
  globalThis.fetch = realFetch;
  if (realWorker) Object.defineProperty(navigator, "serviceWorker", realWorker);
  else Reflect.deleteProperty(navigator, "serviceWorker");
});
const watch = () => {
  stop = root((dispose) => {
    watchAway();
    return dispose;
  });
};

test("足すと端末に覚えて購読に付け、消すと控えごと消える", async () => {
  expect(await setAway(muroto)).toContain("まで足しました");
  expect(alerter.conditions.places?.map((p) => p.code)).toEqual([muroto.code]);
  // そろえる設定と、覚える条件には入らない
  expect(alerter.prefs.places).toBeUndefined();
  expect(calls[0]?.path).toBe("/api/push/away");
  expect(Object.keys(calls[0]?.body ?? {}).toSorted()).toEqual([
    "endpoint",
    "place",
    "until",
  ]);
  const { sent } = alerter as unknown as { sent: Map<string, unknown> };
  sent.set("warning:away:VPWW55", { level: 3, digest: "x" });
  await setAway(null);
  expect(calls[1]?.body.place).toBeNull();
  expect(localStorage.getItem("sonae.away")).toBeNull();
  expect(sent.has("warning:away:VPWW55")).toBe(false);
});

test("公開モードでも足せ、送るのは市町村と期限だけ", async () => {
  document.documentElement.setAttribute("data-public", "");
  try {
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
    expect(box.textContent).toContain("現在地を今日だけ追加");
    await setAway(muroto);
    expect(calls).toEqual([
      {
        path: "/api/push/away",
        body: {
          endpoint: "https://push.example/a",
          place: muroto,
          until: alerter.away!.until,
        },
      },
    ]);
  } finally {
    document.documentElement.removeAttribute("data-public");
  }
});

test("ほかのタブで足した・消したお出かけ先に合わせる", async () => {
  await setAway(muroto);
  const raw = localStorage.getItem("sonae.away");
  await setAway(null);
  const halt = alerter.start();
  const tell = (newValue: string | null) =>
    window.dispatchEvent(
      Object.assign(new Event("storage"), { key: "sonae.away", newValue }),
    );
  tell(raw);
  expect(alerter.away?.place.code).toBe(muroto.code);
  const { sent } = alerter as unknown as { sent: Map<string, unknown> };
  sent.set("warning:away:VPWW55", { level: 3, digest: "x" });
  // 同じ所の期限だけが替わったら控えは残し、別の所か消したなら捨てる
  tell(raw);
  await setAway(muroto);
  expect(sent.has("warning:away:VPWW55")).toBe(true);
  await setAway(kochi);
  expect(sent.has("warning:away:VPWW55")).toBe(false);
  sent.set("warning:away:VPWW55", { level: 3, digest: "x" });
  tell(null);
  expect(alerter.away).toBeNull();
  expect(sent.has("warning:away:VPWW55")).toBe(false);
  halt();
});

test("登録した地域と違う所にいるときだけ聞き、同じ所では 1 日 1 回", async () => {
  watch();
  alerter.here = kochi;
  await tick();
  expect(awayOffer.value).toBeNull();
  alerter.here = muroto;
  await tick();
  expect(awayOffer.value?.code).toBe(muroto.code);
  // 答える前に位置が一度切れても、戻れば続けて出す
  alerter.here = null;
  await tick();
  expect(awayOffer.value).toBeNull();
  alerter.here = muroto;
  await tick();
  expect(awayOffer.value?.code).toBe(muroto.code);
  await answerAway(false);
  expect(calls).toEqual([]);
  alerter.here = null;
  await tick();
  alerter.here = muroto;
  await tick();
  expect(awayOffer.value).toBeNull();
});

test("受け取ると答えたら足し、もう聞かない", async () => {
  watch();
  alerter.here = muroto;
  await tick();
  await answerAway(true);
  expect(alerter.away?.place.code).toBe(muroto.code);
  expect(awayOffer.value).toBeNull();
  expect(awayNote.value).toContain("まで足しました");
});

test("Web Push に登録していない端末では聞かない", async () => {
  subscribed = false;
  watch();
  alerter.here = muroto;
  await tick();
  expect(awayOffer.value).toBeNull();
});
