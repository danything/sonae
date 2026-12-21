import { describe, expect, test } from "bun:test";

import { bind } from "../../src/web/bind.ts";

import { useDom } from "./dom.ts";

useDom();

/** 試験の HTML (サーバーが描いた形のまね。中身はこの試験が決めた固定の字だけ) */
function page(html: string): HTMLElement {
  const root = document.createElement("div");
  root.innerHTML = html.replace(/>\s+</g, "><").trim();
  document.body.replaceChildren(root);
  return root;
}

const texts = (root: HTMLElement, sel: string) =>
  [...root.querySelectorAll(sel)].map((e) => e.textContent);

describe("bind", () => {
  test("字と属性と行を入れる。字は HTML として読まない", () => {
    const root = page(`
      <h2 data-text="title"></h2>
      <a data-set="href:href aria-current:current" aria-current="page"></a>
      <ul data-list="rows"><template><li data-set="data-kind:kind"><span data-text="label"></span></li></template></ul>`);
    bind(root, {
      title: "<b>x</b>",
      href: "/?q=1",
      current: null,
      rows: [
        { label: "一", kind: "quake" },
        { label: "<i>二</i>", kind: true },
      ],
    });
    expect(root.querySelector("h2")?.textContent).toBe("<b>x</b>");
    expect(root.querySelector("b")).toBe(null);
    const a = root.querySelector("a")!;
    expect(a.getAttribute("href")).toBe("/?q=1");
    expect(a.hasAttribute("aria-current")).toBe(false);
    expect(
      [...root.querySelectorAll("li")].map((r) => [
        r.getAttribute("data-kind"),
        r.textContent,
      ]),
    ).toEqual([
      ["quake", "一"],
      ["", "<i>二</i>"],
    ]);
    expect(root.querySelector("i")).toBe(null);
    // 写しの元は残す
    expect(root.querySelector("ul > template")).not.toBe(null);
  });

  test("data-set の `:` の無い組・名前の無い組は飛ばす", () => {
    const root = page(`<a data-set="href ::x :y title:t"></a>`);
    bind(root, { href: "/no", x: "1", y: "2", t: "ok" });
    const a = root.querySelector("a")!;
    expect(a.getAttributeNames().filter((n) => n !== "data-set")).toEqual([
      "title",
    ]);
    expect(a.getAttribute("title")).toBe("ok");
  });

  test("値が無ければ空にし、行も消す", () => {
    const root = page(
      `<h2 data-text="title">前</h2><ul data-list="rows"><template><li></li></template><li data-key="#0"></li></ul>`,
    );
    bind(root, {});
    expect(root.querySelector("h2")?.textContent).toBe("");
    expect(root.querySelectorAll("li").length).toBe(0);
  });

  test("data-key: サーバーが描いた行を拾い、同じ key の行は使い回して動かさない", () => {
    const root = page(`
      <ul data-list="rows">
        <template><li><a href="#" data-text="label"></a></li></template>
        <li data-key="a"><a href="#" data-text="label">A</a></li>
        <li data-key="b"><a href="#" data-text="label">B</a></li>
      </ul>`);
    const [la, lb] = [...root.querySelectorAll("li")];
    (lb!.querySelector("a") as HTMLElement).focus();
    expect(document.activeElement?.textContent).toBe("B");
    bind(root, {
      rows: [
        { key: "new", label: "新" },
        { key: "a", label: "A2" },
        { key: "b", label: "B2" },
      ],
    });
    const lis = [...root.querySelectorAll("li")];
    expect(lis.map((l) => l.dataset.key)).toEqual(["new", "a", "b"]);
    expect(lis[1]).toBe(la!);
    expect(lis[2]).toBe(lb!);
    expect(texts(root, "li")).toEqual(["新", "A2", "B2"]);
    // 前に足しても、フォーカスのある行は DOM から外れない
    expect(document.activeElement?.textContent).toBe("B2");
    // 並べ替えと消す
    bind(root, { rows: [{ key: "b", label: "B" }] });
    expect(root.querySelector("li")).toBe(lb!);
    expect(root.querySelectorAll("li").length).toBe(1);
  });

  test("行でない子 (data-key の無いもの) は並べ直しても残し、外の値で入れる。行は template の直後に置く", () => {
    const root = page(`
      <section data-list="rows">
        <h1 data-text="head"></h1>
        <template><p data-text="v"></p></template>
        <footer data-text="foot"></footer>
      </section>`);
    bind(root, { head: "一覧", foot: "注意", rows: [{ v: "1" }, { v: "2" }] });
    const names = () =>
      [...root.querySelector("section")!.children]
        .filter((c) => c.localName !== "template")
        .map((c) => `${c.localName}:${c.textContent}`);
    expect(names()).toEqual(["h1:一覧", "p:1", "p:2", "footer:注意"]);
    // key の無い行は番号 (#0・#1) で使い回す
    const first = root.querySelector("p");
    expect(first?.dataset.key).toBe("#0");
    bind(root, { head: "一覧", foot: "注意", rows: [{ v: "一" }] });
    expect(names()).toEqual(["h1:一覧", "p:一", "footer:注意"]);
    expect(root.querySelector("p")).toBe(first);
  });

  test("data-tpl: 形違いの行を tpl で選ぶ。形が替わった行は作り直す", () => {
    const root = page(`
      <div data-list="rows">
        <template><p data-text="label"></p></template>
        <template data-tpl="day"><h3 data-text="label"></h3></template>
      </div>`);
    bind(root, {
      rows: [
        { key: "d1", tpl: "day", label: "1 日" },
        { key: "r1", label: "行" },
      ],
    });
    const list = root.querySelector("div")!;
    expect(
      [...list.children]
        .filter((c) => c.localName !== "template")
        .map((c) => `${c.localName}:${c.textContent}`),
    ).toEqual(["h3:1 日", "p:行"]);
    const h3 = root.querySelector("h3");
    bind(root, { rows: [{ key: "d1", label: "行に" }] });
    expect(root.querySelector("h3")).toBe(null);
    expect(root.querySelector("p")?.textContent).toBe("行に");
    expect(h3?.isConnected).toBe(false);
  });

  test("data-if: 真のときだけ直後に置き、偽なら外す。サーバーが真で描いたもの (data-on) も外せる", () => {
    const root = page(`
      <p>前</p>
      <template data-if="pin" data-on><strong data-text="pin"></strong></template><strong>先頭</strong>
      <p>後</p>`);
    bind(root, { pin: "" });
    expect(root.querySelector("strong")).toBe(null);
    expect(texts(root, "p")).toEqual(["前", "後"]);
    bind(root, { pin: "津波" });
    expect(root.querySelector("template + strong")?.textContent).toBe("津波");
    bind(root, { pin: "高潮" });
    expect(root.querySelectorAll("strong").length).toBe(1);
    expect(root.querySelector("strong")?.textContent).toBe("高潮");
  });

  test("data-if の中の data-if と data-list、行の中の data-if", () => {
    const root = page(`
      <template data-if="outer"><section><template data-if="inner"><em data-text="inner"></em></template><ol data-list="xs"><template><li data-text="v"></li></template></ol></section></template>
      <ul data-list="rows"><template><li><template data-if="mark"><b>!</b></template><span data-text="v"></span></li></template></ul>`);
    bind(root, {
      outer: true,
      inner: "中",
      xs: [{ v: "1" }, { v: "2" }],
      rows: [{ v: "x", mark: true }, { v: "y" }],
    });
    expect(root.querySelector("section em")?.textContent).toBe("中");
    expect(texts(root, "ol li")).toEqual(["1", "2"]);
    expect(
      [...root.querySelectorAll("ul > li")].map((l) => l.textContent),
    ).toEqual(["!x", "y"]);
    bind(root, { outer: true, inner: null, xs: [], rows: [] });
    expect(root.querySelector("em")).toBe(null);
    expect(root.querySelector("section")).not.toBe(null);
  });
});

describe("bind (同じ値)", () => {
  test("同じ値なら字の節も属性も替えない (選び直すたびに、替わらない所を描き直さない)", async () => {
    const root = page(`
      <h2 data-text="title"></h2>
      <a data-set="href:href"></a>
      <ul data-list="rows"><template><li><span data-text="label"></span></li></template></ul>`);
    const v = {
      title: "地震",
      href: "/?q=1",
      rows: [{ key: "a", label: "一" }],
    };
    bind(root, v);
    const text = root.querySelector("h2")?.firstChild;
    const changes: MutationRecord[] = [];
    const watch = new MutationObserver((list) => changes.push(...list));
    watch.observe(root, {
      subtree: true,
      childList: true,
      attributes: true,
      characterData: true,
    });
    bind(root, { ...v, rows: [{ key: "a", label: "一" }] });
    await Promise.resolve();
    watch.disconnect();
    expect(changes).toHaveLength(0);
    expect(root.querySelector("h2")?.firstChild).toBe(text);
  });
});
