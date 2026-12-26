import { describe, expect, test } from "bun:test";

import { createRouter } from "../../src/web/router.ts";

import { useDom } from "./dom.ts";

useDom("http://localhost/");

/**
 * Navigation API のまね (happy-dom には無い)。リンクを押すと navigate を出し (ブラウザと同じく、外のオリジンは canIntercept が偽、
 * target のあるリンクは出さない)、横取りされたら URL を替えてから handler を待つ
 */
/** いま使っているまね (前の試験のまねはリンクを拾わない) */
let active: FakeNav | undefined;

class FakeNav extends EventTarget {
  entries: { url: string; state: unknown }[] = [
    { url: location.href, state: undefined },
  ];
  index = 0;
  /** 最後に横取りしたときの options (scroll・focusReset) */
  last: NavigationInterceptOptions | undefined;

  constructor() {
    super();
    document.addEventListener("click", (e) => {
      if (active !== this || e.defaultPrevented) return;
      const a = (e.target as Element).closest("a");
      if (!a || a.target || (e as MouseEvent).ctrlKey) return;
      e.preventDefault();
      void this.fire(a.href, "push", undefined, a).catch(() => {});
    });
  }

  get currentEntry() {
    const e = this.entries[this.index];
    return { url: e?.url, getState: () => e?.state } as never;
  }

  updateCurrentEntry(o: { state: unknown }) {
    const e = this.entries[this.index];
    if (e) e.state = o.state;
  }

  navigate(url: string, o: { history?: string; info?: unknown } = {}) {
    const href = new URL(url, location.href).href;
    return {
      finished: this.fire(
        href,
        o.history === "replace" ? "replace" : "push",
        o.info,
      ),
    };
  }

  back() {
    return {
      finished: this.fire(this.entries[this.index - 1]!.url, "traverse"),
    };
  }

  async fire(href: string, type: string, info?: unknown, source?: Element) {
    const to = new URL(href);
    let handler: (() => Promise<void>) | undefined;
    const event = Object.assign(new Event("navigate"), {
      canIntercept: to.origin === location.origin,
      hashChange: false,
      downloadRequest: null,
      formData: null,
      destination: { url: href },
      navigationType: type,
      info,
      sourceElement: source ?? null,
      intercept: (o: NavigationInterceptOptions) => {
        this.last = o;
        handler = o.handler as never;
      },
    });
    this.dispatchEvent(event);
    if (!handler) return;
    if (type === "push") {
      this.entries.splice(this.index + 1);
      this.entries.push({ url: href, state: undefined });
      this.index++;
      history.pushState(null, "", href);
    } else if (type === "replace") {
      this.entries[this.index] = { url: href, state: undefined };
      history.replaceState(null, "", href);
    } else {
      this.index--;
      history.replaceState(null, "", href);
    }
    await handler();
  }
}

const fake = () => {
  const n = new FakeNav();
  active = n;
  return [n, n as unknown as Navigation] as const;
};

describe("router", () => {
  test("同じページへのリンクを横取りし、読んでから画面の URL を替え、題を知らせる", async () => {
    document.title = "sonae";
    document.body.innerHTML = '<a id="a" href="/?q=1">地震</a>';
    const [, nav] = fake();
    const loaded: string[] = [];
    const r = createRouter(async (to) => {
      loaded.push(to.search);
    }, nav);
    const after: string[] = [];
    r.afterNavigate((n) => after.push(`${n.type} ${n.to.search}`));
    (document.getElementById("a") as HTMLAnchorElement).click();
    await new Promise((res) => setTimeout(res, 0));
    expect(loaded).toEqual(["?q=1"]);
    expect(location.search).toBe("?q=1");
    expect(r.url.value.search).toBe("?q=1");
    expect(after).toEqual(["link ?q=1"]);
    expect(document.getElementById("route-announcer")?.textContent).toBe(
      "sonae",
    );
    r.stop();
  });

  test("読んでいる間は行き先を pending に出し、URL を替えるのと同時に消す。読めなければ消す", async () => {
    const [, nav] = fake();
    const seen: string[] = [];
    const r = createRouter(async (to) => {
      seen.push(
        `${r.pending.value?.search} ${r.url.value.search === to.search}`,
      );
      if (to.searchParams.has("bad")) throw new Error("x");
    }, nav);
    await r.goto("/?w=1");
    expect(seen).toEqual(["?w=1 false"]);
    expect(r.pending.value).toBeNull();
    expect(r.url.value.search).toBe("?w=1");
    await expect(r.goto("/?bad=1")).rejects.toThrow("x");
    expect(r.pending.value).toBeNull();
    expect(r.url.value.search).toBe("?w=1");
    r.stop();
  });

  test("ほかのオリジン・ほかのページ・data-reload は横取りしない", async () => {
    document.body.innerHTML =
      '<a id="x" href="https://example.com/">外</a><a id="p" href="/privacy">別のページ</a><div data-reload><a id="r" href="/?r=1">読み直す</a></div>';
    const [f, nav] = fake();
    const loaded: string[] = [];
    const r = createRouter(async (to) => {
      loaded.push(to.href);
    }, nav);
    for (const id of ["x", "p", "r"])
      await f.fire(
        (document.getElementById(id) as HTMLAnchorElement).href,
        "push",
        undefined,
        document.getElementById(id)!,
      );
    expect(loaded).toEqual([]);
    expect(f.last).toBeUndefined();
    r.stop();
  });

  test("goto の replace は履歴を足さず、読めなければ画面の URL を替えずに投げる", async () => {
    const [f, nav] = fake();
    const r = createRouter(async (to) => {
      if (to.searchParams.has("bad")) throw new Error("x");
    }, nav);
    const before = f.entries.length;
    await r.goto("/?a=1", { replace: true });
    expect(f.entries.length).toBe(before);
    expect(location.search).toBe("?a=1");
    await expect(r.goto("/?bad=1")).rejects.toThrow("x");
    expect(r.url.value.search).toBe("?a=1");
    r.stop();
  });

  test("reset: false は巻いた位置とフォーカスをブラウザに任せない。既定は任せる", async () => {
    const [f, nav] = fake();
    const r = createRouter(undefined, nav);
    await r.goto("/?w=1", { reset: false });
    expect(f.last?.scroll).toBe("manual");
    expect(f.last?.focusReset).toBe("manual");
    await r.goto("/?w=2");
    expect(f.last?.scroll).toBe("after-transition");
    expect(f.last?.focusReset).toBe("after-transition");
    r.stop();
  });

  test("読んでいる間もブラウザの移動は終わらせ (読み込み中の印を出さない)、goto は読み終わるまで待つ", async () => {
    document.body.innerHTML =
      '<div data-reset="false"><a id="a" href="/?q=1">地震</a></div>';
    const [f, nav] = fake();
    let answer = () => {};
    const r = createRouter(
      () => new Promise<void>((res) => (answer = res)),
      nav,
    );
    const a = document.getElementById("a") as HTMLAnchorElement;
    await f.fire(a.href, "push", undefined, a);
    expect(location.search).toBe("?q=1");
    expect(r.pending.value?.search).toBe("?q=1");
    answer();
    let done = false;
    const went = r.goto("/?q=2", { reset: false }).then(() => (done = true));
    await new Promise((res) => setTimeout(res, 0));
    expect(done).toBe(false);
    answer();
    await went;
    expect(r.url.value.search).toBe("?q=2");
    r.stop();
  });

  test("戻ると、その履歴の項目に控えた値を返す", async () => {
    const [f, nav] = fake();
    const r = createRouter(undefined, nav);
    let value = "one";
    const restored: string[] = [];
    r.snapshot({ capture: () => value, restore: (v) => restored.push(v) });
    await r.goto("/?p=1");
    value = "two";
    await r.goto("/?p=2");
    await f.back().finished;
    await new Promise((res) => setTimeout(res, 0));
    expect(location.search).toBe("?p=1");
    expect(r.url.value.search).toBe("?p=1");
    expect(restored).toEqual(["two"]);
    r.stop();
  });

  test("Navigation API が無ければ横取りしない", async () => {
    active = undefined;
    document.body.innerHTML = '<a id="a" href="/?q=9">地震</a>';
    const loaded: string[] = [];
    const r = createRouter(async (to) => {
      loaded.push(to.search);
    }, undefined);
    const prevented: boolean[] = [];
    const seen = (e: Event) => {
      prevented.push(e.defaultPrevented);
      e.preventDefault();
    };
    document.addEventListener("click", seen);
    (document.getElementById("a") as HTMLAnchorElement).click();
    document.removeEventListener("click", seen);
    expect(prevented).toEqual([false]);
    expect(loaded).toEqual([]);
    r.stop();
  });
});
