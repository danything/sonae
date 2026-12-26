import { afterEach, expect, test } from "bun:test";

import type { PageData } from "../../src/web/boot.ts";
import { createReader } from "../../src/web/reload.ts";

import { useDom } from "./dom.ts";

useDom("http://localhost/");

/** 答えを試験が返すまで待つ読み手。`asked` は読んだ順 */
function reader(keyOf?: (to: URL) => string | null) {
  const asked: { to: string; answer: (x: string | Error) => void }[] = [];
  const taken: string[] = [];
  const nav = new EventTarget();
  const made = createReader(
    (to) =>
      new Promise((ok, ng) =>
        asked.push({
          to: to.search,
          answer: (x) =>
            x instanceof Error ? ng(x) : ok(x as unknown as PageData),
        }),
      ),
    (next) => taken.push(next as unknown as string),
    nav as Navigation,
    keyOf,
  );
  /** リンクを押した */
  const go = (search: string) => {
    let done: Promise<void> | undefined;
    nav.dispatchEvent(
      Object.assign(new Event("navigate"), {
        canIntercept: true,
        downloadRequest: null,
        destination: { url: `http://localhost/${search}` },
        navigationType: "push",
        intercept: (o: { handler: () => Promise<void> }) => {
          done = o.handler();
        },
      }),
    );
    return done;
  };
  return { ...made, asked, taken, go };
}
const wait = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const random = Math.random;
afterEach(() => {
  Math.random = random;
});

test("続けて移ったとき、前の行き先の答えが後から届いても入れない", async () => {
  const r = reader();
  const first = r.go("?q=1");
  const second = r.go("?q=2");
  r.asked[1]?.answer("2");
  await second;
  r.asked[0]?.answer("1");
  await first;
  expect(r.taken).toEqual(["2"]);
  expect(r.router.url.peek().search).toBe("?q=2");
  r.router.stop();
});

test("読み直しは、後から読んだものを前のもので戻さず、読んでいる間に移ったら読み直す", async () => {
  const r = reader();
  r.refresh();
  await wait(230);
  r.refresh();
  await wait(230);
  r.asked[1]?.answer("新しい");
  await wait();
  r.asked[0]?.answer("古い");
  await wait();
  expect(r.taken).toEqual(["新しい"]);

  r.refresh();
  await wait(230);
  const moved = r.go("?q=1");
  r.asked[3]?.answer("移った先");
  await moved;
  r.asked[2]?.answer("前の画面");
  await wait(230);
  expect(r.taken).toEqual(["新しい", "移った先"]);
  expect(r.asked[4]?.to).toBe("?q=1");
  r.router.stop();
});

test("読めなければ、合図が無くてもやり直す", async () => {
  Math.random = () => 0;
  const r = reader();
  r.refresh();
  await wait(230);
  r.asked[0]?.answer(new Error("503"));
  await wait(230);
  r.asked[1]?.answer("読めた");
  await wait();
  expect(r.taken).toEqual(["読めた"]);
  r.router.stop();
});

test("控えた答えは、鍵が同じ間だけ、移るときに使う", async () => {
  let seq: number | null = 1;
  const r = reader((to) => (seq === null ? null : `${seq} ${to.search}`));
  const to = new URL("http://localhost/?q=1");
  r.ahead(to);
  r.ahead(to);
  expect(r.asked.length).toBe(1);
  r.asked[0]?.answer("先に読んだ");
  await r.go("?q=1");
  expect(r.taken).toEqual(["先に読んだ"]);
  expect(r.asked.length).toBe(1);

  // 新しいものを受けた
  seq = 2;
  const next = r.go("?q=1");
  await wait();
  r.asked[1]?.answer("新しい");
  await next;
  expect(r.taken).toEqual(["先に読んだ", "新しい"]);

  // 使い回せない間 (緊急地震速報が出ている・つながっていない) は、先にも読まない
  seq = null;
  r.ahead(to);
  expect(r.asked.length).toBe(2);
  const last = r.go("?q=1");
  await wait();
  r.asked[2]?.answer("いま");
  await last;
  expect(r.taken.at(-1)).toBe("いま");
  r.router.stop();
});

test("先に読めなかったら、押したときに読む", async () => {
  const r = reader((to) => to.search);
  r.ahead(new URL("http://localhost/?q=1"));
  const go = r.go("?q=1");
  r.asked[0]?.answer(new Error("503"));
  await wait();
  r.asked[1]?.answer("読めた");
  await go;
  expect(r.taken).toEqual(["読めた"]);
  r.router.stop();
});

test("有効期限を過ぎた控えは使わない", async () => {
  const r = reader((to) => to.search);
  r.ahead(new URL("http://localhost/?q=1"));
  r.asked[0]?.answer({ view: { expires: 1 } } as unknown as string);
  const go = r.go("?q=1");
  await wait();
  r.asked[1]?.answer("新しい");
  await go;
  expect(r.taken).toEqual(["新しい"]);
  r.router.stop();
});
