import { JshisNews } from "#lib/server/jshis-news.ts";
import { relay } from "#lib/server/relay.ts";

import type { RequestHandler } from "./$types";

/** J-SHIS のお知らせを見て、新しいものが出たら覚えた J-SHIS の画像を捨てる (`#lib/server/jshis-news.ts`) */
let news: JshisNews | undefined;
const jshisNews = () =>
  (news ??= new JshisNews({
    onNews: async (items) => {
      await relay().purge("jshis");
      console.info(
        `[jshis-news] J-SHIS のお知らせが出たので、覚えた J-SHIS の画像を捨てました: ${items.map((i) => i.title).join(" / ")}`,
      );
    },
  }));

/**
 * 外のもの (地図のタイル・時刻の表など) の中継 (docs/design.md の 2.14)。ログインの後ろ (hooks) にあり、
 * どの源のどのパスを通すかは `#lib/server/relay.ts` の表が決める。要求のパスや問い合わせはログに出さない。
 * 見る人が要求を取り消したら (地図を動かして要らなくなったタイルなど)、まだ取得を始めていなければやめる
 */
export const GET: RequestHandler = ({ params, url, request }) => {
  if (params.source === "jshis") jshisNews().poke();
  return relay().handle(
    params.source,
    params.path,
    url.searchParams,
    request.headers,
    request.signal,
  );
};
