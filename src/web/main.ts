/**
 * 画面の入口 (本文の最後の module script)。埋め込んだデータを読み、いまの姿に入れ、部品を描き、SSE につなぐ
 * (+layout.svelte と同じ順)。部品は同期で描く (最初の描画に間に合わせる)
 */
import type { App } from "./app.ts";
import { fetchPage, readBoot } from "./boot.ts";
import { mountMenus } from "./menu.ts";
import { parts } from "./parts/index.ts";
import { createRouter } from "./router.ts";
import { batch, signal } from "./signal.ts";
import { alerter } from "./state/alerter.ts";
import { live } from "./state/live.ts";

const data = signal(readBoot());
live.seed(data.value.snapshot);

const router = createRouter(async (to) => {
  const next = await fetchPage(to);
  batch(() => {
    data.value = next;
    live.seed(next.snapshot);
  });
});

const app: App = { data, router, live, alerter };

for (const el of document.querySelectorAll<HTMLElement>("[data-mount]")) {
  const name = el.dataset.mount ?? "";
  const part = parts[name];
  if (part) part(el, app);
  else console.warn(`[sonae] 部品 ${name} がありません`);
}
// HTML だけで書いたメニュー (部品が描いたものは、その部品が動かす)
mountMenus();

// 埋め直しが多すぎると SSE が resync を送ってくる。いまの URL のデータを取り直す。
// resync は 1 回しか来ないので、取り直せなければ 5 秒ごとにやり直す
const resync = (): void => {
  fetchPage(router.url.peek())
    .then((next) =>
      batch(() => {
        data.value = next;
        live.seed(next.snapshot);
      }),
    )
    .catch(() => setTimeout(resync, 5000));
};
alerter.start();
live.connect(
  resync,
  (e) => alerter.handle(e),
  (ok) => alerter.connection(ok),
  (voice) => alerter.applyVoice(voice),
);
