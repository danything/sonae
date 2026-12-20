import { describe, expect, test } from "bun:test";

import { fetchPage, readBoot } from "../../src/web/boot.ts";
import { generate, generateCs } from "../../src/web/gen-icons.ts";
import { icon } from "../../src/web/icon.ts";
import { mount as mountMenu } from "../../src/web/menu.ts";
import { mount as mountTheme } from "../../src/web/parts/theme.ts";
import { signal } from "../../src/web/signal.ts";

import { useDom } from "./dom.ts";

useDom();

describe("boot", () => {
  test("埋め込んだ JSON を読む (逃がした < と U+2028 も)", () => {
    document.body.innerHTML = `<script type="application/json" id="boot">{"a":"\\u003c/script\\u003e\\u2028","n":null}</script>`;
    expect(readBoot<{ a: string; n: null }>()).toEqual({
      a: "</script>\u2028",
      n: null,
    });
  });

  test("無ければ投げる", () => {
    document.body.innerHTML = "";
    expect(() => readBoot()).toThrow();
  });

  test("/api/page を同じ query で読む", async () => {
    const asked: string[] = [];
    const fake = (async (u: string) => {
      asked.push(u);
      return new Response('{"user":null}', {
        headers: { "content-type": "application/json" },
      });
    }) as unknown as typeof fetch;
    expect(
      await fetchPage(new URL("http://localhost/?q=x&about=1"), fake),
    ).toEqual({ user: null } as never);
    expect(asked).toEqual(["/api/page?q=x&about=1"]);
  });
});

describe("icon", () => {
  test("Svelte 版と同じ属性の並びで描く", () => {
    const el = icon("search", 1);
    expect([...el.attributes].map((a) => `${a.name}=${a.value}`)).toEqual([
      "viewBox=0 0 24 24",
      "width=1rem",
      "height=1rem",
      "style=flex-shrink: 0",
      "aria-hidden=true",
    ]);
    expect(el.innerHTML).toBe(
      '<g fill="none" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round" stroke-width="2"><path d="m21 21l-4.34-4.34"></path><circle cx="11" cy="11" r="8"></circle></g>',
    );
    expect(el.firstElementChild?.namespaceURI).toBe(
      "http://www.w3.org/2000/svg",
    );
  });

  test("icons.gen.ts は gen-icons.ts の出力と同じ", async () => {
    expect(
      await Bun.file(
        new URL("../../src/web/icons.gen.ts", import.meta.url),
      ).text(),
    ).toBe(generate());
  });

  test("Icons.gen.cs (Razor の slice のアイコン) も gen-icons.ts の出力と同じ", async () => {
    expect(
      await Bun.file(
        new URL("../../dotnet/src/Sonae/Slices/Icons.gen.cs", import.meta.url),
      ).text(),
    ).toBe(generateCs());
  });
});

describe("menu", () => {
  const setup = (extra = "") => {
    document.body.innerHTML = `<button id="t" popovertarget="m">開く</button><div id="m" data-menu ${extra}><button class="menu-item" id="i1">一</button><button class="menu-item" id="i2">二</button></div>`;
    const el = document.getElementById("m") as HTMLElement;
    // happy-dom の popover に頼らず、開け閉めを数えて beforetoggle を送る
    const calls: string[] = [];
    const toggle = (newState: string) => {
      calls.push(newState === "open" ? "show" : "hide");
      el.dispatchEvent(Object.assign(new Event("beforetoggle"), { newState }));
    };
    el.showPopover = () => toggle("open");
    el.hidePopover = () => toggle("closed");
    return { el, calls, trigger: document.getElementById("t") as HTMLElement };
  };

  test("引き金と枠に Menu.svelte と同じ属性を付ける", () => {
    const { el, trigger } = setup('data-align="end"');
    const stop = mountMenu(el);
    expect(trigger.id).toBe("t");
    expect(trigger.getAttribute("aria-haspopup")).toBe("menu");
    expect(trigger.getAttribute("aria-expanded")).toBe("false");
    expect(trigger.getAttribute("aria-controls")).toBe("m");
    expect(el.getAttribute("popover")).toBe("manual");
    expect(el.getAttribute("role")).toBe("menu");
    expect(el.getAttribute("aria-labelledby")).toBe("t");
    expect(el.dataset.align).toBe("end");
    expect(el.dataset.side).toBe("bottom");
    expect(el.classList.contains("menu")).toBe(true);
    stop();
  });

  test("ナビには role を付けない", () => {
    const { el, trigger } = setup("data-nav");
    const stop = mountMenu(el);
    expect(el.hasAttribute("role")).toBe(false);
    expect(trigger.hasAttribute("aria-haspopup")).toBe(false);
    stop();
  });

  test("open を替えると枠を開け閉めし、項目を押すと閉じる", () => {
    const { el, calls, trigger } = setup();
    const open = signal(false);
    const stop = mountMenu(el, { open });
    open.value = true;
    expect(calls).toEqual(["show"]);
    expect(trigger.getAttribute("aria-expanded")).toBe("true");
    (document.getElementById("i1") as HTMLElement).click();
    expect(open.value).toBe(false);
    expect(calls).toEqual(["show", "hide"]);
    stop();
  });

  test("↓↑・Home・End で項目を辿る", () => {
    const { el } = setup();
    const stop = mountMenu(el);
    const i1 = document.getElementById("i1") as HTMLElement;
    const i2 = document.getElementById("i2") as HTMLElement;
    i1.focus();
    el.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }),
    );
    expect(document.activeElement).toBe(i2);
    el.dispatchEvent(
      new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }),
    );
    expect(document.activeElement).toBe(i1);
    el.dispatchEvent(
      new KeyboardEvent("keydown", { key: "End", bubbles: true }),
    );
    expect(document.activeElement).toBe(i2);
    el.dispatchEvent(
      new KeyboardEvent("keydown", { key: "Home", bubbles: true }),
    );
    expect(document.activeElement).toBe(i1);
    stop();
  });

  test("開いている間は Esc で閉じる", () => {
    const { el } = setup();
    const open = signal(false);
    const stop = mountMenu(el, { open });
    open.value = true;
    document.dispatchEvent(
      new KeyboardEvent("keydown", {
        key: "Escape",
        bubbles: true,
        cancelable: true,
      }),
    );
    expect(open.value).toBe(false);
    stop();
  });
});

describe("theme", () => {
  test("いまのテーマに印を付け、押すと当てる", () => {
    document.documentElement.dataset.themeMode = "system";
    document.body.innerHTML = `<div id="m"><button role="menuitemradio" data-theme-mode="dark">暗い</button><button data-theme-mode="system">端末</button></div>`;
    const stop = mountTheme(document.getElementById("m") as HTMLElement);
    const [dark, system] = [
      ...document.querySelectorAll<HTMLElement>("#m [data-theme-mode]"),
    ];
    expect(dark?.getAttribute("aria-checked")).toBe("false");
    expect(system?.getAttribute("aria-pressed")).toBe("true");
    dark?.click();
    expect(document.documentElement.dataset.theme).toBe("dark");
    expect(dark?.getAttribute("aria-checked")).toBe("true");
    expect(localStorage.getItem("sonae.theme")).toBe("dark");
    stop();
  });
});
