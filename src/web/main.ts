/**
 * 画面の入口 (本文の最後の module script)。埋め込んだデータを読み、いまの姿に入れ、部品を動かし、SSE につなぐ。
 * 画面はサーバー (Razor) が描いたものをそのまま使い、選び直し・取り直しでは
 * `/api/page?…&view=1` の値 (view) と詳しい内容の HTML (detail) を読む (page の組が bind で入れる)
 */
import type { App } from "./app.ts";
import { fetchPage, publicReader, readBoot } from "./boot.ts";
import { mountMenus } from "./menu.ts";
import { clientUrl } from "./page/client.ts";
import { parts } from "./parts/index.ts";
import { isPublic } from "./public.ts";
import { createRouter } from "./router.ts";
import { batch, signal } from "./signal.ts";
import { alerter } from "./state/alerter.ts";
import { live } from "./state/live.ts";
import { sync } from "./state/sync.ts";

/** 読み直しを間引く長さ (SSE が続けて来たとき・打っている間) */
const REFRESH_MS = 200;
/** 公開モードで、SSE の合図の後に読み直すまでの長さをばらす幅 (地震のときに全員が同時に読まないように) */
const SPREAD_MS = 3000;

const data = signal(readBoot());
if (data.value.site) live.setSite(data.value.site);
live.seed(data.value.snapshot);

/** `to` の画面の値を読む (端末に覚えるものを足して) */
const read = isPublic()
  ? publicReader(data.value.snapshot, fetch, data.value.site?.rev)
  : (url: URL) => fetchPage(url, fetch, true);
const load = (to: URL) => read(clientUrl(to));
const take = (next: Awaited<ReturnType<typeof load>>) =>
  batch(() => {
    data.value = next;
    live.seed(next.snapshot);
  });

const router = createRouter(async (to) => take(await load(to)));

// いまの URL の値を読み直す。続けて呼ばれたら REFRESH_MS に 1 回 (読んでいる間に移ったら捨てる)
let timer: ReturnType<typeof setTimeout> | undefined;
let due = 0;
const refresh = (spread = false): void => {
  const wait =
    REFRESH_MS + (spread && isPublic() ? Math.random() * SPREAD_MS : 0);
  // ばらして待っている間に、待たない読み直し (人の操作など) が来たら、そちらを先にする
  if (timer !== undefined && due <= Date.now() + wait) return;
  clearTimeout(timer);
  due = Date.now() + wait;
  timer = setTimeout(() => {
    timer = undefined;
    const at = router.url.peek();
    load(at)
      .then((next) => {
        if (router.url.peek().href === at.href) take(next);
      })
      .catch(() => {
        // 次の合図で読み直す
      });
  }, wait);
};

const app: App = { data, router, live, alerter, refresh };

for (const el of document.querySelectorAll<HTMLElement>("[data-mount]")) {
  const name = el.dataset.mount ?? "";
  const part = parts[name];
  if (part) part(el, app);
  else console.warn(`[sonae] 部品 ${name} がありません`);
}
// HTML だけで書いたメニュー (部品が動かすものは、その部品が動かす)
mountMenus();

// 埋め直しが多すぎると SSE が resync を送ってくる。いまの URL のデータを取り直す。
// resync は 1 回しか来ないので、取り直せなければ 5 秒ごとにやり直す
const resync = (): void => {
  load(router.url.peek())
    .then(take)
    .catch(() => setTimeout(resync, 5000));
};
alerter.start();
live.connect(
  resync,
  (e) => alerter.handle(e),
  (ok) => alerter.connection(ok),
  (voice) => alerter.applyVoice(voice),
  (settings) => sync.receive(settings),
  () => alerter.stopReading(),
);
