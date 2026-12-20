/**
 * 画面ぜんたいで 1 つずつのもの。部品は `mount(el, props) => dispose` の形で、要るものだけを props で受ける
 * (`parts/index.ts` がここから渡す)
 */
import type { PageData } from "./boot.ts";
import type { Router } from "./router.ts";
import type { ReadSignal } from "./signal.ts";
import type { Alerter } from "./state/alerter.ts";
import type { Live } from "./state/live.ts";

export interface App {
  /** いまの画面のデータ (最初は埋め込んだもの、移るたびと取り直すたびに `/api/page` のもの) */
  data: ReadSignal<PageData>;
  router: Router;
  live: Live;
  alerter: Alerter;
  /** いまの URL の画面の値 (view=1) を読み直す (間引く)。SSE の合図・絞り込みを替えたとき・期限が来たとき */
  refresh: () => void;
}

/** 部品 1 つ。止める関数を返す */
export type Mount<P> = (el: HTMLElement, props: P) => () => void;
