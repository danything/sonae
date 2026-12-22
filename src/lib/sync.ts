/**
 * ログインした人の端末どうしで設定をそろえるときの決めごと (docs/design.md の 2.4 の「端末どうしでそろえる」)。
 * 端末・サーバー・前にそろえたときの 3 つを比べて、どうするかを決めるだけ (読み書きは `src/web/state/sync.ts`)。
 *
 * - そろえるのは、住んでいる地域 (`home`)・ほかの地域 (`places`)・知らせる範囲と震度 (`scopes`)・一覧に出す種類 (`only`)
 * - 初めてそろえるときに端末とサーバーが違えば、人に選んでもらう (`ask`)。同じか、片方が未設定なら聞かない
 * - そろえた後は、項目ごとに後から替えたほうが勝つ (時刻はサーバーが比べる)
 */

import { intensityLabel } from "./model.ts";
import { SCOPE_LABEL, SCOPE_OPTION } from "./notify.ts";
import {
  DEFAULT_PREFS,
  type Home,
  normalizePrefs,
  placeName,
  type PushPrefs,
  quakeMinOf,
  SCOPE_KINDS,
} from "./push.ts";
import { type Kind, readOnly } from "./view.ts";

/** そろえる設定。`only` の null は「すべて」 */
export interface Shared {
  prefs: PushPrefs;
  only: Kind | null;
}

/** サーバーにある設定 (`rev` は替わるたびに増える) */
export interface ServerShared extends Shared {
  rev: number;
}

export const PARTS = ["home", "places", "scopes", "only"] as const;
export type Part = (typeof PARTS)[number];

/**
 * 端末に覚える、そろえている様子 (localStorage の `sonae.sync`)。`who` は人の印 (別の人がログインしたら初めからにする)。
 * `base` は最後にサーバーとそろえた設定、`at` はまだ送れていない項目と替えた時刻 (端末の時計)、
 * `attach` は Web Push の購読をまだそろえた設定に合わせていない印。`off` はそろえるのをやめた (サーバーの設定を消した)
 */
export type Memory =
  | {
      who: string;
      base: Shared;
      at: Partial<Record<Part, number>>;
      attach?: true;
    }
  | { who: string; off: true };

const readShared = (v: unknown): Shared => {
  const o = (typeof v === "object" && v !== null ? v : {}) as {
    prefs?: unknown;
    only?: unknown;
  };
  return {
    prefs: normalizePrefs(o.prefs),
    only: readOnly(typeof o.only === "string" ? o.only : null),
  };
};

/** サーバーの設定を読む。無ければ null */
export function readServer(v: unknown): ServerShared | null {
  if (typeof v !== "object" || v === null) return null;
  const rev = (v as { rev?: unknown }).rev;
  return { ...readShared(v), rev: typeof rev === "number" ? rev : 0 };
}

/** 覚えた様子を読む。読めなければ null (初めてと同じ) */
export function readMemory(raw: string | null): Memory | null {
  let o: Record<string, unknown>;
  try {
    const v: unknown = raw ? JSON.parse(raw) : null;
    if (typeof v !== "object" || v === null) return null;
    o = v as Record<string, unknown>;
  } catch {
    return null;
  }
  if (typeof o.who !== "string") return null;
  if (o.off === true) return { who: o.who, off: true };
  if (typeof o.base !== "object" || o.base === null) return null;
  const times = (
    typeof o.at === "object" && o.at !== null ? o.at : {}
  ) as Record<string, unknown>;
  const at: Partial<Record<Part, number>> = {};
  for (const p of PARTS) {
    const t = times[p];
    if (typeof t === "number") at[p] = t;
  }
  return {
    who: o.who,
    base: readShared(o.base),
    at,
    ...(o.attach === true ? { attach: true } : {}),
  };
}

/** 項目の値 (送る形) */
export function partOf(s: Shared, p: Part): unknown {
  const { home, places = [], ...scopes } = s.prefs;
  return { home, places, scopes, only: s.only }[p];
}

/** 違う項目 */
export const changedParts = (a: Shared, b: Shared): Part[] =>
  PARTS.filter(
    (p) => JSON.stringify(partOf(a, p)) !== JSON.stringify(partOf(b, p)),
  );

/** `from` の項目 `parts` だけを `to` に写す */
export function withParts(to: Shared, from: Shared, parts: Part[]): Shared {
  const has = (p: Part) => parts.includes(p);
  const { places: _, ...scopes } = (has("scopes") ? from : to).prefs;
  const { places } = (has("places") ? from : to).prefs;
  return {
    // 住んでいる地域と重なったほかの地域は、ここで外れる
    prefs: normalizePrefs({
      ...scopes,
      home: (has("home") ? from : to).prefs.home,
      places,
    }),
    only: (has("only") ? from : to).only,
  };
}

const unset = (p: PushPrefs) =>
  JSON.stringify(normalizePrefs(p)) ===
  JSON.stringify(normalizePrefs(DEFAULT_PREFS));

/** 初めてそろえるときに、人に選んでもらうほど違うか。住んでいる地域は市町村のコードで比べる (引いた区域の違いは数えない) */
function clash(local: Shared, server: Shared): boolean {
  const { places: a = [], ...mine } = local.prefs;
  const { places: b = [] } = server.prefs;
  const prefs =
    !unset(mine) &&
    (local.prefs.home?.code !== server.prefs.home?.code ||
      changedParts(local, server).includes("scopes"));
  const places =
    a.length > 0 && b.length > 0 && placesText(a) !== placesText(b);
  const only =
    local.only !== null && server.only !== null && local.only !== server.only;
  return prefs || places || only;
}

const placesText = (ps: Home[]) => ps.map(placeName).join("、");

export type Decision =
  /** そろえない (消した・消された) */
  | { kind: "off" }
  /** どちらも未設定。何か決めたら作る */
  | { kind: "idle" }
  /** サーバーに無いので、端末の設定で作る */
  | { kind: "create" }
  /** 初めてそろえるのに違う。人に選んでもらう */
  | { kind: "ask" }
  /** そろえる。端末を `settings` にし、`memory` を覚える (`at` にある項目はこれから送る) */
  | {
      kind: "synced";
      settings: Shared;
      memory: Exclude<Memory, { off: true }>;
    };

/** 端末 (`local`) とサーバー (`server`) と覚えた様子 (`memory`) から決める */
export function decide(
  local: Shared,
  server: ServerShared | null,
  memory: Memory | null,
  who: string,
  now: number,
): Decision {
  let m = memory?.who === who ? memory : null;
  // そろえていたのにサーバーに無いのは、消したから (ほかの端末で消したときも)。勝手に作り直さない
  if (m && ("off" in m || !server)) return { kind: "off" };
  // 替えた時刻が無いのに前にそろえた設定と違うのは、そろえることを知らない前の版で替えたもの。初めてと同じに扱う
  if (m && "base" in m) {
    const { at, base } = m;
    if (changedParts(local, base).some((p) => at[p] === undefined)) m = null;
  }
  if (!server)
    return {
      kind: unset(local.prefs) && local.only === null ? "idle" : "create",
    };
  const base: Shared = { prefs: server.prefs, only: server.only };
  if (m && "base" in m) {
    const pending = PARTS.filter((p) => p in m.at);
    return {
      kind: "synced",
      settings: withParts(base, local, pending),
      memory: { ...m, base },
    };
  }
  if (clash(local, server)) return { kind: "ask" };
  // ほかの地域と一覧の種類は、端末だけが選んでいれば、それを使う
  const mine: Part[] = [];
  if (local.prefs.places && !server.prefs.places) mine.push("places");
  if (local.only && server.only === null) mine.push("only");
  return {
    kind: "synced",
    settings: withParts(base, local, mine),
    memory: {
      who,
      base,
      at: Object.fromEntries(mine.map((p) => [p, now])),
      attach: true,
    },
  };
}

/** 一覧のチップの名前 (サーバーの Format.KindLabel と同じ) */
const KIND_LABEL: Record<Kind, string> = {
  quake: "地震",
  tsunami: "津波",
  eew: "緊急地震速報",
  volcano: "火山",
  weather: "気象",
  foreign: "海外",
  info: "お知らせ",
};

/** 選んでもらうときに並べる、違う項目 (名前・この端末・ほかの端末) */
export function differences(
  local: Shared,
  server: Shared,
): [name: string, here: string, others: string][] {
  const home = (s: Shared) => s.prefs.home?.name ?? "選んでいない";
  const places = (s: Shared) => placesText(s.prefs.places ?? []) || "無し";
  const only = (s: Shared) => (s.only ? KIND_LABEL[s.only] : "すべて");
  const quake = (s: Shared) =>
    s.prefs.quake === "off"
      ? SCOPE_OPTION.off
      : `${SCOPE_OPTION[s.prefs.quake]} (震度${intensityLabel(quakeMinOf(s.prefs))}以上)`;
  const rows: [string, string, string][] = [
    ["住んでいる地域", home(local), home(server)],
    ["ほかの地域", places(local), places(server)],
    ...SCOPE_KINDS.map((k): [string, string, string] =>
      k === "quake"
        ? [SCOPE_LABEL[k], quake(local), quake(server)]
        : [
            SCOPE_LABEL[k],
            SCOPE_OPTION[local.prefs[k]],
            SCOPE_OPTION[server.prefs[k]],
          ],
    ),
    ["一覧に出す種類", only(local), only(server)],
  ];
  return rows.filter(([, a, b]) => a !== b);
}
