/**
 * 画面の入口 (本文の最後の module script)。埋め込んだデータを読み、いまの姿に入れ、部品を動かし、SSE につなぐ。
 * 画面はサーバー (Razor) が描いたものをそのまま使い、選び直し・取り直しでは
 * `/api/page?…&view=1` の値 (view) と詳しい内容の HTML (detail) を読む (page の組が bind で入れる)
 */
import type { App } from "./app.ts";
import { fetchPage, type PageData, publicReader, readBoot } from "./boot.ts";
import { mountMenus } from "./menu.ts";
import { clientUrl } from "./page/client.ts";
import { parts } from "./parts/index.ts";
import { isPublic } from "./public.ts";
import { createReader } from "./reload.ts";
import { batch, signal } from "./signal.ts";
import { alerter } from "./state/alerter.ts";
import { live } from "./state/live.ts";
import { sync } from "./state/sync.ts";

const data = signal(readBoot());
if (data.value.site) live.setSite(data.value.site);
live.seed(data.value.snapshot);

/** `to` の画面の値を読む (端末に覚えるものを足して) */
const read = isPublic()
  ? publicReader(data.value.snapshot, fetch, data.value.site?.rev)
  : (url: URL) => fetchPage(url, fetch, true);
const load = (to: URL) => read(clientUrl(to));
const take = (next: PageData) =>
  batch(() => {
    data.value = next;
    live.seed(next.snapshot);
  });

const { router, refresh } = createReader(load, take);

const app: App = { data, router, live, alerter, refresh };

for (const el of document.querySelectorAll<HTMLElement>("[data-mount]")) {
  const name = el.dataset.mount ?? "";
  const part = parts[name];
  if (part) part(el, app);
  else console.warn(`[sonae] 部品 ${name} がありません`);
}
// HTML だけで書いたメニュー (部品が動かすものは、その部品が動かす)
mountMenus();

alerter.start();
live.connect(
  () => refresh(true),
  (e) => alerter.handle(e),
  (ok) => alerter.connection(ok),
  (settings) => sync.receive(settings),
  () => alerter.stopReading(),
);
