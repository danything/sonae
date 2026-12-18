/**
 * J-SHIS のお知らせ (トップページの「お知らせ」。WordPress の RSS `/feed/`) を見て、新しいものが出たら中継の J-SHIS の
 * 画像を捨てる (docs/map.md の「J-SHIS」)。
 *
 * J-SHIS は、公開した画像に誤りがあれば版を変えずに差し替え、差し替えと新しいデータはお知らせに出す
 * (J-SHIS 公開担当からの回答、2026-12-18)。WMS の画像は ETag も Last-Modified も返さないので、取り直さずに
 * 差し替えを知るには、お知らせを見るしかない。お知らせの題からは画像に関わるかを確かには読めないので、
 * メンテナンスの知らせのほかは、どれが出ても捨てる (捨てた画像は、見る人が読んだときに取り直す)。
 *
 * 見るのは、J-SHIS の図が読まれたときに、前に見てから 1 日たっていれば 1 回だけ (誰も見ていないときは取りに行かない)。
 * `If-None-Match`・`If-Modified-Since` を付けるので、変わっていなければ本体を運ばない
 */

import { readCapped } from "#lib/server/relay.ts";
import { USER_AGENT } from "#lib/server/sources/retry.ts";

export const JSHIS_FEED = "https://www.j-shis.bosai.go.jp/feed/";
/** お知らせを見る間隔 */
const CHECK_EVERY_MS = 86_400_000;
/** 取れなかったときに見直すまで */
const RETRY_MS = 3_600_000;
const TIMEOUT_MS = 15_000;
const MAX_FEED_BYTES = 1024 * 1024;
/** 画像に関わらないお知らせ (保守による停止) */
const IGNORE = /メンテナンス/;

export interface FeedItem {
  title: string;
  /** 出た時刻 (ミリ秒) */
  at: number;
}

const unwrap = (s: string) =>
  s.replace(/^\s*<!\[CDATA\[([\s\S]*?)\]\]>\s*$/, "$1").trim();

/** RSS の item の題と出た時刻。読めない item は飛ばす */
export function parseFeed(xml: string): FeedItem[] {
  const out: FeedItem[] = [];
  for (const m of xml.matchAll(/<item>([\s\S]*?)<\/item>/g)) {
    const body = m[1] ?? "";
    const title = /<title>([\s\S]*?)<\/title>/.exec(body)?.[1];
    const date = /<pubDate>([\s\S]*?)<\/pubDate>/.exec(body)?.[1];
    const at = date ? Date.parse(unwrap(date)) : Number.NaN;
    if (title === undefined || !Number.isFinite(at)) continue;
    out.push({ title: unwrap(title), at });
  }
  return out;
}

interface Options {
  /** 新しいお知らせが出たときに呼ぶ (画像を捨てる) */
  onNews: (items: FeedItem[]) => void | Promise<void>;
  fetch?: typeof fetch;
  now?: () => number;
}

export class JshisNews {
  private readonly fetcher: typeof fetch;
  private readonly now: () => number;
  /** 次に見てよい時刻 */
  private nextAt = 0;
  private running = false;
  private etag?: string;
  private lastModified?: string;
  /** 見たお知らせのうち、いちばん新しい時刻。初めて見たときは、それより前を新しいとみなさない */
  private newest?: number;

  constructor(private readonly o: Options) {
    this.fetcher = o.fetch ?? fetch;
    this.now = o.now ?? Date.now;
  }

  /** J-SHIS の図が読まれたときに呼ぶ。前に見てから 1 日たっていれば、裏でお知らせを見る */
  poke(): void {
    if (this.running || this.now() < this.nextAt) return;
    this.running = true;
    void this.check()
      .catch((e) => {
        this.nextAt = this.now() + RETRY_MS;
        console.warn(
          `[jshis-news] お知らせを読めませんでした (${e instanceof Error ? e.message : "error"})`,
        );
      })
      .finally(() => {
        this.running = false;
      });
  }

  /** お知らせを 1 回見る (試験から直接呼ぶ) */
  async check(): Promise<void> {
    const headers: Record<string, string> = { "user-agent": USER_AGENT };
    if (this.etag) headers["if-none-match"] = this.etag;
    if (this.lastModified) headers["if-modified-since"] = this.lastModified;
    const res = await this.fetcher(JSHIS_FEED, {
      headers,
      redirect: "error",
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
    if (res.status === 304) {
      void res.body?.cancel();
      this.nextAt = this.now() + CHECK_EVERY_MS;
      return;
    }
    if (!res.ok) {
      void res.body?.cancel();
      throw new Error(`status ${res.status}`);
    }
    const body = await readCapped(res, MAX_FEED_BYTES);
    if (!body) throw new Error("too large");
    const items = parseFeed(new TextDecoder().decode(body));
    if (items.length === 0) throw new Error("no items");
    const newest = Math.max(...items.map((i) => i.at));
    const before = this.newest;
    const fresh =
      before === undefined
        ? []
        : items.filter((i) => i.at > before && !IGNORE.test(i.title));
    // 捨てられなかったら、見たことにしない (次に見たときに同じお知らせで捨て直す)
    if (fresh.length > 0) await this.o.onNews(fresh);
    this.newest = Math.max(newest, before ?? newest);
    this.etag = res.headers.get("etag") ?? undefined;
    this.lastModified = res.headers.get("last-modified") ?? undefined;
    this.nextAt = this.now() + CHECK_EVERY_MS;
  }
}
