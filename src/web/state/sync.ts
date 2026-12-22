/**
 * ログインした人の端末どうしで、設定 (住んでいる地域・知らせる範囲・一覧に出す種類) をそろえる。決めごとは `#lib/sync.ts`、
 * サーバーは src/Sonae/UserSettings.cs。サーバーの設定は SSE の `event: settings` で届き (つないだときと替わったとき)、
 * `/api/settings` に書く。信頼するネットワークの人には届かないので、何もしない。
 *
 * 設定そのものは今までどおり端末 (localStorage) に覚え、画面はそれだけを見る。つながらない間に替えたものは、
 * 替えた時刻を控えておき、つながったときに送る。比べるときは localStorage を読む (別のタブで替えたものも同じに見えるように)
 */
import { parseAlertPrefs } from "#lib/alert.ts";
import { readPref, removePref, writePref } from "#lib/prefs.ts";
import {
  changedParts,
  decide,
  type Memory,
  type Part,
  PARTS,
  partOf,
  readMemory,
  readServer,
  type ServerShared,
  type Shared,
} from "#lib/sync.ts";
import { type Kind, readOnly } from "#lib/view.ts";
import { normalizePrefs, type PushPrefs } from "#lib/push.ts";

import { only } from "../page/client.ts";
import { batch, fields } from "../signal.ts";
import { alerter } from "./alerter.ts";

const KEY = "sync";
/** 送れなかったときに、つながったままでもやり直すまで */
const RETRY_MS = 30_000;
/** 購読を移したことを出しておく長さ */
const NOTE_MS = 15_000;

/** このブラウザの Web Push の購読。無ければ undefined */
async function browserSub(): Promise<PushSubscription | undefined> {
  if (!("serviceWorker" in navigator)) return undefined;
  const reg = await navigator.serviceWorker.getRegistration();
  return (await reg?.pushManager?.getSubscription()) ?? undefined;
}

/** このブラウザの Web Push の購読と、サーバーに登録した条件 (自分のものなら)。無ければ null。読めなければ投げる */
async function registered(): Promise<{
  endpoint: string;
  prefs?: PushPrefs;
} | null> {
  const sub = await browserSub();
  if (!sub) return null;
  const res = await fetch("/api/push");
  if (!res.ok) throw new Error(String(res.status));
  const { subscriptions } = (await res.json()) as {
    subscriptions?: { endpoint: string; prefs: PushPrefs }[];
  };
  const mine = subscriptions?.find((s) => s.endpoint === sub.endpoint);
  return { endpoint: sub.endpoint, ...(mine ? { prefs: mine.prefs } : {}) };
}

/** 端末の設定 (localStorage) */
const local = (): Shared => ({
  prefs: parseAlertPrefs(readPref("alert.prefs")),
  only: readOnly(readPref("list.only")),
});

/** 端末の設定を `next` にする。同じ項目は触らない (画面を読み直させない) */
function applyLocal(next: Shared): void {
  batch(() => {
    // 画面の値と localStorage のどちらかが違えば書く (別のタブが替えて閉じた値を残さない)
    const parts = [
      ...changedParts({ prefs: alerter.prefs, only: only.peek() }, next),
      ...changedParts(local(), next),
    ];
    if (parts.some((p) => p !== "only")) alerter.setPrefs(next.prefs);
    if (parts.includes("only")) writeOnly(next.only);
  });
}

function writeOnly(k: Kind | null): void {
  only.value = k;
  if (k) writePref("list.only", k);
  else removePref("list.only");
}

/** 全部の項目を同じ時刻に替えた */
const atOnce = (now: number): Partial<Record<Part, number>> =>
  Object.fromEntries(PARTS.map((p) => [p, now]));

const read = () => readMemory(readPref(KEY));

/** 覚える。覚えられない (サイトのデータを止めた) なら false (そろえない。替えたものを控えられないため) */
function remember(m: Memory): boolean {
  const text = JSON.stringify(m);
  writePref(KEY, text);
  return readPref(KEY) === text;
}

export class Sync {
  /**
   * `none`: そろえない (まだつながっていない・ログインした人でない・どちらも未設定)、`synced`: そろえている、
   * `ask`: どちらの設定を使うか、人に選んでもらう、`off`: サーバーの設定を消したので、この端末だけ
   */
  declare state: "none" | "synced" | "ask" | "off";
  /** サーバーの設定 (`ask` で並べて見せる) */
  declare server: ServerShared | null;
  /** 購読をログインした人に移したときの 1 行 (`page/index.ts` が一覧と dock に出す)。無ければ空 */
  declare note: string;

  /** 購読を移すかを確かめた人 (開いてから 1 度だけ) */
  private adopted: string | undefined;
  private who: string | undefined;
  /** 初めてそろえる前に、購読の条件を見た人 (1 度だけ。この後は端末の設定が正しい) */
  private checked: string | undefined;
  private retry: ReturnType<typeof setTimeout> | undefined;
  /** 送る仕事を 1 つずつ順に */
  private chain: Promise<unknown> = Promise.resolve();

  constructor() {
    // つながる前も、前にそろえていればその続き (替えたものは控えておき、つながったら送る)
    const m = read();
    fields(this, {
      state: !m ? "none" : "off" in m ? "off" : "synced",
      server: null,
      note: "",
    });
  }

  /** SSE の `event: settings` */
  receive(message: unknown): void {
    const m = message as { who?: unknown; settings?: unknown };
    if (typeof m?.who !== "string") return;
    // 選んでいる途中でサーバーの設定が消えたら、この端末の設定で作り直さない
    const gone =
      this.state === "ask" && this.who === m.who && m.settings === null;
    this.who = m.who;
    this.server = readServer(m.settings);
    if (gone) remember({ who: m.who, off: true });
    void this.settle();
  }

  /** いまの端末・サーバー・覚えた様子から決めて動く */
  private async settle(): Promise<void> {
    const who = this.who;
    if (who === undefined) return;
    if (read()?.who !== who && this.checked !== who) {
      // 初めてそろえる。Web Push に登録してあれば、そのブラウザの条件は購読のほう (「通知」の窓が見せているもの)
      const before = local();
      try {
        const mine = await registered();
        if (this.who !== who) return;
        // 読んでいる間に人が替えていたら、替えたほうを使う
        if (mine?.prefs && changedParts(before, local()).length === 0)
          applyLocal({ ...before, prefs: normalizePrefs(mine.prefs) });
        this.checked = who;
      } catch {
        this.later();
        return;
      }
    }
    const d = decide(local(), this.server, read(), who, Date.now());
    if (d.kind === "off") {
      remember({ who, off: true });
      this.state = "off";
    } else if (d.kind === "idle") this.state = "none";
    else if (d.kind === "ask") this.state = "ask";
    else if (d.kind === "create") void this.create(who);
    else {
      if (!remember(d.memory)) return;
      applyLocal(d.settings);
      this.state = "synced";
      if (d.memory.attach || Object.keys(d.memory.at).length > 0)
        void this.push();
    }
    // 選んでもらう間と作る前は移さない (前の条件で届き続ける)。どちらも、済めばまたここに来る
    if (d.kind !== "ask" && d.kind !== "create") void this.adopt(who);
  }

  /** ログインせずに登録したこのブラウザの購読を、ログインした人に移す (サーバーの UserSettings.Adopt) */
  private adopt(who: string): Promise<void> {
    return this.enqueue(async () => {
      if (this.adopted === who || this.who !== who || this.state === "ask")
        return;
      try {
        const sub = await browserSub();
        if (sub) {
          const res = await fetch("/api/settings/push", {
            method: "PUT",
            headers: {
              "content-type": "application/json",
              accept: "application/json",
            },
            body: JSON.stringify({ who, subscription: sub.toJSON() }),
          });
          if (res.status >= 500) throw new Error(String(res.status));
          if (res.ok && ((await res.json()) as { moved?: unknown }).moved) {
            this.note = "この端末の通知を、あなたの設定に合わせました";
            setTimeout(() => (this.note = ""), NOTE_MS);
          }
        }
        this.adopted = who;
      } catch {
        this.later();
      }
    });
  }

  private later(): void {
    clearTimeout(this.retry);
    this.retry = setTimeout(() => void this.settle(), RETRY_MS);
  }

  /** `/api/settings` に書き、サーバーの設定を返す。人が替わった・受け付けないときは undefined。つながらなければ投げる */
  private async call(
    method: "PUT" | "DELETE",
    body: object,
  ): Promise<{ settings: ServerShared | null } | undefined> {
    const res = await fetch("/api/settings", {
      method,
      headers: {
        "content-type": "application/json",
        accept: "application/json",
      },
      body: JSON.stringify(body),
    });
    if (res.status >= 500) throw new Error(String(res.status));
    if (!res.ok) return undefined;
    const { settings } = (await res.json()) as { settings: unknown };
    return { settings: readServer(settings) };
  }

  /** 替えた項目の本文。時刻は「どれだけ前か」で送る (端末の時計のずれを持ち込まない) */
  private body(who: string, s: Shared, at: Partial<Record<Part, number>>) {
    const now = Date.now();
    const parts = PARTS.filter((p) => at[p] !== undefined);
    return {
      who,
      changes: Object.fromEntries(parts.map((p) => [p, partOf(s, p)])),
      age: Object.fromEntries(
        parts.map((p) => [p, Math.max(0, now - (at[p] ?? now))]),
      ),
    };
  }

  private enqueue<T>(job: () => Promise<T>): Promise<T> {
    const run = this.chain.then(job);
    this.chain = run.catch(() => undefined);
    return run;
  }

  /** サーバーに無いので、端末の設定で作る。ほかの端末が先に作っていたら、比べ直す */
  private create(who: string): Promise<void> {
    return this.enqueue(async () => {
      if (this.server || read()?.who === who || this.who !== who) return;
      const sent = local();
      const now = Date.now();
      try {
        const endpoint = (await registered())?.endpoint;
        const r = await this.call("PUT", {
          ...this.body(who, sent, atOnce(now)),
          create: true,
          endpoint,
        });
        if (!r) return;
        this.server = r.settings;
        if (r.settings && changedParts(r.settings, sent).length === 0) {
          // 送っている間に替えたものは、これから送る
          const at = Object.fromEntries(
            changedParts(local(), sent).map((p) => [p, Date.now()]),
          );
          remember({ who, base: sent, at });
        }
        void this.settle();
      } catch {
        this.later();
      }
    });
  }

  /**
   * まだ送れていない項目を送る。送れたら true。送ると、このブラウザの Web Push の購読も
   * そろえた設定になる (`endpoint`)
   */
  private push(): Promise<boolean> {
    return this.enqueue(async () => {
      const m = read();
      if (!m || "off" in m) return false;
      if (Object.keys(m.at).length === 0 && !m.attach) return true;
      // 人の印はつないだ後のもの。まだつながっていなければ、つながったときに送る
      if (this.who !== m.who) return false;
      try {
        const endpoint = (await registered())?.endpoint;
        const r = await this.call("PUT", {
          ...this.body(m.who, local(), m.at),
          endpoint,
        });
        if (!r) return false;
        // 答えより新しいものが SSE で先に届いていれば、そちらを使う
        if (!r.settings || !this.server || r.settings.rev >= this.server.rev)
          this.server = r.settings;
        const cur = read();
        if (cur && "at" in cur && cur.who === m.who) {
          // 送っている間にまた替えた項目は残す
          const at = Object.fromEntries(
            Object.entries(cur.at).filter(([p, t]) => m.at[p as Part] !== t),
          );
          const { attach: _, ...rest } = cur;
          // サーバーの答えを当てるまでの間、端末の値は「替えたもの」に見えてしまうので、送った値を控えに写す
          remember({ ...rest, base: local(), at });
        }
        await this.settle();
        return true;
      } catch {
        this.later();
        return false;
      }
    });
  }

  /**
   * 端末の設定を人が替えた (端末にはもう覚えてある)。そろえていれば控えて送り、結果の文を返す。
   * そろえていなければ null (呼ぶ側が今までどおりに送る)
   */
  edited(before: Shared, after: Shared): Promise<string> | null {
    const parts = changedParts(before, after);
    const m = read();
    if (!m || "off" in m || (this.who !== undefined && this.who !== m.who)) {
      // 初めて決めた・選んでもらっている間に同じにした
      if (this.state === "none" || this.state === "ask") void this.settle();
      return null;
    }
    if (parts.length > 0) {
      const now = Date.now();
      remember({
        ...m,
        at: { ...m.at, ...Object.fromEntries(parts.map((p) => [p, now])) },
      });
    }
    return this.push().then((ok) =>
      ok
        ? "保存しました"
        : "この端末に保存しました。つながったら、ほかの端末にもそろえます",
    );
  }

  /** 一覧に出す種類を替えた */
  setOnly(k: Kind | null): void {
    const before = local();
    writeOnly(k);
    void this.edited(before, { ...before, only: k });
  }

  /** このブラウザを Web Push に登録した。購読の条件を、そろえた設定に合わせる */
  attach(): void {
    const m = read();
    if (this.state !== "synced" || !m || "off" in m) return;
    remember({ ...m, attach: true });
    void this.push();
  }

  /** どちらの設定を使うかを選んだ。`here` ならこの端末の設定をほかの端末にも使う */
  choose(which: "here" | "others"): void {
    const { who, server } = this;
    if (this.state !== "ask" || who === undefined || !server) return;
    const now = Date.now();
    const base: Shared = { prefs: server.prefs, only: server.only };
    const at = which === "here" ? atOnce(now) : {};
    if (which === "others") applyLocal(base);
    remember({ who, base, at, attach: true });
    void this.settle();
  }

  /** サーバーに覚えた設定を消す。端末の設定はそのまま。結果の文を返す */
  async forget(): Promise<string> {
    const who = this.who;
    if (who === undefined) return "つながっていないので、消せませんでした";
    try {
      const ok = await this.enqueue(() => this.call("DELETE", { who }));
      if (!ok) return "消せませんでした";
    } catch {
      return "つながっていないので、消せませんでした";
    }
    remember({ who, off: true });
    this.server = null;
    this.state = "off";
    return "消しました。端末の設定と、Web Push・Webhook の条件は残ります";
  }

  /** もう一度そろえ始める */
  resume(): void {
    removePref(KEY);
    this.state = "none";
    void this.settle();
  }
}

export const sync = new Sync();
