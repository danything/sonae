import { afterEach, beforeEach, describe, expect, test } from "bun:test";

import { DEFAULT_PREFS, normalizePrefs, type PushPrefs } from "#lib/push.ts";

import { only } from "../../src/web/page/client.ts";
import { alerter } from "../../src/web/state/alerter.ts";
import { Sync } from "../../src/web/state/sync.ts";

import { useDom } from "./dom.ts";

useDom();

const home = (code: string, name: string) => ({
  code,
  name,
  quake: null,
  office: null,
  ichiji: null,
});
const tokyo = home("1310100", "東京都千代田区");
const maebashi = home("1020100", "群馬県前橋市");
const prefs = (over: Partial<PushPrefs> = {}) =>
  normalizePrefs({ ...DEFAULT_PREFS, ...over });

type Body = {
  who: string;
  create?: true;
  changes: Record<string, unknown>;
  age: Record<string, number>;
};
interface Saved {
  prefs: PushPrefs;
  only: string | null;
  rev: number;
}

const realFetch = globalThis.fetch;
/** 偽のサーバー (1 人ぶん)。`down` ならつながらない */
const cloud: { saved: Saved | null; down: boolean; calls: Body[] } = {
  saved: null,
  down: false,
  calls: [],
};
const savedHome = () => cloud.saved?.prefs.home?.code;
const tick = async () => {
  for (let i = 0; i < 20; i++) await new Promise((r) => setTimeout(r, 0));
};

beforeEach(() => {
  localStorage.clear();
  alerter.prefs = prefs();
  only.value = null;
  Object.assign(cloud, { saved: null, down: false, calls: [] });
  globalThis.fetch = (async (_: string, init: RequestInit) => {
    if (cloud.down) throw new TypeError("offline");
    const b = JSON.parse(String(init.body)) as Body;
    cloud.calls.push(b);
    if (init.method === "DELETE") cloud.saved = null;
    else if ((cloud.saved === null) === (b.create === true)) {
      const cur = cloud.saved ?? { prefs: prefs(), only: null, rev: 0 };
      const { home: h, scopes, only: o } = b.changes;
      cloud.saved = {
        prefs: normalizePrefs({
          ...((scopes as PushPrefs | undefined) ?? cur.prefs),
          home: h === undefined ? cur.prefs.home : h,
        }),
        only: o === undefined ? cur.only : (o as string | null),
        rev: cur.rev + 1,
      };
    }
    return Response.json({ who: "me", settings: cloud.saved });
  }) as unknown as typeof fetch;
});
afterEach(() => {
  globalThis.fetch = realFetch;
});

const hello = (s: Sync) => s.receive({ who: "me", settings: cloud.saved });
/** 人が条件を替える (「通知」の窓と同じ順) */
const edit = (s: Sync, next: PushPrefs) => {
  const before = alerter.prefs;
  alerter.setPrefs(next);
  return s.edited(
    { prefs: before, only: null },
    { prefs: alerter.prefs, only: null },
  );
};

describe("端末どうしでそろえる", () => {
  test("前の版で覚えた端末の設定から作り、替えたら送り、ほかの端末の変更を受ける", async () => {
    alerter.setPrefs(prefs({ home: tokyo }));
    const s = new Sync();
    expect(s.state).toBe("none");
    hello(s);
    await tick();
    expect(s.state).toBe("synced");
    expect(savedHome()).toBe(tokyo.code);

    expect(await edit(s, prefs({ home: tokyo, eew: "off" }))).toBe(
      "保存しました",
    );
    expect(Object.keys(cloud.calls.at(-1)?.changes ?? {})).toEqual(["scopes"]);
    s.setOnly("quake");
    await tick();
    expect(cloud.saved?.only).toBe("quake");

    // ほかの端末で替えた
    s.receive({
      who: "me",
      settings: { prefs: prefs({ home: maebashi }), only: null, rev: 9 },
    });
    await tick();
    expect(alerter.prefs.home?.code).toBe(maebashi.code);
    expect(alerter.prefs.eew).toBe("everywhere");
    expect(only.value).toBeNull();
    expect(localStorage.getItem("sonae.list.only")).toBeNull();
  });

  test("つながらない間に替えたものは、開き直しても残り、つながったら送る", async () => {
    alerter.setPrefs(prefs({ home: tokyo }));
    const s = new Sync();
    hello(s);
    await tick();
    cloud.down = true;
    expect(await edit(s, prefs({ home: maebashi }))).toContain(
      "この端末に保存しました",
    );
    expect(alerter.prefs.home?.code).toBe(maebashi.code);

    // 開き直す。サーバーの前の地域には戻さない
    cloud.down = false;
    const again = new Sync();
    expect(again.state).toBe("synced");
    hello(again);
    await tick();
    expect(alerter.prefs.home?.code).toBe(maebashi.code);
    expect(savedHome()).toBe(maebashi.code);
    const age = cloud.calls.at(-1)?.age ?? {};
    expect(Object.keys(age)).toEqual(["home"]);
    expect(age.home).toBeGreaterThanOrEqual(0);
  });

  test("違えば何も替えずに待ち、選んだほうにそろえる", async () => {
    cloud.saved = { prefs: prefs({ home: maebashi }), only: null, rev: 1 };
    alerter.setPrefs(prefs({ home: tokyo }));
    const s = new Sync();
    hello(s);
    await tick();
    expect(s.state).toBe("ask");
    expect(alerter.prefs.home?.code).toBe(tokyo.code);
    expect(cloud.calls).toEqual([]);
    s.choose("here");
    await tick();
    expect(s.state).toBe("synced");
    expect(savedHome()).toBe(tokyo.code);

    localStorage.removeItem("sonae.sync");
    alerter.setPrefs(prefs({ home: maebashi }));
    const t = new Sync();
    hello(t);
    await tick();
    expect(t.state).toBe("ask");
    t.choose("others");
    await tick();
    expect(t.state).toBe("synced");
    expect(alerter.prefs.home?.code).toBe(tokyo.code);
    // 変更は無いが、このブラウザの購読を合わせるために 1 回送る
    expect(cloud.calls.at(-1)?.changes).toEqual({});
  });

  test("消したら端末の設定は残し、替えても送らない。もう一度そろえられる", async () => {
    alerter.setPrefs(prefs({ home: tokyo }));
    const s = new Sync();
    hello(s);
    await tick();
    expect(await s.forget()).toContain("消しました");
    hello(s);
    await tick();
    expect(s.state).toBe("off");
    expect(savedHome()).toBeUndefined();
    expect(edit(s, prefs({ home: maebashi }))).toBeNull();
    await tick();
    expect(savedHome()).toBeUndefined();
    expect(new Sync().state).toBe("off");
    s.resume();
    await tick();
    expect(s.state).toBe("synced");
    expect(savedHome()).toBe(maebashi.code);
  });

  test("ログインせずに登録した購読は、どちらの設定を使うか決まってから 1 度だけ移す", async () => {
    const real = Object.getOwnPropertyDescriptor(navigator, "serviceWorker");
    const sub = {
      endpoint: "https://push.example/a",
      toJSON: () => ({ a: 1 }),
    };
    const getSubscription = async () => sub;
    Object.defineProperty(navigator, "serviceWorker", {
      configurable: true,
      value: {
        getRegistration: async () => ({ pushManager: { getSubscription } }),
      },
    });
    const settings = globalThis.fetch;
    const moves: unknown[] = [];
    let status = 500;
    globalThis.fetch = (async (path: string, init: RequestInit) => {
      if (path === "/api/push") return Response.json({ subscriptions: [] });
      if (path !== "/api/settings/push") return settings(path, init);
      moves.push(JSON.parse(String(init.body)));
      return Response.json({ moved: status === 200 }, { status });
    }) as unknown as typeof fetch;
    try {
      cloud.saved = { prefs: prefs({ home: maebashi }), only: null, rev: 1 };
      alerter.setPrefs(prefs({ home: tokyo }));
      const s = new Sync();
      hello(s);
      await tick();
      expect(s.state).toBe("ask");
      expect(moves).toEqual([]);
      // 移せなかったら、次に確かめるときにやり直す
      s.choose("others");
      await tick();
      expect(moves[0]).toEqual({ who: "me", subscription: { a: 1 } });
      expect(s.note).toBe("");
      status = 200;
      moves.length = 0;
      hello(s);
      await tick();
      expect(s.note).toContain("あなたの設定に合わせました");
      hello(s);
      await tick();
      expect(moves).toHaveLength(1);

      // そろえていない (消した) ときも移す
      await s.forget();
      const off = new Sync();
      hello(off);
      await tick();
      expect(off.state).toBe("off");
      expect(moves).toHaveLength(2);
    } finally {
      if (real) Object.defineProperty(navigator, "serviceWorker", real);
      else Reflect.deleteProperty(navigator, "serviceWorker");
    }
  });

  test("サーバーから何も届かなければ (信頼するネットワーク・前の版のサーバー)、端末だけで使える", async () => {
    const s = new Sync();
    expect(edit(s, prefs({ home: tokyo }))).toBeNull();
    s.setOnly("weather");
    await tick();
    expect(s.state).toBe("none");
    expect(cloud.calls).toEqual([]);
    expect(localStorage.getItem("sonae.list.only")).toBe("weather");
  });
});
