/**
 * 画面の値の読み直しと、移ったときの読み込み。答えが前後して届いても、画面の URL と違うものや古いものを入れない。
 *
 * - 続けて呼ばれたら `REFRESH_MS` に 1 回にまとめる。移っている途中なら終わるのを待つ
 * - 読めなければ間を空けてやり直す (`resync` や公開モードの合図は 1 回しか来ない)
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

/** `load` は `to` の画面の値を読み、`take` は画面に入れる。`nav` は試験で差し替える */
export function createReader(
  load: (to: URL) => Promise<PageData>,
  take: (next: PageData) => void,
  nav?: Navigation,
): Pick<App, "router" | "refresh"> {
  const router = createRouter(async (to) => {
    const next = await load(to);
    // 読んでいる間に次の移動が始まっていたら捨てる
    if (router.pending.peek() !== to) return;
    taken = started;
    take(next);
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
    load(at).then(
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
  };
}
