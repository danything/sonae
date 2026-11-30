/**
 * 張り直しの間隔と、WebSocket を張り続けるループ。P2P・Wolfx・EMSC・SeisJS・AXIS で同じものを使う。
 *
 * - 指数のバックオフに揺らぎを足す (既定は 1 秒から倍々、上限 30 秒、full jitter。EMSC は自分の間隔を渡す)
 * - 60 秒つながっていたら間隔を戻す
 * - 決まった時間 (既定 90 秒。情報源ごとに変える。P2P・AXIS は見ない) 何も来なければ (heartbeat も含めて) 切れたとみなして張り直す
 */

import { Backoff } from "#lib/backoff.ts";
import type { SourceId, SourceStatus, SourceTransport } from "#lib/model.ts";
import { nowIso } from "#lib/server/time.ts";

// 間隔の決め方は画面の SSE の張り直しと同じ (`#lib/backoff.ts`)
export { Backoff };

/** 止める合図が来たら早く起きる sleep */
export function sleep(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    if (signal.aborted) return resolve();
    const t = setTimeout(done, ms);
    function done() {
      clearTimeout(t);
      signal.removeEventListener("abort", done);
      resolve();
    }
    signal.addEventListener("abort", done, { once: true });
  });
}

/** 情報源ごとの状態。変わったら onChange に知らせる */
export class StatusTracker {
  private value: SourceStatus;
  constructor(
    id: SourceId,
    private readonly onChange?: (s: SourceStatus) => void,
    transport?: SourceTransport,
  ) {
    this.value = { id, state: "connecting", since: nowIso() };
    if (transport) this.value.transport = transport;
  }
  get(): SourceStatus {
    return { ...this.value };
  }
  set(state: SourceStatus["state"], error?: string): void {
    const changed = state !== this.value.state;
    this.value = {
      ...this.value,
      state,
      since: changed ? nowIso() : this.value.since,
      lastError: error ?? this.value.lastError,
    };
    if (changed || error) this.onChange?.(this.get());
  }
  /** 直ったとき。直近のエラーを消して知らせる (エラーが無ければ何もしない) */
  recovered(): void {
    if (this.value.lastError === undefined) return;
    this.value = { ...this.value };
    delete this.value.lastError;
    this.onChange?.(this.get());
  }
  /** 状態に添える中身 (災害時の通行止めの見つけた災害) を替えて知らせる */
  detail(d: Pick<SourceStatus, "roads">): void {
    this.value = { ...this.value, ...d };
    this.onChange?.(this.get());
  }
  seen(message: boolean): void {
    const at = nowIso();
    this.value.lastSeenAt = at;
    if (message) this.value.lastMessageAt = at;
  }
}

/**
 * `load` を `everyMs` ごとに呼ぶ (観測点の表を 1 日ごとに取り直すなど)。false が返ったら、
 * 10 分から倍々 (上限 6 時間) の間隔で呼び直す
 */
export async function refreshLoop(
  load: (signal: AbortSignal) => Promise<boolean>,
  everyMs: number,
  wait: (ms: number, signal: AbortSignal) => Promise<void>,
  signal: AbortSignal,
): Promise<void> {
  let fail = 0;
  while (!signal.aborted) {
    const ok = await load(signal);
    fail = ok ? 0 : fail + 1;
    await wait(
      ok ? everyMs : Math.min(6 * 60 * 60_000, 10 * 60_000 * 2 ** (fail - 1)),
      signal,
    );
  }
}

/** WebSocket の必要なところだけ (テストで差し替える) */
export interface SocketLike {
  send(data: string): void;
  close(): void;
  addEventListener(type: "open", fn: () => void): void;
  addEventListener(type: "message", fn: (e: { data: unknown }) => void): void;
  addEventListener(type: "close", fn: () => void): void;
  addEventListener(type: "error", fn: (e: unknown) => void): void;
}
export type Connect = (url: string) => SocketLike;

// Bun の WebSocket は headers を受ける (DOM の型には無い)
export const BunWebSocket = WebSocket as unknown as new (
  url: string,
  options: { headers: Record<string, string> },
) => SocketLike;

const defaultConnect: Connect = (url) =>
  new BunWebSocket(url, { headers: { "user-agent": USER_AGENT } });

/** 情報源に名乗る名前。個人の連絡先は入れない */
export const USER_AGENT = "sonae (+https://github.com/danything/sonae)";

export interface SocketLoopOptions {
  url: string;
  signal: AbortSignal;
  status: StatusTracker;
  connect?: Connect;
  backoff?: Backoff;
  /**
   * 何も来なければ切れたとみなす時間。null で見ない (サーバーが定期に送ってこない P2P・AXIS。切れたことは close で知る)。
   * つながるまでは、どちらでも 30 秒で打ち切る
   */
  idleMs?: number | null;
  stableMs?: number;
  /** つながったとき (埋め直しに使う) */
  onOpen?(ws: SocketLike): void | Promise<void>;
  onMessage(text: string, ws: SocketLike): void;
  /** つながっていた接続が切れたとき (止めたときも)。onOpen で始めた定期の処理を止める */
  onClose?(ws: SocketLike): void;
  sleep?: (ms: number, signal: AbortSignal) => Promise<void>;
  log?: (msg: string) => void;
  /**
   * 止めたときに状態を「停止」にしない (呼ぶ側が続けて別の接続先へ張り直すとき。AXIS は接続先の一覧を取り直す)
   */
  keepStateOnStop?: boolean;
}

const CONNECT_TIMEOUT = 30_000;

/** 止めるまで張り続ける */
export async function runSocket(o: SocketLoopOptions): Promise<void> {
  const connect = o.connect ?? defaultConnect;
  const backoff = o.backoff ?? new Backoff();
  const idleMs = o.idleMs === undefined ? 90_000 : o.idleMs;
  const stableMs = o.stableMs ?? 60_000;
  const wait = o.sleep ?? sleep;
  const log = o.log ?? ((m: string) => console.log(m));
  while (!o.signal.aborted) {
    o.status.set("connecting");
    const openedAt = await once(o, connect, idleMs, log);
    if (o.signal.aborted) break;
    if (openedAt !== undefined && Date.now() - openedAt >= stableMs)
      backoff.reset();
    const delay = backoff.next();
    o.status.set("retrying");
    log(
      `[${o.status.get().id}] 切れました。${Math.round(delay / 100) / 10} 秒後に張り直します`,
    );
    await wait(delay, o.signal);
  }
  if (!o.keepStateOnStop) o.status.set("stopped");
}

/** 1 回つないで、切れるまで待つ。つながった時刻を返す (つながらなければ undefined) */
function once(
  o: SocketLoopOptions,
  connect: Connect,
  idleMs: number | null,
  log: (m: string) => void,
): Promise<number | undefined> {
  return new Promise((resolve) => {
    let openedAt: number | undefined;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let ws: SocketLike;
    let done = false;
    const finish = () => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      o.signal.removeEventListener("abort", stop);
      try {
        ws?.close();
      } catch {
        // もう閉じている
      }
      if (openedAt !== undefined) {
        try {
          o.onClose?.(ws);
        } catch (e) {
          log(`[${o.status.get().id}] 切れたときの後始末に失敗しました: ${e}`);
        }
      }
      resolve(openedAt);
    };
    const stop = () => finish();
    const arm = () => {
      clearTimeout(timer);
      const limit = openedAt === undefined ? CONNECT_TIMEOUT : idleMs;
      if (limit === null) return;
      timer = setTimeout(() => {
        log(
          `[${o.status.get().id}] ${limit / 1000} 秒何も来ないので張り直します`,
        );
        o.status.set("retrying", "無通信");
        finish();
      }, limit);
    };
    try {
      ws = connect(o.url);
    } catch (e) {
      o.status.set("retrying", String(e));
      return resolve(undefined);
    }
    o.signal.addEventListener("abort", stop, { once: true });
    arm();
    ws.addEventListener("open", () => {
      openedAt = Date.now();
      o.status.set("connected");
      o.status.seen(false);
      arm();
      void Promise.resolve(o.onOpen?.(ws)).catch((e: unknown) =>
        log(`[${o.status.get().id}] 埋め直しに失敗しました: ${e}`),
      );
    });
    ws.addEventListener("message", (e) => {
      arm();
      const text =
        typeof e.data === "string"
          ? e.data
          : e.data instanceof ArrayBuffer || ArrayBuffer.isView(e.data)
            ? new TextDecoder().decode(e.data as ArrayBuffer)
            : String(e.data);
      try {
        o.onMessage(text, ws);
      } catch (err) {
        log(`[${o.status.get().id}] 受けたものを扱えませんでした: ${err}`);
      }
    });
    ws.addEventListener("error", (e) => {
      const msg =
        e && typeof e === "object" && "message" in e
          ? String((e as { message: unknown }).message)
          : "WebSocket のエラー";
      o.status.set("retrying", msg);
    });
    ws.addEventListener("close", finish);
  });
}

/** 待てば取れそうな HTTP の失敗か (5xx・408・429)。404・410 などは取り直しても取れない */
export const retryableStatus = (status: number): boolean =>
  status >= 500 || status === 408 || status === 429;

/** 情報源の本体を読む上限 (開いた後の大きさ)。いちばん大きい気象庁ホームページの警報の全国の一覧が 1.3MB */
export const MAX_BODY_BYTES = 8 * 1024 * 1024;

/** 本体が上限より大きかった (取り直しても同じなので、取り直さない失敗) */
export class BodyTooLarge extends Error {
  constructor(url: string, max = MAX_BODY_BYTES) {
    super(`${url} の本体が ${max / 1024 / 1024}MB を超えました`);
  }
}

/** 本体を上限まで読んで文字にする。超えたら読むのをやめて `BodyTooLarge` */
export async function readTextCapped(
  res: Response,
  url: string,
  max = MAX_BODY_BYTES,
): Promise<string> {
  const reader = res.body?.getReader();
  if (!reader) return "";
  const parts: Uint8Array[] = [];
  let total = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    total += value.byteLength;
    if (total > max) {
      reader.cancel().catch(() => {});
      throw new BodyTooLarge(url, max);
    }
    parts.push(value);
  }
  return new TextDecoder().decode(Buffer.concat(parts));
}
