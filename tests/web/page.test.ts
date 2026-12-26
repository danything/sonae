import { afterAll, afterEach, describe, expect, test } from "bun:test";

import type { Quake } from "#lib/model.ts";

import type { App } from "../../src/web/app.ts";
import type { PageData, PageView } from "../../src/web/boot.ts";
import { h } from "../../src/web/h.ts";
import { show } from "../../src/web/page/dom.ts";
import { deps as mapDeps } from "../../src/web/map/quake-map.ts";
import { mount as mountPage } from "../../src/web/page/index.ts";
import { calendar } from "../../src/web/parts/calendar.ts";
import { searchField } from "../../src/web/parts/search-field.ts";
import { createRouter } from "../../src/web/router.ts";
import { only, query } from "../../src/web/page/client.ts";
import { root, signal } from "../../src/web/signal.ts";
import { Alerter } from "../../src/web/state/alerter.ts";
import { Live } from "../../src/web/state/live.ts";
import { swap } from "../../src/web/when.ts";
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

describe("swap・show", () => {
  test("鍵が替わったときだけ描き直す", () => {
    const k = signal("a");
    const n = signal(0);
    let renders = 0;
    const div = root(() =>
      h(
        "div",
        null,
        "[",
        swap(
          () => k.value,
          (v) => {
            renders++;
            return h("b", null, () => `${v}${n.value}`);
          },
        ),
        "]",
      ),
    );
    expect(div.innerHTML).toBe("[<b>a0</b><!---->]");
    n.value = 1;
    expect(div.innerHTML).toBe("[<b>a1</b><!---->]");
    expect(renders).toBe(1);
    k.value = "b";
    expect(div.innerHTML).toBe("[<b>b1</b><!---->]");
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
    expect(div.innerHTML).toBe("<!---->");
    on.value = true;
    expect(div.innerHTML).toBe("<i>x</i><!---->");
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

/** サーバー (Razor の Slices/SearchField) が描く検索の欄 */
const SEARCH = (id: string) =>
  `<div class="search-wrap c-search"><form class="search-field" role="search"><input type="search" value="" placeholder="地名で絞り込み・住所で探す" aria-label="地名で絞り込み・住所で探す" autocomplete="off" enterkeyhint="search" data-search-field="" role="combobox" aria-autocomplete="list" aria-expanded="false" aria-controls="${id}"> <kbd class="key" aria-hidden="true">/</kbd></form> <div class="places" id="${id}-box" hidden="" data-testid="places"><p class="places-head tiny muted">場所の候補</p> <ul id="${id}" role="listbox" aria-label="場所の候補"></ul> <p class="places-foot tiny muted" role="status"></p></div></div>`;

describe("絞り込みの欄", () => {
  test("サーバーが描いた 2 つの欄をそのまま使い、同じ字を持ち、候補は打つまで隠す", () => {
    const value = signal("");
    document.body.innerHTML = SEARCH("places-a") + SEARCH("places-b");
    const [wa, wb] = [
      ...document.querySelectorAll<HTMLElement>(".search-wrap"),
    ] as [HTMLElement, HTMLElement];
    const ia = wa.querySelector("input") as HTMLInputElement;
    const ib = wb.querySelector("input") as HTMLInputElement;
    root(() => {
      searchField(wa, { value, onplace: () => {} });
      searchField(wb, { value, onplace: () => {} });
    });
    expect(wa.querySelector("input")).toBe(ia);
    expect(ia.getAttribute("aria-expanded")).toBe("false");
    expect(wa.querySelector(".places")?.hasAttribute("hidden")).toBe(true);
    ia.value = "千葉";
    ia.dispatchEvent(new Event("input"));
    expect(value.value).toBe("千葉");
    expect(ib.value).toBe("千葉");
  });
});

/** サーバーが描く画面の骨 (印のあるところだけ。Razor の Page・List・Dock・Tabbar・Trouble を縮めたもの) */
const SHELL = `<div class="shell c-shell" data-view="map" data-reset="false" data-testid="shell">
<header class="navbar"><div class="header-search" data-slot="search">${SEARCH("places-header")}</div>
<nav class="actions" aria-label="メニュー"><template data-if="trouble"><button type="button" class="ghost small trouble" data-testid="trouble"><span data-text="troubleText"></span></button></template><a class="button ghost small" href="/?about=1" data-set="href:aboutHref">出典と注意</a></nav></header>
<main class="stage"><div class="list-col" data-slot="list"><div class="list-bar"><div class="chips bar" data-list="chips"><template><button type="button" class="chip" data-set="aria-pressed:pressed data-testid:testid" data-action="chip"><span data-text="label"></span> <span class="num" data-text="count"></span></button></template><button type="button" class="chip" aria-pressed="true" data-testid="filter-all" data-key="all" data-set="aria-pressed:pressed data-testid:testid" data-action="chip"><span data-text="label">すべて</span> <span class="num" data-text="count">1</span></button><button type="button" class="chip" aria-pressed="false" data-testid="filter-quake" data-key="quake" data-set="aria-pressed:pressed data-testid:testid" data-action="chip"><span data-text="label">地震</span> <span class="num" data-text="count">1</span></button></div></div>
<section id="list" class="list-pane" aria-label="一覧" tabindex="-1" data-set="aria-label:paneLabel"><div class="phone-search">${SEARCH("places-list")}</div><div style="display: contents" data-list="timeline"><template><section class="day-block"><h2 class="day-head" data-set="id:id"><span class="day-head-chip" data-text="label"></span></h2> <ol class="item-list" data-list="rows"><template><a class="row" data-testid="row" data-set="href:href aria-current:current"><span data-text="title"></span></a></template></ol></section></template><section class="day-block" data-key="day:2026-11-14"><h2 class="day-head" id="day-2026-11-14" data-set="id:id"><span class="day-head-chip" data-text="label"></span></h2> <ol class="item-list" data-list="rows"><template><a class="row" data-testid="row" data-set="href:href aria-current:current"><span data-text="title"></span></a></template><a class="row" data-testid="row" href="/?q=a" data-key="a" data-set="href:href aria-current:current"><span data-text="title">千葉県北西部</span></a></ol></section></div><div style="display: contents" data-html="detail"></div></section></div><div class="map-pane" data-slot="map"></div></main>
<div class="dock" role="toolbar" data-slot="dock"><template data-if="dockQuake"><a class="dock-quake" data-set="href:dockQuakeHref" data-action="tab:list"><span data-text="dockQuakeText"></span></a></template><template data-if="dockHint" data-on=""><span class="dock-quake muted small" data-testid="dock-hint">一覧から選ぶと、地図とここに出ます</span></template><span class="dock-quake muted small" data-testid="dock-hint">一覧から選ぶと、地図とここに出ます</span></div>
<nav class="tabbar" data-slot="tabbar"><button type="button" class="tab" aria-current="page" data-testid="tab-map" data-set="aria-current:tabMapCurrent" data-action="tab:map">地図</button><button type="button" class="tab" data-testid="tab-list" data-set="aria-current:tabListCurrent" data-action="tab:list">一覧</button></nav></div>`;

function snapshot(quakes: Quake[]): PageData["snapshot"] {
  return {
    lastSeq: 1,
    eews: [],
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

/** view=1 の値 (一覧に地震が 1 つ) */
function viewOf(over: Partial<PageView> = {}): PageView {
  return {
    timeline: [
      {
        key: "day:2026-11-14",
        id: "day-2026-11-14",
        label: "",
        rows: [{ key: "a", href: "/?q=a", title: "千葉県北西部" }],
      },
    ],
    counts: { all: 1, quake: 1 },
    paneLabel: "一覧",
    listing: true,
    aboutHref: "/?about=1",
    chips: [
      {
        key: "all",
        label: "すべて",
        count: 1,
        pressed: "true",
        testid: "filter-all",
      },
      {
        key: "quake",
        label: "地震",
        count: 1,
        pressed: "false",
        testid: "filter-quake",
      },
    ],
    ...over,
  };
}

function setup(pending = signal<URL | null>(null)) {
  history.replaceState(null, "", "/");
  localStorage.clear();
  only.value = null;
  query.value = "";
  document.body.innerHTML = SHELL;
  const q = quake().data as Quake;
  const data = signal<PageData>({
    user: null,
    snapshot: snapshot([q]),
    training: false,
    eewHistory: [],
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
  const router = Object.assign(
    createRouter(async () => {}),
    { pending },
  );
  let refreshed = 0;
  const ahead: string[] = [];
  const app: App = {
    data,
    router,
    live,
    alerter: new Alerter(),
    refresh: () => refreshed++,
    ahead: (to) => ahead.push(to.search),
  };
  const shell = document.querySelector<HTMLElement>(".shell") as HTMLElement;
  const stop = mountPage(shell, app);
  return {
    app,
    data,
    shell,
    refreshed: () => refreshed,
    ahead,
    stop: () => {
      stop();
      router.stop();
    },
  };
}

const q1 = (el: ParentNode, id: string) =>
  el.querySelector<HTMLElement>(`[data-testid="${id}"]`);

describe("画面 1 枚", () => {
  test("サーバーが描いた要素をそのまま使い (描き直さない)、view の値とブラウザの値を入れる", async () => {
    const { shell, data, refreshed, stop } = setup();
    // 開いたときに 1 度読む
    expect(refreshed()).toBe(1);
    const before = [...shell.querySelectorAll("*")];
    data.value = { ...data.value, view: viewOf() };
    await tick();
    for (const el of before) expect(el.isConnected).toBe(true);
    // つながっていない間は、ヘッダーに注意の印
    expect(q1(shell, "trouble")?.textContent).toBe(
      " 受信が切れています・再接続しています",
    );
    // 検索の欄は広い形とスマホの形の 2 つ (どちらもサーバーが描いたもの)
    expect(shell.querySelectorAll("[data-search-field]")).toHaveLength(2);
    expect(document.title).toBe("sonae");
    stop();
  });

  test("チップ・検索の言葉を替えると端末に覚えて読み直す。SSE で新しいものが来ても読み直す", async () => {
    const { shell, app, refreshed, stop } = setup();
    (q1(shell, "filter-quake") as HTMLButtonElement).click();
    expect(only.value).toBe("quake");
    expect(localStorage.getItem("sonae.list.only")).toBe("quake");
    expect(refreshed()).toBe(2);
    query.value = "千葉";
    expect(refreshed()).toBe(3);
    app.live.changes++;
    expect(refreshed()).toBe(4);
    stop();
  });

  test("詳しい内容の箱は HTML が替わったときだけ差し替え、タブと dock はブラウザの値で替える", async () => {
    const { shell, data, stop } = setup();
    const html =
      '<div class="detail-bar"><a data-testid="back" href="/">一覧</a></div>';
    data.value = {
      ...data.value,
      view: viewOf({
        paneLabel: "詳しい内容",
        listing: undefined,
        dockQuake: { href: "/?q=a", text: "千葉県北西部・11/14 09:05" },
      }),
      detail: html,
    };
    const pane = shell.querySelector("#list") as HTMLElement;
    expect(pane.getAttribute("aria-label")).toBe("詳しい内容");
    const back = q1(pane, "back");
    expect(back).not.toBeNull();
    // 同じ HTML なら触らない
    data.value = { ...data.value };
    expect(q1(pane, "back")).toBe(back);
    // 地図のタブでは dock に選んだ地震、押すと一覧のタブへ
    const dock = shell.querySelector(".dock") as HTMLElement;
    expect(dock.querySelector("a.dock-quake")?.getAttribute("href")).toBe(
      "/?q=a",
    );
    expect(q1(dock, "dock-hint")).toBeNull();
    (q1(shell, "tab-list") as HTMLElement).click();
    expect(shell.dataset.view).toBe("list");
    expect(q1(shell, "tab-list")?.getAttribute("aria-current")).toBe("page");
    expect(q1(shell, "tab-map")?.hasAttribute("aria-current")).toBe(false);
    stop();
  });

  test("マウスを乗せたままの行を先に読む。通り過ぎた行と指では読まない", async () => {
    const { shell, data, ahead, stop } = setup(signal<URL | null>(null));
    data.value = { ...data.value, view: viewOf() };
    const row = shell.querySelector<HTMLAnchorElement>('a[data-testid="row"]');
    const point = (el: Element | null, pointerType: string) =>
      el?.dispatchEvent(
        new PointerEvent("pointerover", { bubbles: true, pointerType }),
      );
    point(row, "touch");
    await new Promise((r) => setTimeout(r, 130));
    point(row, "mouse");
    point(shell, "mouse");
    await new Promise((r) => setTimeout(r, 130));
    expect(ahead).toEqual([]);
    point(row, "mouse");
    await new Promise((r) => setTimeout(r, 130));
    expect(ahead).toEqual([row?.search ?? ""]);
    stop();
  });

  test("押した行にすぐ選んだ印を付け、移りが終わったら (読めなかったときも) 値に戻す", async () => {
    const pending = signal<URL | null>(null);
    const { shell, data, stop } = setup(pending);
    data.value = { ...data.value, view: viewOf() };
    const row = shell.querySelector<HTMLElement>('a[data-testid="row"]');
    expect(row?.hasAttribute("aria-current")).toBe(false);
    // 画面は移らせない (このまねには Navigation API が無い)
    const stay = (e: Event) => e.preventDefault();
    document.addEventListener("click", stay, true);
    row?.dispatchEvent(
      new MouseEvent("click", { bubbles: true, cancelable: true }),
    );
    document.removeEventListener("click", stay, true);
    expect(row?.getAttribute("aria-current")).toBe("true");
    // 読んでいる間は付いたまま
    pending.value = new URL("http://localhost/?q=a");
    await tick();
    expect(row?.getAttribute("aria-current")).toBe("true");
    // 読めずに終わった (URL も値も替わらない)。値 (選んでいない) に戻す
    pending.value = null;
    await tick();
    expect(row?.hasAttribute("aria-current")).toBe(false);
    stop();
  });

  test("詳しい内容の「読み上げを聞く」は、押すと読んで「止める」になり、続報で残り、閉じると止まる", async () => {
    const spoken: { text: string; done: () => void }[] = [];
    let cancelled = 0;
    const g = globalThis as unknown as Record<string, unknown>;
    g.SpeechSynthesisUtterance = class {
      volume = 1;
      onend: (() => void) | undefined;
      constructor(public text: string) {}
    };
    g.speechSynthesis = {
      speaking: false,
      getVoices: () => [],
      cancel: () => cancelled++,
      speak: (u: { text: string; onend?: () => void }) => {
        if (u.text) spoken.push({ text: u.text, done: () => u.onend?.() });
      },
    };
    const pending = signal<URL | null>(null);
    const { shell, data, app, stop } = setup(pending);
    const id = app.live.quakes[0]?.id;
    const html = (more = "") =>
      `<div class="detail-bar"><a data-testid="back" href="/">一覧</a></div><p>詳しい内容${more}</p>`;
    const detail = html();
    data.value = { ...data.value, view: viewOf(), detail };
    // 選んだものが無ければ出さない
    expect(q1(shell, "listen")).toBeNull();
    pending.value = new URL(`http://localhost/?q=${id}`);
    const b = q1(shell, "listen") as HTMLButtonElement;
    expect(b.textContent).toBe("読み上げを聞く");
    expect(b.getAttribute("aria-label")).toBe("読み上げを聞く");
    // 音と読み上げがオフの端末でも、押せば読む (勝手には読まない)
    expect(app.alerter.settings.speech).toBe(false);
    expect(spoken).toEqual([]);
    b.focus();
    b.click();
    await tick();
    expect(spoken.map((x) => x.text)).toEqual(["地震情報です。"]);
    expect(b.textContent).toBe("止める");
    expect(b.getAttribute("aria-label")).toBe("読み上げを止める");
    expect(q1(shell, "speech-stop")).toBeNull();
    // 続報で HTML が替わっても、同じボタンのまま (フォーカスも残る)。読んでいる文も続く
    data.value = { ...data.value, detail: html("の続報") };
    expect(shell.querySelector(".detail-bar + p")?.textContent).toBe(
      "詳しい内容の続報",
    );
    expect(q1(shell, "listen")).toBe(b);
    expect(document.activeElement).toBe(b);
    spoken.at(-1)?.done();
    await tick();
    expect(spoken).toHaveLength(2);
    // もう一度押すと止まる
    b.click();
    expect(app.alerter.reading).toBe(false);
    expect(b.textContent).toBe("読み上げを聞く");
    // 聞いている間に緊急地震速報が出たら止める
    b.click();
    await tick();
    expect(app.alerter.listening).toBe(true);
    const now = new Date().toISOString();
    app.alerter.handle(eew({ issuedAt: now, updatedAt: now }));
    expect(app.alerter.reading).toBe(false);
    // 閉じたら止めて、ボタンも外す
    b.click();
    await tick();
    const before = cancelled;
    pending.value = new URL("http://localhost/");
    expect(app.alerter.reading).toBe(false);
    expect(cancelled).toBeGreaterThan(before);
    expect(q1(shell, "listen")).toBeNull();
    // 自動の読み上げがほかの報を読んでいる間は、浮かせた「読み上げ中断」を出す
    app.alerter.readingOf = "/?q=other";
    app.alerter.reading = true;
    expect(q1(shell, "speech-stop")).not.toBeNull();
    stop();
    delete g.speechSynthesis;
    delete g.SpeechSynthesisUtterance;
  });
});
