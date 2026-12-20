import { describe, expect, test } from "bun:test";

import { createRouter } from "../../src/web/router.ts";

import { useDom } from "./dom.ts";

useDom("http://localhost/");

const tick = () => new Promise((r) => setTimeout(r, 0));

describe("router", () => {
  test("同じオリジンのリンクを横取りし、読んでから URL を替え、題を知らせる", async () => {
    document.title = "sonae";
    document.body.innerHTML = '<a id="a" href="/?q=1">地震</a>';
    const loaded: string[] = [];
    const r = createRouter(async (to) => {
      loaded.push(to.search);
    });
    const after: string[] = [];
    r.afterNavigate((n) => after.push(`${n.type} ${n.to.search}`));
    (document.getElementById("a") as HTMLAnchorElement).click();
    await tick();
    expect(loaded).toEqual(["?q=1"]);
    expect(location.search).toBe("?q=1");
    expect(r.url.value.search).toBe("?q=1");
    expect(after).toEqual(["link ?q=1"]);
    expect(document.getElementById("svelte-announcer")?.textContent).toBe(
      "sonae",
    );
    r.stop();
  });

  test("ほかのオリジン・target・data-reload・修飾キーは横取りしない", async () => {
    document.body.innerHTML =
      '<a id="x" href="https://example.com/">外</a><a id="t" href="/?t=1" target="_blank">窓</a><div data-reload><a id="r" href="/?r=1">読み直す</a></div>';
    const loaded: string[] = [];
    const r = createRouter(async (to) => {
      loaded.push(to.href);
    });
    const prevented: boolean[] = [];
    document.addEventListener("click", (e) => {
      prevented.push(e.defaultPrevented);
      e.preventDefault();
    });
    for (const id of ["x", "t", "r"])
      (document.getElementById(id) as HTMLAnchorElement).click();
    (document.getElementById("r") as HTMLAnchorElement).dispatchEvent(
      new MouseEvent("click", {
        bubbles: true,
        cancelable: true,
        ctrlKey: true,
      }),
    );
    await tick();
    expect(loaded).toEqual([]);
    expect(prevented).toEqual([false, false, false, false]);
    r.stop();
  });

  test("goto の replace は履歴を足さず、読めなければ URL を替えずに投げる", async () => {
    const r = createRouter(async (to) => {
      if (to.searchParams.has("bad")) throw new Error("x");
    });
    const before = history.length;
    await r.goto("/?a=1", { replace: true });
    expect(history.length).toBe(before);
    expect(location.search).toBe("?a=1");
    await expect(r.goto("/?bad=1")).rejects.toThrow("x");
    expect(location.search).toBe("?a=1");
    r.stop();
  });

  test("reset: false は巻いた位置とフォーカスを動かさない。既定は先頭へ戻す", async () => {
    document.body.innerHTML = '<button id="b">x</button>';
    const r = createRouter();
    const button = document.getElementById("b") as HTMLButtonElement;
    button.focus();
    const scrolls: unknown[] = [];
    const orig = window.scrollTo;
    window.scrollTo = ((o: unknown) =>
      scrolls.push(o)) as typeof window.scrollTo;
    await r.goto("/?w=1", { reset: false });
    expect(document.activeElement).toBe(button);
    expect(scrolls).toEqual([]);
    await r.goto("/?w=2");
    expect(document.activeElement).not.toBe(button);
    expect(scrolls).toHaveLength(1);
    window.scrollTo = orig;
    r.stop();
  });

  test("戻ると、その履歴で控えた値を返す", async () => {
    const r = createRouter();
    let value = "one";
    const restored: string[] = [];
    r.snapshot({ capture: () => value, restore: (v) => restored.push(v) });
    await r.goto("/?p=1");
    value = "two";
    await r.goto("/?p=2");
    history.back();
    await new Promise((res) => setTimeout(res, 50));
    expect(location.search).toBe("?p=1");
    expect(r.url.value.search).toBe("?p=1");
    expect(restored).toEqual(["two"]);
    r.stop();
  });
});
