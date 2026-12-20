import { describe, expect, test } from "bun:test";

import { h, svg } from "../../src/web/h.ts";
import { list } from "../../src/web/list.ts";
import { onCleanup, root, signal } from "../../src/web/signal.ts";

import { useDom } from "./dom.ts";

useDom();

describe("h", () => {
  test("属性・空の属性・付けない属性・出来事・子", () => {
    let clicked = 0;
    const el = h(
      "button",
      {
        type: "button",
        class: "ghost",
        "data-on": true,
        hidden: false,
        title: undefined,
        onclick: () => clicked++,
      },
      "押す ",
      1,
      null,
      [h("span", null, "中")],
    );
    expect(el.outerHTML).toBe(
      '<button type="button" class="ghost" data-on="">押す 1<span>中</span></button>',
    );
    el.click();
    expect(clicked).toBe(1);
  });

  test("字は text で入れる (HTML として読まない)", () => {
    expect(h("p", null, "<b>x</b>").outerHTML).toBe(
      "<p>&lt;b&gt;x&lt;/b&gt;</p>",
    );
  });

  test("関数を渡した属性と子は、追い続け、持ち主が止まると止まる", () => {
    const n = signal(1);
    let el!: HTMLElement;
    const dispose = root((d) => {
      el = h(
        "p",
        { "data-n": () => n.value, hidden: () => n.value > 2 },
        () => `n=${n.value}`,
      );
      return d;
    });
    n.value = 3;
    expect(el.outerHTML).toBe('<p data-n="3" hidden="">n=3</p>');
    dispose();
    n.value = 4;
    expect(el.outerHTML).toBe('<p data-n="3" hidden="">n=3</p>');
  });

  test("svg は SVG の名前空間で作る", () => {
    const el = svg("svg", { viewBox: "0 0 1 1" }, svg("path", { d: "M0 0" }));
    expect(el.namespaceURI).toBe("http://www.w3.org/2000/svg");
    expect(el.firstElementChild?.namespaceURI).toBe(
      "http://www.w3.org/2000/svg",
    );
  });
});

describe("list", () => {
  interface Item {
    id: string;
    label: string;
  }
  const make = () => {
    const items = signal<Item[]>([
      { id: "a", label: "A" },
      { id: "b", label: "B" },
      { id: "c", label: "C" },
    ]);
    const ul = h("ul");
    let made = 0;
    const disposed: string[] = [];
    const dispose = root((d) => {
      list(
        ul,
        () => items.value,
        (x) => x.id,
        (item, index) => {
          made++;
          const id = item.peek().id;
          onCleanup(() => disposed.push(id));
          return h("li", null, () => `${index.value}:${item.value.label}`);
        },
      );
      return d;
    });
    return { items, ul, made: () => made, disposed, dispose };
  };
  const texts = (ul: Element) => [...ul.children].map((c) => c.textContent);

  test("同じキーの行は要素を使い回し、中身だけ替える", () => {
    const { items, ul, made } = make();
    const first = ul.children[1];
    items.value = [
      { id: "c", label: "C" },
      { id: "b", label: "B2" },
      { id: "a", label: "A" },
    ];
    expect(texts(ul)).toEqual(["0:C", "1:B2", "2:A"]);
    expect(ul.children[1]).toBe(first as Element);
    expect(made()).toBe(3);
  });

  test("消えた行は外し、新しい行は足す", () => {
    const { items, ul, made, disposed } = make();
    items.value = [
      { id: "b", label: "B" },
      { id: "d", label: "D" },
    ];
    expect(texts(ul)).toEqual(["0:B", "1:D"]);
    expect(made()).toBe(4);
    expect(disposed).toEqual(["a", "c"]);
  });

  test("止めたら全部の行を外す", () => {
    const { ul, dispose, disposed } = make();
    dispose();
    expect(ul.children.length).toBe(0);
    expect(disposed.sort()).toEqual(["a", "b", "c"]);
  });
});
