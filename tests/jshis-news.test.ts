import { expect, test } from "bun:test";

import { type FeedItem, JshisNews, parseFeed } from "#lib/server/jshis-news.ts";

const item = (title: string, date: string) =>
  `<item><title>${title}</title><link>https://example.test/</link><pubDate>${date}</pubDate><category><![CDATA[お知らせ]]></category></item>`;
const feed = (...items: string[]) =>
  `<?xml version="1.0"?><rss><channel><title>J-SHIS</title>${items.join("")}</channel></rss>`;

const A = item("データを公開しました", "Thu, 30 Oct 2026 01:00:00 +0000");
const B = item(
  "メンテナンスによるサービス一時停止のお知らせ",
  "Thu, 17 Dec 2026 08:48:50 +0000",
);
const C = item(
  "<![CDATA[地図画像の差し替えについて]]>",
  "Fri, 25 Dec 2026 01:00:00 +0000",
);

function setup(bodies: (string | number)[], fail: () => boolean = () => false) {
  const calls: Record<string, string>[] = [];
  let t = 1_000_000;
  const news: FeedItem[][] = [];
  const n = new JshisNews({
    onNews: (items) => {
      if (fail()) throw new Error("x");
      news.push(items);
    },
    now: () => t,
    fetch: (async (_: string, init?: RequestInit) => {
      calls.push({ ...(init?.headers as Record<string, string>) });
      const b = bodies.shift();
      if (typeof b === "number") return new Response(null, { status: b });
      return new Response(b, { headers: { etag: '"e1"' } });
    }) as unknown as typeof fetch,
  });
  return { n, calls, news, add: (ms: number) => (t += ms) };
}

test("RSS の題と出た時刻を読む (CDATA も)", () => {
  expect(parseFeed(feed(A, C))).toEqual([
    { title: "データを公開しました", at: Date.UTC(2026, 9, 30, 1) },
    { title: "地図画像の差し替えについて", at: Date.UTC(2026, 11, 25, 1) },
  ]);
});

test("初めて見たときは捨てず、その後に出たお知らせ (メンテナンスを除く) で捨てる", async () => {
  const s = setup([feed(B, A), 304, feed(C, B, A)]);
  await s.n.check();
  expect(s.news).toEqual([]);
  await s.n.check();
  expect(s.calls[1]?.["if-none-match"]).toBe('"e1"');
  expect(s.news).toEqual([]);
  await s.n.check();
  expect(s.news.map((x) => x.map((i) => i.title))).toEqual([
    ["地図画像の差し替えについて"],
  ]);
});

test("メンテナンスの知らせだけなら捨てない", async () => {
  const s = setup([feed(A), feed(B, A)]);
  await s.n.check();
  await s.n.check();
  expect(s.news).toEqual([]);
});

test("見るのは 1 日に 1 回まで。取れなければ 1 時間後に見直す", async () => {
  const s = setup([500, feed(A), feed(A)]);
  const settle = () => new Promise((r) => setTimeout(r, 0));
  s.n.poke();
  await settle();
  s.n.poke();
  await settle();
  expect(s.calls.length).toBe(1);
  s.add(3_600_000);
  s.n.poke();
  await settle();
  expect(s.calls.length).toBe(2);
  s.add(3_600_000);
  s.n.poke();
  await settle();
  expect(s.calls.length).toBe(2);
  s.add(86_400_000);
  s.n.poke();
  await settle();
  expect(s.calls.length).toBe(3);
});

test("捨てられなかったら、次に見たときに同じお知らせで捨て直す", async () => {
  let fail = true;
  const s = setup([feed(A), feed(C, A), feed(C, A)], () => fail);
  await s.n.check();
  await expect(s.n.check()).rejects.toThrow("x");
  fail = false;
  await s.n.check();
  expect(s.news.map((x) => x.map((i) => i.title))).toEqual([
    ["地図画像の差し替えについて"],
  ]);
});
