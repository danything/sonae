/**
 * 外 (気象庁など) のページ・JSON・zip を取る。tools/ の道具は、外から取るものをみなこれで取る (上限と試し直しをそろえる)。
 *   bun tools/areas/fetch.ts <URL> <書く先> <1 回の上限 (秒)> [大きさの上限 (MB)。既定 300]
 * TS からは fetchBytes を import する。bun の slim には curl が無い。
 *
 * GitHub Actions のランナーから xml.kishou.go.jp へは、ときどき接続が切れたり応答が返らなかったりする
 * (2026-12-07 に確かめた。31 回中 5 回)。上限を付けずに待つと bun の fetch が 6 分ほど返らないので、
 * 1 回ごとに時間の上限を付け、間を空けて 3 回まで試す。試し直すかどうかは nextTry が決める:
 * - 408・5xx と、つながらない・応答が返らないときは、15 秒あけて試し直す。429・503 は Retry-After に従う (2 分まで。それより長ければ諦める)
 * - ほかの 4xx は、試し直しても変わらないので、すぐ失敗にする
 * - 途中まで受けて (1 MB を超えて) から切れたときは、試し直さない。zip (1 つ 90〜150 MB) を始めから何度も取らないため
 * - リダイレクトは追わない (今の取り先はどれもリダイレクトしない。2026-12-08 に確かめた)。別のホストや http に飛ばされても取らないため
 * - 本文は読みながら数え、大きさの上限を超えたら切る (試し直さない)
 * 取れなければ、URL と理由を出して 1 で終わる (fetchBytes は例外を投げる)。
 */

export const USER_AGENT = "sonae (+https://github.com/danything/sonae)";
export const TRIES = 3;
/** 試し直すまでの間 (Retry-After が無いとき) */
export const WAIT_MS = 15_000;
/** Retry-After がこれより長ければ、待たずに諦める */
export const RETRY_AFTER_MAX_MS = 120_000;
/** これより多く受けてから切れたら、試し直さない */
export const PARTIAL_MAX_BYTES = 1_000_000;
const DEFAULT_MAX_MB = 300;

/** 1 回の失敗 */
export type Failure =
  /** HTTP の応答 (2xx・3xx 以外) */
  | { status: number; retryAfter: string | null }
  /** つながらない・切れた・時間切れ。received は受けた本文のバイト数 */
  | { error: string; received: number }
  /** 試し直しても変わらないもの (大きさの上限・リダイレクト) */
  | { fatal: string };

export type Next =
  { retry: true; waitMs: number } | { retry: false; why: string };

/** attempt 回目 (1 から) の失敗のあとに、試し直すかどうかと、どれだけ待つか */
export function nextTry(f: Failure, attempt: number, now = Date.now()): Next {
  if ("fatal" in f) return { retry: false, why: "試し直しても変わらない" };
  if ("error" in f && f.received > PARTIAL_MAX_BYTES)
    return {
      retry: false,
      why: "途中まで受けてから切れたので、始めから取り直さない",
    };
  if ("status" in f) {
    const s = f.status;
    if (s === 429 || s === 503) {
      const ms = retryAfterMs(f.retryAfter, now);
      if (ms !== undefined && ms > RETRY_AFTER_MAX_MS)
        return {
          retry: false,
          why: `Retry-After が ${Math.ceil(ms / 1000)} 秒と長い`,
        };
      if (attempt >= TRIES) return { retry: false, why: `${TRIES} 回試した` };
      return {
        retry: true,
        waitMs: ms === undefined ? WAIT_MS : Math.max(ms, 1000),
      };
    }
    if (s !== 408 && s < 500)
      return { retry: false, why: `HTTP ${s} は試し直しても変わらない` };
  }
  if (attempt >= TRIES) return { retry: false, why: `${TRIES} 回試した` };
  return { retry: true, waitMs: WAIT_MS };
}

/** Retry-After (秒か HTTP の日時) をミリ秒にする。無い・読めなければ undefined */
export function retryAfterMs(
  value: string | null,
  now = Date.now(),
): number | undefined {
  const v = value?.trim();
  if (!v) return undefined;
  if (/^\d+$/.test(v)) return Number(v) * 1000;
  const at = Date.parse(v);
  return Number.isNaN(at) ? undefined : Math.max(0, at - now);
}

class Fatal extends Error {}

/** 取り方。試験で差し替える */
type Get = (url: string, init: RequestInit) => Promise<Response>;

/** 1 回取る。取れれば本文、取れなければ失敗の中身 */
async function once(
  url: string,
  limitMs: number,
  maxBytes: number,
  get: Get,
): Promise<{ body: Uint8Array } | { failure: Failure; reason: string }> {
  let received = 0;
  try {
    const res = await get(url, {
      headers: { "User-Agent": USER_AGENT },
      signal: AbortSignal.timeout(limitMs),
      redirect: "manual",
    });
    if (res.status >= 300 && res.status < 400) {
      await res.body?.cancel();
      throw new Fatal(
        `HTTP ${res.status} で ${res.headers.get("location") ?? "(行き先なし)"} へのリダイレクト。追わない`,
      );
    }
    if (!res.ok) {
      await res.body?.cancel();
      return {
        failure: {
          status: res.status,
          retryAfter: res.headers.get("retry-after"),
        },
        reason: `HTTP ${res.status}`,
      };
    }
    const length = Number(res.headers.get("content-length"));
    if (Number.isFinite(length) && length > maxBytes) {
      await res.body?.cancel();
      throw new Fatal(
        `大きさ ${length} バイトが上限 ${maxBytes} バイトを超える`,
      );
    }
    if (!res.body) return { body: new Uint8Array() };
    const chunks: Uint8Array[] = [];
    const reader = res.body.getReader();
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      received += value.byteLength;
      if (received > maxBytes) {
        await reader.cancel();
        throw new Fatal(`上限 ${maxBytes} バイトを超えたので切った`);
      }
      chunks.push(value);
    }
    return { body: Buffer.concat(chunks) };
  } catch (e) {
    const reason = e instanceof Error ? `${e.name}: ${e.message}` : String(e);
    if (e instanceof Fatal)
      return { failure: { fatal: reason }, reason: e.message };
    return {
      failure: { error: reason, received },
      reason: `${reason} (${received} バイト受けた所で)`,
    };
  }
}

/** URL (https だけ) を取る。1 回ごとに seconds 秒、本文は maxMB MB まで。試し直しは nextTry */
export async function fetchBytes(
  url: string,
  {
    seconds,
    maxMB = DEFAULT_MAX_MB,
    get = fetch,
  }: { seconds: number; maxMB?: number; get?: Get },
): Promise<Uint8Array> {
  if (new URL(url).protocol !== "https:")
    throw new Error(`https でない URL は取らない: ${url}`);
  for (let i = 1; ; i++) {
    const start = performance.now();
    const took = () => `${((performance.now() - start) / 1000).toFixed(1)} 秒`;
    const got = await once(url, seconds * 1000, maxMB * 1_000_000, get);
    if ("body" in got) {
      console.error(
        `取った: ${url} (${got.body.byteLength} バイト、${took()})`,
      );
      return got.body;
    }
    const next = nextTry(got.failure, i);
    console.error(
      `${url} を取れない (${i}/${TRIES} 回目、${took()}): ${got.reason}`,
    );
    if (!next.retry)
      throw new Error(`${url} を取れない: ${got.reason} (${next.why})`);
    await Bun.sleep(next.waitMs);
  }
}

if (import.meta.main) {
  const [url, out, seconds, mb] = process.argv.slice(2);
  const limit = Number(seconds);
  const maxMB = mb === undefined ? DEFAULT_MAX_MB : Number(mb);
  if (!url || !out || !(limit > 0) || !(maxMB > 0)) {
    console.error(
      "使い方: bun fetch.ts <URL> <書く先> <1 回の上限 (秒)> [大きさの上限 (MB)]",
    );
    process.exit(2);
  }
  try {
    await Bun.write(out, await fetchBytes(url, { seconds: limit, maxMB }));
  } catch (e) {
    console.error(e instanceof Error ? e.message : String(e));
    process.exit(1);
  }
}
