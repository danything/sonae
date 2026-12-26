/**
 * 画面の値の読み直しと、移ったときの読み込み。答えが前後して届いても、画面の URL と違うものや古いものを入れない。
 *
 * - 続けて呼ばれたら `REFRESH_MS` に 1 回にまとめる。移っている途中なら終わるのを待つ
 * - 読めなければ間を空けてやり直す (`resync` や公開モードの合図は 1 回しか来ない)
 * - 読んだ答えは `KEEP_MS` 控え、移るときに使う (戻る先の一覧と、`ahead` で先に読んだもの)。何か新しく受けたら `keyOf` が
 *   替わるので使わない。`FRESH_MS` より前のものは、出してから読み直す
 */
import { Backoff } from "#lib/backoff.ts";

import type { App } from "./app.ts";
import type { PageData } from "./boot.ts";
import { isPublic } from "./public.ts";
import { createRouter } from "./router.ts";

/** 読み直しを間引く長さ (SSE が続けて来たとき・打っている間) */
const REFRESH_MS = 200;
/** 公開モードで、SSE の合図の後に読み直すまでの長さをばらす幅 (地震のときに全員が同時に読まないように) */
const SPREAD_MS = 3000;
/** 読んだ答えを控えておく長さと数 */
const KEEP_MS = 60_000;
const KEEP_MAX = 12;
/** 読み直さずに使う長さ (サーバーと CDN が公開モードの答えを覚える長さと同じ) */
const FRESH_MS = 5000;

/**
 * `load` は `to` の画面の値を読み、`take` は画面に入れる。`keyOf` は控えた答えを使い回せる間だけ同じになる鍵
 * (null なら控えを使わず、先にも読まない)。`nav` は試験で差し替える
 */
export function createReader(
  load: (to: URL) => Promise<PageData>,
  take: (next: PageData) => void,
  nav?: Navigation,
  keyOf: (to: URL) => string | null = () => null,
): Pick<App, "router" | "refresh" | "ahead"> {
  const kept = new Map<string, { at: number; page: Promise<PageData> }>();
  const read = (to: URL): Promise<PageData> => {
    const page = load(to);
    const key = keyOf(to);
    if (key === null) return page;
    const entry = { at: Date.now(), page };
    kept.delete(key);
    kept.set(key, entry);
    for (const old of kept.keys()) {
      if (kept.size <= KEEP_MAX) break;
      kept.delete(old);
    }
    page.catch(() => {
      if (kept.get(key) === entry) kept.delete(key);
    });
    return page;
  };
  const keptOf = (to: URL) => {
    const entry = kept.get(keyOf(to) ?? "");
    return entry && Date.now() - entry.at < KEEP_MS ? entry : undefined;
  };

  const router = createRouter(async (to) => {
    const entry = keptOf(to);
    let next = entry && (await entry.page.catch(() => undefined));
    // 待つ間に新しいものを受けた・有効期限を過ぎた控えは使わない
    const reuse =
      next &&
      keptOf(to) === entry &&
      Date.now() < (next.view?.expires ?? Infinity);
    if (!next || !reuse) next = await read(to);
    // 読んでいる間に次の移動が始まっていたら捨てる
    if (router.pending.peek() !== to) return;
    taken = started;
    take(next);
    if (reuse && entry && Date.now() - entry.at > FRESH_MS)
      schedule(REFRESH_MS);
  }, nav);

  const backoff = new Backoff();
  let timer: ReturnType<typeof setTimeout> | undefined;
  let due = 0;
  /** 読み始めた順の番号と、最後に入れたものの番号 */
  let started = 0;
  let taken = 0;

  const schedule = (wait: number): void => {
    // ばらして待っている間に、待たない読み直し (人の操作など) が来たら、そちらを先にする
    if (timer !== undefined && due <= Date.now() + wait) return;
    clearTimeout(timer);
    due = Date.now() + wait;
    timer = setTimeout(run, wait);
  };
  const run = (): void => {
    timer = undefined;
    if (router.pending.peek()) return schedule(REFRESH_MS);
    const n = ++started;
    const at = router.url.peek();
    read(at).then(
      (next) => {
        backoff.reset();
        if (router.pending.peek() || router.url.peek().href !== at.href)
          schedule(REFRESH_MS);
        else if (n > taken) {
          taken = n;
          take(next);
        }
      },
      () => schedule(REFRESH_MS + backoff.next()),
    );
  };
  return {
    router,
    refresh: (spread = false) =>
      schedule(
        REFRESH_MS + (spread && isPublic() ? Math.random() * SPREAD_MS : 0),
      ),
    ahead: (to) => {
      if (keyOf(to) !== null && !keptOf(to)) void read(to).catch(() => {});
    },
  };
}
