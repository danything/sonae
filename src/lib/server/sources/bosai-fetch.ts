/**
 * 気象庁ホームページ (bosai) の JSON を取る道具。予備の源 (`jma-bosai-weather`・`jma-bosai-eqvol`) が使う
 * (docs/design.md の 2.1 の「予備の源」)。
 *
 * - 一覧は条件付きで取る (`If-None-Match` と `If-Modified-Since`)。変わっていなければ 304 で本体を運ばない
 * - 控え (ETag・Last-Modified) を覚えるのは呼ぶ側が決める (`remember`)。採れなかった報があっても控えは覚え、
 *   読み直すときは手元の本文を使う (変わっていない一覧を取り直さない)
 * - 圧縮は fetch の既定 (`Accept-Encoding: gzip, deflate, br, zstd`) に任せる。警報の全国の一覧は 1.3MB あるが、
 *   運ぶのは圧縮した 48KB ほど (2026-11-28 に確かめた)
 * - 本体は開いた後で `MAX_BODY_BYTES` (8MB) までしか読まない (形が変わって大きくなっても、メモリを食い尽くさない)
 * - 主の源が取れない間だけ回すループ (`runStandby`) も、2 つの予備で同じものを使う
 */

import type { SourceStatus } from "#lib/model.ts";

import {
  BodyTooLarge,
  MAX_BODY_BYTES,
  readTextCapped,
  retryableStatus,
  type StatusTracker,
  USER_AGENT,
} from "./retry.ts";

export interface BosaiValidators {
  etag?: string;
  modified?: string;
}

/** 取った本文と、次に条件を付けるための控え */
export interface BosaiBody {
  text: string;
  validators: BosaiValidators;
}

/** 200 でも 304 でもないとき。`status` を見て、取り直すか (5xx など) 諦めるか (404・410) を決める */
export class BosaiHttpError extends Error {
  constructor(
    url: string,
    readonly status: number,
  ) {
    super(`${url} が ${status} を返しました`);
  }
}

export class BosaiFetcher {
  private readonly validators = new Map<string, BosaiValidators>();

  constructor(
    private readonly doFetch: typeof fetch = fetch,
    private readonly timeoutMs = 20_000,
  ) {}

  /** 取る。`conditional` なら覚えた控えを付け、304 なら undefined。200 でも 304 でもなければ `BosaiHttpError` */
  async get(
    url: string,
    signal: AbortSignal,
    conditional: boolean,
  ): Promise<BosaiBody | undefined> {
    const headers: Record<string, string> = { "user-agent": USER_AGENT };
    const v = conditional ? this.validators.get(url) : undefined;
    if (v?.etag) headers["if-none-match"] = v.etag;
    if (v?.modified) headers["if-modified-since"] = v.modified;
    const res = await this.doFetch(url, {
      headers,
      signal: AbortSignal.any([signal, AbortSignal.timeout(this.timeoutMs)]),
    });
    if (res.status === 304) {
      void res.body?.cancel();
      return undefined;
    }
    if (!res.ok) {
      void res.body?.cancel();
      throw new BosaiHttpError(url, res.status);
    }
    return {
      text: await readText(res, url),
      validators: {
        etag: res.headers.get("etag") ?? undefined,
        modified: res.headers.get("last-modified") ?? undefined,
      },
    };
  }

  /** 次からこの控えを付けて取る。控えが無い応答なら前の控えを捨てる (古い控えで 304 をもらい、変わった本文を読み損ねない) */
  remember(url: string, v: BosaiValidators): void {
    if (v.etag || v.modified) this.validators.set(url, v);
    else this.validators.delete(url);
  }
}

/** 取り直してよい失敗か (5xx・408・429・つながらない・時間切れ)。404・410・大きすぎる本文などは取り直しても取れない */
export function retryable(err: unknown): boolean {
  if (err instanceof BosaiHttpError) return retryableStatus(err.status);
  return true;
}

export { MAX_BODY_BYTES };

/** 本体を上限まで読む。超えたら 413 の `BosaiHttpError` (取り直さない失敗) */
async function readText(res: Response, url: string): Promise<string> {
  try {
    return await readTextCapped(res, url);
  } catch (e) {
    if (!(e instanceof BodyTooLarge)) throw e;
    const err = new BosaiHttpError(url, 413);
    err.message = e.message;
    throw err;
  }
}

/** 予備の 1 回の間隔。配信元の max-age (60 秒) より短くしない */
export const BOSAI_INTERVAL_MS = 60_000;
/** 主のフィードがこれより長く取れなければ、予備を取得する (主は 60 秒ごとなので、続けて 3 回ほど取れないとき) */
export const STANDBY_GRACE_MS = 3 * 60_000;
/** 主のフィードが最後に取れた時刻から、これだけ前の報までは予備でも採る (フィードに載るまでの遅れの分) */
const OVERLAP_MS = 10 * 60_000;
/** 主のフィードが一度も取れていないときに、予備で採る報の古さの上限 */
const COLD_START_MS = 24 * 60 * 60_000;
const MAX_BACKOFF_MS = 15 * 60_000;

/** 主のフィードが取れていないか (予備を取得するか) */
export function primaryDown(s: SourceStatus, now: number): boolean {
  if (s.state === "connected" || s.state === "off") return false;
  const last = Date.parse(s.lastSeenAt ?? s.since);
  return !Number.isFinite(last) || now - last > STANDBY_GRACE_MS;
}

/** 予備で採る報の時刻の下限。主のフィードが最後に取れた時刻 (に余裕を持たせる) より前の報は、気象庁 XML で受けている */
function cutoff(p: SourceStatus, now: number): number {
  const last = p.lastSeenAt ? Date.parse(p.lastSeenAt) : Number.NaN;
  return Number.isFinite(last) ? last - OVERLAP_MS : now - COLD_START_MS;
}

/** 予備の 1 つの一覧を取る処理。読めない報・取れない報の訳を返す (待つ長さは延ばさず、受信の状態に出す) */
export type StandbyPart = (
  signal: AbortSignal,
  since: number,
) => Promise<string[] | void>;

export interface StandbyLoop {
  status: StatusTracker;
  /** 主の源のいまの状態 */
  primary: () => SourceStatus;
  /** 一覧ごとの名前と取る処理。1 つの一覧の失敗で、ほかの一覧を待たせない */
  parts: readonly (readonly [string, StandbyPart])[];
  now: () => number;
  wait: (ms: number, signal: AbortSignal) => Promise<void>;
  log: (m: string) => void;
  tag: string;
}

/**
 * 主の源が取れない間だけ、1 分ごとに一覧を取る。取れている間は `standby` で何も取得しない。
 * 続けて取れない一覧だけ、倍々 (上限 15 分) に間を空ける (ほかの一覧は 1 分ごとのまま)
 */
export async function runStandby(
  o: StandbyLoop,
  signal: AbortSignal,
): Promise<void> {
  const { status, now } = o;
  /** 一覧ごとの、続けて取れなかった数と、次に取得する時刻と、最後の訳 */
  const held = new Map<
    string,
    { fail: number; until: number; error: string }
  >();
  while (!signal.aborted) {
    if (!primaryDown(o.primary(), now())) {
      held.clear();
      status.set("standby");
      await o.wait(BOSAI_INTERVAL_MS, signal);
      continue;
    }
    // 主が落ちている間は主の最後に取れた時刻が動かないので、境は落ちてから変わらない。
    // 一覧が 304 の間に境が動いても、受けた報は ctx.seen で除くので二重にはならない
    const since = cutoff(o.primary(), now());
    const errors: string[] = [];
    /** 一覧は取れたが、読めない報・取れない報があった訳 */
    const problems: string[] = [];
    for (const [name, part] of o.parts) {
      const h = held.get(name);
      if (h && h.until > now()) {
        errors.push(h.error);
        continue;
      }
      try {
        problems.push(...((await part(signal, since)) ?? []));
        held.delete(name);
      } catch (err) {
        if (signal.aborted) break;
        o.log(`${o.tag} 取れませんでした: ${err}`);
        const fail = (h?.fail ?? 0) + 1;
        const backoff = Math.min(
          MAX_BACKOFF_MS,
          BOSAI_INTERVAL_MS * 2 ** (fail - 1),
        );
        // 1 回目の失敗は次の回 (1 分後) に取り直す。間は回の間隔から少し引いて、時計のずれで 1 回飛ばさない
        held.set(name, {
          fail,
          until: now() + backoff - BOSAI_INTERVAL_MS / 2,
          error: String(err),
        });
        errors.push(String(err));
      }
    }
    if (signal.aborted) break;
    if (errors.length === 0) {
      status.seen(false);
      if (problems.length > 0) status.set("retrying", problems.join(" / "));
      else {
        status.set("connected");
        status.recovered();
      }
    } else status.set("retrying", [...errors, ...problems].join(" / "));
    // 回の間はいつも 1 分 (主が戻れば次の回で待機に戻る)
    await o.wait(BOSAI_INTERVAL_MS, signal);
  }
  status.set("stopped");
}
