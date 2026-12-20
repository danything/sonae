import { afterAll, afterEach, describe, expect, test } from "bun:test";

import type { Eew, Quake } from "#lib/model.ts";

import type { App } from "../../src/web/app.ts";
import type { PageData } from "../../src/web/boot.ts";
import { h } from "../../src/web/h.ts";
import { show, when } from "../../src/web/page/dom.ts";
import { deps as mapDeps } from "../../src/web/map/quake-map.ts";
import { mount as mountPage } from "../../src/web/page/index.ts";
import { calendar } from "../../src/web/parts/calendar.ts";
import { row } from "../../src/web/parts/row.ts";
import { searchField } from "../../src/web/parts/search-field.ts";
import { createRouter } from "../../src/web/router.ts";
import { root, signal } from "../../src/web/signal.ts";
import { Alerter } from "../../src/web/state/alerter.ts";
import { Live } from "../../src/web/state/live.ts";
import { eew, quake } from "../events.ts";

import { useDom } from "./dom.ts";

useDom();
// 地図は map.test.ts で見る。ここでは描けない地図 (一言だけ) にして、ほかの試験が差し替えた MapLibre を使わない
mapDeps.webgl = () => false;

// 外へは読みに行かない (市町村の表・強震モニタの画像など)
const realFetch = globalThis.fetch;
globalThis.fetch = (async () =>
  new Response("", { status: 404 })) as unknown as typeof fetch;
afterAll(() => {
  globalThis.fetch = realFetch;
});
afterEach(() => {
  document.body.innerHTML = "";
});

const tick = () => new Promise((r) => setTimeout(r, 0));

describe("when・show", () => {
  test("鍵が替わったときだけ描き直し、印は空の字の節", () => {
    const k = signal("a");
    const n = signal(0);
    let renders = 0;
    const div = root(() => {
      const el = h("div", null, "[");
      when(
        el,
        () => k.value,
        (v) => {
          renders++;
          return h("b", null, () => `${v}${n.value}`);
        },
      );
      el.append("]");
      return el;
    });
    expect(div.innerHTML).toBe("[<b>a0</b>]");
    n.value = 1;
    expect(div.innerHTML).toBe("[<b>a1</b>]");
    expect(renders).toBe(1);
    k.value = "b";
    expect(div.innerHTML).toBe("[<b>b1</b>]");
    expect(renders).toBe(2);
  });

  test("show は真の間だけ置く", () => {
    const on = signal(false);
    const div = root(() => {
      const el = h("div");
      show(
        el,
        () => on.value,
        () => h("i", null, "x"),
      );
      return el;
    });
    expect(div.innerHTML).toBe("");
    on.value = true;
    expect(div.innerHTML).toBe("<i>x</i>");
  });
});

describe("Row", () => {
  test("Svelte 版と同じ形。バッジはあるときだけ入れ物を置く", () => {
    const current = signal(false);
    const tags = signal<((el: HTMLElement) => void) | undefined>(undefined);
    const a = root(() =>
      row({
        href: "/?q=1",
        get current() {
          return current.value;
        },
        time: "09:05",
        title: "千葉県北西部",
        meta: "M5.1",
        get tags() {
          return tags.value;
        },
      }),
    );
    expect(a.outerHTML).toBe(
      '<a class="row item c-row" href="/?q=1" data-testid="row"><span class="lead"></span><span class="row-body"><span class="title-line"><span class="t-time num">09:05</span><span class="row-name">千葉県北西部</span></span><span class="row-meta">M5.1</span></span></a>',
    );
    current.value = true;
    expect(a.getAttribute("aria-current")).toBe("true");
    tags.value = (el) => el.append(h("span", { class: "tag error" }, "取消"));
    expect(a.querySelector(".tags")?.innerHTML).toBe(
      '<span class="tag error">取消</span>',
    );
  });
});

describe("カレンダー", () => {
  test("行のある日だけ押せ、今日と選んだ日に印", () => {
    const picked: string[] = [];
    const el = root(() =>
      calendar({
        marks: new Map([["2026-11-14", 2]]),
        today: "2026-11-15",
        pinned: "2026-11-14",
        onpick: (d) => picked.push(d),
      }),
    );
    expect(el.querySelector("#calendar-month")?.textContent).toBe(
      "2026 年 11 月",
    );
    const day = (n: number) =>
      [...el.querySelectorAll<HTMLButtonElement>(".cal-day")].find(
        (b) => b.textContent === String(n),
      );
    expect(day(14)?.className).toBe("cal-day num pinned");
    expect(day(14)?.getAttribute("aria-label")).toBe("11 月 14 日・2 件");
    expect(day(15)?.className).toBe("cal-day num today");
    expect(day(15)?.getAttribute("aria-current")).toBe("date");
    expect(day(15)?.getAttribute("aria-disabled")).toBe("true");
    day(15)?.click();
    day(14)?.click();
    expect(picked).toEqual(["2026-11-14"]);
    // 行のある月と今月だけ (11 月だけなので前も次も無い)
    const steps = el.querySelectorAll<HTMLButtonElement>(".cal-step");
    expect([steps[0]?.disabled, steps[1]?.disabled]).toEqual([true, true]);
  });
});

describe("絞り込みの欄", () => {
  test("2 つの欄が同じ字を持ち、候補は打つまで隠す", () => {
    const value = signal("");
    const [a, b] = root(() => [
      searchField({ value, onplace: () => {} }),
      searchField({ value, onplace: () => {} }),
    ]);
    document.body.append(a, b);
    const ia = a.querySelector("input") as HTMLInputElement;
    const ib = b.querySelector("input") as HTMLInputElement;
    expect(ia.getAttribute("aria-label")).toBe("地名で絞り込み・住所で探す");
    expect(ia.getAttribute("aria-expanded")).toBe("false");
    expect(a.querySelector(".places")?.hasAttribute("hidden")).toBe(true);
    expect(ia.getAttribute("aria-controls")).not.toBe(
      ib.getAttribute("aria-controls"),
    );
    ia.value = "千葉";
    ia.dispatchEvent(new Event("input"));
    expect(value.value).toBe("千葉");
    expect(ib.value).toBe("千葉");
  });
});

const SHELL = `<div class="shell c-shell" data-view="map" data-reset="false" data-testid="shell">
<header class="navbar"><div class="header-search" data-slot="search"></div>
<nav class="actions" aria-label="メニュー"><a class="button ghost small" href="/?about=1">出典と注意</a>
<button type="button" class="ghost small" popovertarget="menu-user" data-testid="user-menu">メニュー</button>
<div id="menu-user" class="menu" popover="manual"><button type="button" role="menuitem" class="menu-item" data-testid="kmoni">強震モニタ</button><div class="menu-gap"></div></div></nav></header>
<main class="stage"><div class="list-col" data-slot="list"></div><div class="map-pane" data-slot="map"></div></main>
<div class="dock" role="toolbar" data-slot="dock"></div><nav class="tabbar" data-slot="tabbar"></nav></div>`;

function snapshot(quakes: Quake[], eews: Eew[]): PageData["snapshot"] {
  return {
    lastSeq: 1,
    eews,
    quakes,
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
  };
}

function setup(): { app: App; shell: HTMLElement; stop: () => void } {
  history.replaceState(null, "", "/");
  localStorage.clear();
  document.body.innerHTML = SHELL;
  const q = quake().data as Quake;
  const e = eew({ issuedAt: "2026-11-13T00:00:00Z" }).data as Eew;
  const data = signal<PageData>({
    user: null,
    snapshot: snapshot([q], []),
    training: false,
    eewHistory: [e],
    quake: null,
    longPeriod: null,
    tsunami: null,
    volcano: null,
    advisory: null,
    liftedOffice: null,
    weatherInfo: null,
    foreign: null,
    eew: null,
  });
  const live = new Live();
  live.seed(data.value.snapshot);
  const router = createRouter(async () => {});
  const app: App = { data, router, live, alerter: new Alerter() };
  const shell = document.querySelector<HTMLElement>(".shell") as HTMLElement;
  const stop = mountPage(shell, app);
  return {
    app,
    shell,
    stop: () => {
      stop();
      router.stop();
    },
  };
}

describe("画面 1 枚", () => {
  test("一覧: 日ごとの見出しと行・チップの数・題", async () => {
    const { shell, stop } = setup();
    await tick();
    const pane = shell.querySelector("#list") as HTMLElement;
    expect(pane.getAttribute("aria-label")).toBe("一覧");
    expect(pane.querySelectorAll(".day-head")).toHaveLength(2);
    expect(pane.querySelectorAll('[data-testid="row"]')).toHaveLength(2);
    // 新しい順 (地震が先、緊急地震速報は前の日)
    const heads = [...pane.querySelectorAll(".day-head")].map((x) => x.id);
    expect(heads).toEqual(["day-2026-11-14", "day-2026-11-13"]);
    expect(shell.querySelector('[data-testid="filter-all"]')?.textContent).toBe(
      "すべて 2",
    );
    expect(
      shell
        .querySelector('[data-testid="filter-all"]')
        ?.getAttribute("aria-pressed"),
    ).toBe("true");
    // 検索の欄は広い形とスマホの形の 2 つ
    expect(shell.querySelectorAll("[data-search-field]")).toHaveLength(2);
    // つながっていない間は、ヘッダーに注意の印
    expect(shell.querySelector('[data-testid="trouble"]')?.textContent).toBe(
      " 受信が切れています・再接続しています",
    );
    expect(document.title).toBe("sonae");
    // チップで種類を絞る
    (
      shell.querySelector('[data-testid="filter-quake"]') as HTMLButtonElement
    ).click();
    expect(pane.querySelectorAll('[data-testid="row"]')).toHaveLength(1);
    expect(localStorage.getItem("sonae.list.only")).toBe("quake");
    stop();
  });

  test("選ぶと詳しい内容と題、選んだ地震を dock に出す", async () => {
    const { shell, app, stop } = setup();
    await tick();
    const q = app.live.quakes[0] as Quake;
    await app.router.goto(`/?q=${q.id}`, { reset: false });
    const pane = shell.querySelector("#list") as HTMLElement;
    expect(pane.getAttribute("aria-label")).toBe("詳しい内容");
    expect(pane.querySelector('[data-testid="back"]')).not.toBeNull();
    expect(pane.querySelectorAll('[data-testid="row"]')).toHaveLength(0);
    expect(document.title).toContain("千葉県北西部");
    // 地図のタブにすると dock に選んだ地震
    (shell.querySelector('[data-testid="tab-map"]') as HTMLElement).click();
    expect(shell.dataset.view).toBe("map");
    const dock = shell.querySelector(".dock") as HTMLElement;
    expect(dock.querySelector("a.dock-quake")?.getAttribute("href")).toBe(
      `/?q=${q.id}`,
    );
    // 一覧へ戻ると、地図のタブでは案内
    await app.router.goto("/", { reset: false });
    expect(dock.querySelector('[data-testid="dock-hint"]')?.textContent).toBe(
      "一覧から選ぶと、地図とここに出ます",
    );
    (shell.querySelector('[data-testid="tab-list"]') as HTMLElement).click();
    expect(dock.querySelector(".chips.scroll")).not.toBeNull();
    stop();
  });

  test("「出典と注意」のリンクはいまの query を残す", async () => {
    const { shell, app, stop } = setup();
    await app.router.goto("/?q=x", { reset: false });
    expect(shell.querySelector(".actions a.button")?.getAttribute("href")).toBe(
      "/?q=x&about=1",
    );
    stop();
  });

  test("無いものを選ぶと案内", async () => {
    const { shell, app, stop } = setup();
    await app.router.goto("/?q=none", { reset: false });
    expect(shell.querySelector("#list .empty-state")?.textContent).toContain(
      "この情報はありません",
    );
    stop();
  });
});
