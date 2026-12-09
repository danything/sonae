/**
 * AXIS (合同会社プリオリス、https://axis.prioris.jp/) の WebSocket。緊急地震速報 (`eew` チャンネル) を、
 * Wolfx と P2P地震情報に足す 3 つ目の源として受ける (docs/design.md の 2.1)。同じ接続で、気象庁の電文のチャンネル
 * (`jmx-*`) も受け、気象庁のフィードより早く着いた電文を気象庁のフィードと同じ源と鍵で入れる (axis-jmx.ts)。
 * どのチャンネルが来るかは、AXIS のアカウントで選んだチャンネルで決まる (接続で選ぶのではない)
 *
 * - **家庭ごとに AXIS に登録したトークン (`AXIS_TOKEN`) があるときだけ作る。** 無ければどこにもつながない。
 *   AXIS は、接続するソフトを配るときは使う人ごとに登録するよう求めている。2026-11-30 に、登録した人が自分の
 *   サーバーで受け、自分と同居の家族の画面と通知にだけ出す使い方は私的な利用に入ると、プリオリスから確かめた
 * - トークンは秘密。ログ・受信の状態・URL には出さない (接続は `Authorization` のヘッダーで送り、`?token=` は使わない)
 * - 接続先は Available Servers List API で 1 つ選ぶ。使い始めと、60 秒続かない接続 (`hello` の前でも後でも) が 5 回続いたときに選び直す (接続先が止まった・トークンが受け付けられなくなったときに、同じ所へ張り直し続けないため)。接続は 1 本 (1 アカウントの同時接続は 2 まで)
 * - つながると文字の `hello` が来る。JSON はその後から読む。上限を超えると `error: …` が来るので、切って間隔を空ける
 * - 接続を保つため、60 秒ごとに `hb` を送る (文書は 60 秒に 1 回ほどを勧める)。サーバーからの定期の送信は文書に無いので、
 *   無通信では切らず、切れたことは close で知る
 * - 張り直しは 5 秒から倍々、上限 10 分 (full jitter)。文書は指数のバックオフを求め、短い間の再接続を繰り返すアカウントは
 *   止めると書いている。上限を P2P・Wolfx (30 秒) より長くした
 * - トークンは月末で切れる。有効期限 (読めなければ日本時間の月末) まで 7 日を切ったら Token Refresh API で
 *   翌月末までのものに替え、DB の設定 (`settings`) に覚える。呼ぶのは 1 日に 1 回まで (文書は API を何度も呼ぶ
 *   アカウントを止めると書いている)。`AXIS_TOKEN` を新しいものに替えたら、有効期限の遅いほうを使う
 * - 受けたものの原文は残す (`raw_messages`)。読めない形のものも、訳を付けて原文を残す
 */

import type { Database } from "bun:sqlite";

import { Backoff } from "#lib/backoff.ts";
import { readSetting, writeSetting } from "#lib/server/settings.ts";

import type { JmxMessage } from "./axis-jmx.ts";
import { AXIS_HEARTBEAT, parseAxis } from "./axis-json.ts";
import { parseWeatherXml } from "./jma-weather.ts";
import { parseJmaXml } from "./jma-xml.ts";
import {
  BunWebSocket,
  runSocket,
  sleep,
  type SocketLike,
  StatusTracker,
  USER_AGENT,
} from "./retry.ts";
import type { Normalized, Source, SourceContext } from "./types.ts";

export const AXIS_SERVER_LIST = "https://axis.prioris.jp/api/server/list/";
export const AXIS_TOKEN_REFRESH = "https://axis.prioris.jp/api/token/refresh/";

/** 環境変数のトークン。空なら undefined (この源は作らない) */
export const axisToken = (): string | undefined =>
  process.env.AXIS_TOKEN?.trim() || undefined;

const DAY_MS = 24 * 60 * 60_000;
/** 有効期限までがこれより短くなったら、トークンを替える (文書は、今月の残りが 7 日を切ったら替えるよう書いている) */
const REFRESH_BEFORE_MS = 7 * DAY_MS;
/** トークンを替える時期か確かめる間隔 (手元の時計だけで決める。API を呼ぶのは 1 日に 1 回まで) */
const REFRESH_CHECK_MS = 6 * 60 * 60_000;
/** トークンが受け付けられないとき・契約が切れたときに、接続先の一覧を取り直すまで待つ長さ */
const REJECTED_WAIT_MS = 6 * 60 * 60_000;
const HEARTBEAT_MS = 60_000;
/** 60 秒続かない接続 (`hello` の前でも後でも) がこの回数続いたら、接続先の一覧を取り直す */
const MAX_FAILED_CONNECTS = 5;
/** この長さ続いた接続は、うまくつながったとみなす */
const STABLE_MS = 60_000;
/** 接続先の一覧と Token Refresh API の答えを待つ長さ (返らないまま、張り直しとトークンの替えが止まらないように) */
const HTTP_TIMEOUT_MS = 20_000;

/**
 * JWT の有効期限 (`exp`、ミリ秒)。読めなければ undefined。署名は確かめない (AXIS のサーバーが確かめる)。
 * 使うのは、どちらのトークンを使うかと、替える時期を決めるためだけ
 */
export function tokenExpiry(token: string): number | undefined {
  const part = token.split(".")[1];
  if (!part) return undefined;
  try {
    const json = JSON.parse(
      Buffer.from(
        part.replace(/-/g, "+").replace(/_/g, "/"),
        "base64",
      ).toString("utf8"),
    ) as { exp?: unknown };
    return typeof json.exp === "number" && Number.isFinite(json.exp)
      ? json.exp * 1000
      : undefined;
  } catch {
    return undefined;
  }
}

/** 日本時間で今月の終わり (翌月 1 日の 0 時) */
function monthEndJst(now: number): number {
  const jst = new Date(now + 9 * 60 * 60_000);
  return (
    Date.UTC(jst.getUTCFullYear(), jst.getUTCMonth() + 1, 1) - 9 * 60 * 60_000
  );
}

/** トークンを替える時期か。有効期限が読めなければ、日本時間の今月の終わりまでで決める */
export function refreshDue(token: string, now: number): boolean {
  const end = tokenExpiry(token) ?? monthEndJst(now);
  return end - now < REFRESH_BEFORE_MS;
}

/** 替えたトークンと、最後に Token Refresh API を呼んだ時刻の置き場 (DB の settings) */
export interface AxisTokenStore {
  token(): string | undefined;
  saveToken(token: string): void;
  refreshedAt(): number | undefined;
  markRefresh(at: number): void;
}

export function axisTokenStore(db: Database): AxisTokenStore {
  return {
    token() {
      const v = readSetting(db, "axis-token");
      return typeof v === "string" && v !== "" ? v : undefined;
    },
    saveToken(token) {
      writeSetting(db, "axis-token", token, "axis");
    },
    refreshedAt() {
      const v = readSetting(db, "axis-token-refresh-at");
      return typeof v === "number" ? v : undefined;
    },
    markRefresh(at) {
      writeSetting(db, "axis-token-refresh-at", at, "axis");
    },
  };
}

/** 環境変数のものと覚えたもののうち、有効期限の遅いほう (読めなければ環境変数のもの) */
export function pickToken(env: string, saved: string | undefined): string {
  if (!saved || saved === env) return env;
  const a = tokenExpiry(env);
  const b = tokenExpiry(saved);
  return b !== undefined && (a === undefined || b > a) ? saved : env;
}

export type AxisConnect = (
  url: string,
  headers: Record<string, string>,
) => SocketLike;

export interface AxisOptions {
  fetch?: typeof fetch;
  connect?: AxisConnect;
  log?: (m: string) => void;
  sleep?: (ms: number, signal: AbortSignal) => Promise<void>;
  now?: () => number;
  backoff?: Backoff;
  heartbeatMs?: number;
  maxFailedConnects?: number;
  onStatus?: SourceContext["onStatus"];
}

/** 接続先の一覧の答え。`rejected` はトークンか契約の問題 (取り直しても同じなので長く待つ) */
type Servers =
  { ok: true; url: string } | { ok: false; rejected: boolean; why: string };

/** `wss://…` を、つなぐ URL (`/socket`) に。wss でなければ undefined */
export function socketUrl(server: unknown): string | undefined {
  if (typeof server !== "string") return undefined;
  try {
    const u = new URL(server);
    if (u.protocol !== "wss:") return undefined;
    if (u.pathname === "" || u.pathname === "/") u.pathname = "/socket";
    return u.toString();
  } catch {
    return undefined;
  }
}

export function axisSource(
  ctx: SourceContext,
  envToken: string | undefined = axisToken(),
  store?: AxisTokenStore,
  o: AxisOptions = {},
): Source | undefined {
  if (!envToken) return undefined;
  const status = new StatusTracker("axis", o.onStatus ?? ctx.onStatus, {
    kind: "websocket",
  });
  const doFetch = o.fetch ?? fetch;
  const log = o.log ?? ((m: string) => console.log(m));
  const wait = o.sleep ?? sleep;
  const now = o.now ?? Date.now;
  const heartbeatMs = o.heartbeatMs ?? HEARTBEAT_MS;
  const maxFailed = o.maxFailedConnects ?? MAX_FAILED_CONNECTS;
  const connect: AxisConnect =
    o.connect ?? ((url, headers) => new BunWebSocket(url, { headers }));
  let token = pickToken(envToken, store?.token());
  const auth = () => ({
    authorization: `Bearer ${token}`,
    "user-agent": USER_AGENT,
  });
  const timed = (signal: AbortSignal) =>
    AbortSignal.any([signal, AbortSignal.timeout(HTTP_TIMEOUT_MS)]);

  async function servers(signal: AbortSignal): Promise<Servers> {
    try {
      const res = await doFetch(AXIS_SERVER_LIST, {
        headers: auth(),
        signal: timed(signal),
      });
      if (res.status === 401 || res.status === 403)
        return {
          ok: false,
          rejected: true,
          why: "トークンが受け付けられません (期限切れか、取り消されています)",
        };
      if (res.status === 402)
        return { ok: false, rejected: true, why: "AXIS の契約が切れています" };
      if (!res.ok)
        return {
          ok: false,
          rejected: false,
          why: `接続先の一覧を取れません (HTTP ${res.status})`,
        };
      const body = (await res.json()) as { servers?: unknown };
      const list = Array.isArray(body.servers) ? body.servers : [];
      const url = list.map(socketUrl).find((u) => u !== undefined);
      return url
        ? { ok: true, url }
        : { ok: false, rejected: false, why: "接続先の一覧が空です" };
    } catch (e) {
      return {
        ok: false,
        rejected: false,
        why: `接続先の一覧を取れません (${e instanceof Error ? e.message : "読めない答え"})`,
      };
    }
  }

  /** 有効期限まで 7 日を切っていて、前に Token Refresh API を呼んでから 1 日たっていれば、トークンを替える */
  async function refresh(signal: AbortSignal): Promise<void> {
    const t = now();
    if (!refreshDue(token, t)) return;
    const last = store?.refreshedAt();
    if (last !== undefined && t - last < DAY_MS) return;
    try {
      store?.markRefresh(t);
      const res = await doFetch(AXIS_TOKEN_REFRESH, {
        headers: auth(),
        signal: timed(signal),
      });
      if (res.status === 402) {
        log("[axis] AXIS の契約が切れているので、トークンを替えられません");
        status.set(status.get().state, "AXIS の契約が切れています");
        return;
      }
      if (!res.ok) {
        log(`[axis] トークンを替えられませんでした (HTTP ${res.status})`);
        return;
      }
      const body = (await res.json()) as { token?: unknown };
      const next = typeof body.token === "string" ? body.token.trim() : "";
      if (next === "" || next === token) {
        log("[axis] トークンはまだ替わりません");
        return;
      }
      token = next;
      store?.saveToken(next);
      // 新しいトークンは次につなぐときから使う (いまの接続はそのまま)
      log("[axis] トークンを翌月末までのものに替えました");
    } catch (e) {
      if (signal.aborted) return;
      log(
        `[axis] トークンを替えられませんでした (${e instanceof Error ? e.message : "読めない答え"})`,
      );
    }
  }

  /**
   * 気象庁の電文 (`jmx-*`) を、気象庁のフィードと同じ源と鍵で入れる (先に着いたほうだけが入る。axis-jmx.ts)。
   * 原文は AXIS の JSON のまま残す。AXIS の源にも同じ鍵で、受けた時刻だけの行を残す (気象庁のフィードとどちらが先に
   * 着いたかを比べるため。docs/design.md の 2.1)。読めなければ気象庁の源には入れず (気象庁のフィードが取得できるように)、
   * AXIS の源の行に訳と原文を残す
   */
  function jmx(j: JmxMessage, text: string): void {
    if (j.type === "skip") {
      if (!j.quiet) log(`[axis] ${j.why}`);
      return;
    }
    // AXIS で前に受けた電文 (同じものが 2 回来た)
    if (ctx.seen("axis", j.key)) return;
    const mark = { source: "axis" as const, key: j.key, code: j.code };
    // 気象庁のフィードが先に入れた電文。受けた時刻だけを残す
    if (ctx.seen(j.source, j.key)) {
      ctx.emit({ ...mark, items: [] });
      return;
    }
    let items: Normalized[];
    try {
      items =
        j.source === "jma"
          ? parseJmaXml(j.xml, j.code)
          : parseWeatherXml(j.xml, j.code, j.key);
    } catch (e) {
      const why = `${j.code} を読めませんでした: ${e instanceof Error ? e.message : String(e)}`;
      log(`[axis] ${why}`);
      ctx.emit({ ...mark, body: text, items: [], error: why });
      return;
    }
    status.seen(true);
    ctx.emit({ ...mark, items: [] });
    ctx.emit({ source: j.source, key: j.key, code: j.code, body: text, items });
  }

  /**
   * 1 つの接続先に張り続ける。60 秒続かなかった接続 (`hello` の前でも後でも) が MAX_FAILED_CONNECTS 回続けば戻る
   * (接続先の一覧を取り直す。接続先が止まった・一覧から外れた・トークンが受け付けられなくなったときに、同じ所へ張り直し続けないため)
   */
  async function connectTo(url: string, signal: AbortSignal): Promise<void> {
    const inner = new AbortController();
    const stop = () => inner.abort();
    signal.addEventListener("abort", stop, { once: true });
    let heartbeat: ReturnType<typeof setInterval> | undefined;
    /** `hello` を受けたか (受けるまで JSON を読まない) */
    let ready = false;
    /** 60 秒続かなかった接続の数 (続いた接続で 0 に戻す。runSocket が張り直しの間隔を戻す長さと同じ `STABLE_MS`) */
    let failed = 0;
    let openedAt = 0;
    await runSocket({
      url,
      signal: inner.signal,
      status,
      connect: (u) => {
        if (++failed > maxFailed) {
          // 止めてから例外にすると、runSocket は張り直さずに戻る
          inner.abort();
          throw new Error(
            `${maxFailed} 回続けて接続が続かないので、接続先の一覧を取り直します`,
          );
        }
        return connect(u, auth());
      },
      backoff: o.backoff ?? new Backoff(5_000, 10 * 60_000),
      idleMs: null,
      stableMs: STABLE_MS,
      // 止めずに戻るのは接続先の一覧を取り直すとき。そのまま「再接続中」に見せる
      keepStateOnStop: true,
      sleep: o.sleep,
      log,
      onOpen(ws) {
        ready = false;
        openedAt = Date.now();
        clearInterval(heartbeat);
        heartbeat = setInterval(() => {
          try {
            ws.send(AXIS_HEARTBEAT);
          } catch {
            // 閉じかけの接続。close を受けたら張り直す
          }
        }, heartbeatMs);
      },
      onClose() {
        if (Date.now() - openedAt >= STABLE_MS) failed = 0;
        clearInterval(heartbeat);
        heartbeat = undefined;
        ready = false;
      },
      onMessage(text, ws) {
        status.seen(false);
        const m = parseAxis(text);
        if (m.type === "hello") {
          ready = true;
          status.recovered();
          return;
        }
        if (m.type === "error") {
          // 同時接続の上限 (ほかのソフトが同じアカウントでつないでいる) など。切って、間隔を空けて張り直す。
          // 訳は張り直す間も残る (runSocket は訳を消さず、消すのは次の hello)
          log(`[axis] サーバーから: ${m.text}`);
          status.set("retrying", m.text);
          ws.close();
          return;
        }
        if (!ready || m.type === "heartbeat" || m.type === "other") return;
        if (m.type === "jmx") {
          jmx(m.message, text);
          return;
        }
        if (m.type === "unknown") {
          log(`[axis] ${m.why}`);
          const key = `unknown-${Bun.hash(text).toString(36)}`;
          if (ctx.seen("axis", key)) return;
          ctx.emit({
            source: "axis",
            key,
            code: "eew",
            body: text,
            items: [],
            error: m.why,
          });
          return;
        }
        if (ctx.seen("axis", m.key)) return;
        status.seen(true);
        ctx.emit({
          source: "axis",
          key: m.key,
          code: "eew",
          body: text,
          items: [{ type: "eew", report: m.report }],
        });
      },
    });
    clearInterval(heartbeat);
    signal.removeEventListener("abort", stop);
  }

  return {
    id: "axis",
    status: () => status.get(),
    async run(signal) {
      // トークンを替える時期かは、手元の時計で 6 時間ごとに確かめる (API を呼ぶのは時期が来て、1 日に 1 回まで)。
      // DB に書けないなどの失敗でも、受信は止めない
      const refreshing = (async () => {
        while (!signal.aborted) {
          try {
            await refresh(signal);
          } catch (e) {
            log(
              `[axis] トークンを替えるのに失敗しました (${e instanceof Error ? e.message : "不明"})`,
            );
          }
          await wait(REFRESH_CHECK_MS, signal);
        }
      })();
      const listBackoff = new Backoff(60_000, 60 * 60_000);
      while (!signal.aborted) {
        // 接続先を決める。取れなければ 1 分から倍々 (上限 1 時間)。トークンや契約の問題なら 6 時間待つ
        const s = await servers(signal);
        if (signal.aborted) break;
        if (!s.ok) {
          log(`[axis] ${s.why}`);
          status.set("retrying", s.why);
          await wait(
            s.rejected
              ? REJECTED_WAIT_MS
              : Math.max(60_000, listBackoff.next()),
            signal,
          );
          continue;
        }
        listBackoff.reset();
        await connectTo(s.url, signal);
      }
      status.set("stopped");
      await refreshing;
    },
  };
}
