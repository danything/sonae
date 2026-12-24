/**
 * 通知の条件を覚えて送る処理と、住んでいる地域を探す処理 (画面だけで使う)。
 * 「通知」の窓 (`settings/push.ts`) と、地図の右クリック・長押しのメニュー (`map/context-menu.ts`) が同じものを使う。
 *
 * - 条件はすぐ端末に覚え (`alerter.setPrefs`)、このブラウザが Web Push に登録してあればサーバーにも送る。
 *   続けて変えたときに前の送信と追い越さないよう、送るのは 1 つずつ順に (`queuePrefs`)
 * - 住んでいる地域は、緯度・経度が入る市町村等を端末の中で探す (`#lib/home.ts` の `cityAt`・`homeOf`)。
 *   **緯度・経度はサーバーに送らず、覚えもしない**。送るのは市町村等のコードと、そこから引いた地域だけ
 * - 地図の現在地が入る市町村等も同じ方法で探し、開いているときの範囲の「現在地」に使う (`trackHere`)。
 *   これはサーバーに送らず、端末にも覚えない
 */

import { untrack } from "../signal.ts";

import { isPublic } from "../public.ts";
import { alerter } from "./alerter.ts";
import {
  type AreaFeature,
  type Cities,
  cityAt,
  createHereFinder,
  homeOf,
  planHomeSave,
} from "#lib/home.ts";
import { live } from "./live.ts";
import { createQueue } from "#lib/prefs-queue.ts";
import {
  renewFailedText,
  renewIfKeyChanged,
  sameKey,
} from "#lib/push-renew.ts";
import {
  endpointBlock,
  permissionDeniedText,
  type PushBlock,
  pushBlockOf,
  pushBlockText,
  type PushFeatures,
  QUIET_DENY_MS,
  registerFailedText,
} from "#lib/push-support.ts";
import { failureText } from "#lib/failure.ts";
import { jstDate } from "#lib/format.ts";
import { readPref, writePref } from "#lib/prefs.ts";
import {
  type Away,
  awayUntil,
  base64UrlToBytes,
  type Home,
  normalizePrefs,
  type PushPrefs,
} from "#lib/push.ts";
import { syncWebhookPrefs } from "#lib/webhook-client.ts";
import { sync } from "./sync.ts";

interface Registered {
  endpoint: string;
  label: string;
  prefs: PushPrefs;
  createdAt: number;
}

export type PushInfo =
  | { enabled: false }
  | { enabled: true; publicKey: string; subscriptions: Registered[] };

/** このブラウザにある、Web Push に要る機能 */
const pushFeatures = (): PushFeatures => ({
  serviceWorker: "serviceWorker" in navigator,
  pushManager: "PushManager" in window,
  notification: "Notification" in window,
  standalone:
    "standalone" in navigator
      ? (navigator as { standalone?: boolean }).standalone === true
      : undefined,
});

/** ブラウザが Web Push を使えそうか (機能がそろっているか) */
const pushSupported = (): boolean => pushBlockOf(pushFeatures()) === null;

/**
 * 登録してみて分かった、届かない宛先 (Android の Edge など)。このページを開いている間は覚えておき、
 * 窓を開き直しても「このブラウザで受ける」を出さない
 */
let endpointBlocked: PushBlock | null = null;

/** Web Push を使えない訳 (機能が無い・届かない宛先を返した)。使えそうなら null */
export const pushBlock = (): PushBlock | null =>
  pushBlockOf(pushFeatures()) ?? endpointBlocked;

async function readInfo(): Promise<PushInfo> {
  const res = await fetch("/api/push");
  if (!res.ok) throw new Error(String(res.status));
  const info = (await res.json()) as PushInfo;
  if (!isPublic() || !info.enabled) return info;
  // 公開モードのサーバーは、登録を見せない (endpoint を知る人にも)。このブラウザに購読があれば登録済みとみなす
  // (サーバーが失くしていても `keepRegistered` が送り直す)
  const sub = await browserSubscription();
  const mine = sub && {
    endpoint: sub.endpoint,
    label: "",
    prefs: alerter.prefs,
    createdAt: 0,
  };
  return { ...info, subscriptions: mine ? [mine] : [] };
}

/** サーバーに登録する中身。公開モードでは、人が付けた地域の名前とブラウザの名前を送らない */
export function registration(
  sub: Pick<PushSubscription, "toJSON">,
  prefs: PushPrefs,
): { subscription: PushSubscriptionJSON; prefs: PushPrefs; label: string } {
  const open = isPublic();
  return {
    subscription: sub.toJSON(),
    prefs: open
      ? {
          ...prefs,
          places: prefs.places?.map(({ label: _, ...place }) => place),
        }
      : prefs,
    label: open ? "" : navigator.userAgent,
  };
}

const KEPT = "push.kept";

/**
 * 公開モードで、登録したブラウザが開いたときに、1 日 1 回登録を送り直す。サーバーが登録を失くしても、また届くようにする。
 * 地震のときに大勢が同時に送らないよう、1 分の間にばらす
 */
export function keepRegistered(): void {
  if (readPref(KEPT) === jstDate(Date.now())) return;
  setTimeout(() => {
    void (async () => {
      const { info, endpoint } = await readPushState();
      if (!info.enabled || !endpoint) return;
      const sub = await browserSubscription();
      if (!sub) return;
      await queuePrefs(async () => {
        const res = await put(sub, alerter.prefs);
        const away = alerter.away;
        if (res.ok && (!away || (await sendAway(sub.endpoint, away))))
          writePref(KEPT, jstDate(Date.now()));
        // もう届かない宛先。登録済みと見せない
        if (res.status === 400) await sub.unsubscribe();
        return "";
      });
    })().catch(() => undefined);
  }, Math.random() * 60_000);
}

const put = (sub: PushSubscription, prefs: PushPrefs): Promise<Response> =>
  fetch("/api/push", {
    method: "PUT",
    headers: { "content-type": "application/json" },
    body: JSON.stringify(registration(sub, prefs)),
  });

/** 作り直した後に読み直す。読めなければ前に読んだもので返す (作り直した結果と文を呼ぶ側に届ける) */
const readInfoOr = (prev: PushInfo): Promise<PushInfo> =>
  readInfo().catch(() => prev);

/** `readPushState` が返すもの */
export type PushState = {
  info: PushInfo;
  endpoint: string | undefined;
  /** 購読を作り直せなかったときの文 */
  note?: string;
};

/** 読んでいる途中の `readPushState` (窓を開いたときと地図のメニューが重なっても、作り直しを 1 回にする) */
let reading: Promise<PushState> | undefined;

/**
 * サーバーの Web Push の登録と、このブラウザの購読の endpoint (無ければ undefined)。
 * 購読の公開鍵がサーバーの公開鍵と違えば (VAPID の鍵を替えた)、ここで作り直してサーバーに登録し直す
 * (`#lib/push-renew.ts`)。作り直せなかったときは、その文を `note` に返す。
 * 重なって呼ばれたら、読んでいる途中のものを待つ (同じ購読を 2 度作り直さない)
 */
export function readPushState(): Promise<PushState> {
  reading ??= readPushStateOnce().finally(() => (reading = undefined));
  return reading;
}

async function readPushStateOnce(): Promise<PushState> {
  const info = await readInfo();
  if (!info.enabled || !pushSupported()) return { info, endpoint: undefined };
  const pm = (await navigator.serviceWorker.ready).pushManager;
  const sub = await pm.getSubscription();
  // 前に作った購読が届かない宛先なら、覚えて消す (サーバーには登録されていないので、ブラウザにだけ残っている)
  const bad = sub ? endpointBlock(sub.endpoint) : null;
  if (sub && bad) {
    endpointBlocked ??= bad;
    await sub.unsubscribe().catch(() => false);
    return { info, endpoint: undefined };
  }
  if (!sub) return { info, endpoint: undefined };
  const mine = info.subscriptions.find((s) => s.endpoint === sub.endpoint);
  const renewed = await renewIfKeyChanged(
    sub,
    info.publicKey,
    mine?.prefs ?? null,
    { pm, fetch, body: registration },
  );
  switch (renewed.kind) {
    case "same":
      return { info, endpoint: sub.endpoint };
    case "dropped":
      return { info, endpoint: undefined };
    case "blocked":
      endpointBlocked = renewed.block;
      return { info: await readInfoOr(info), endpoint: undefined };
    case "failed":
      return {
        info: renewed.kept ? info : await readInfoOr(info),
        endpoint: renewed.kept ? sub.endpoint : undefined,
        note: renewFailedText(renewed.reason, renewed.kept),
      };
    case "renewed":
      return { info: await readInfoOr(info), endpoint: renewed.endpoint };
  }
}

/** このブラウザの購読を返す。無ければ作り、公開鍵が替わっていれば作り直す (古い鍵の購読には送れない) */
export async function subscribe(key: string): Promise<PushSubscription> {
  const pm = (await navigator.serviceWorker.ready).pushManager;
  const want = base64UrlToBytes(key);
  const cur = await pm.getSubscription();
  if (cur) {
    if (sameKey(cur.options.applicationServerKey, want)) return cur;
    await cur.unsubscribe();
  }
  return pm.subscribe({ userVisibleOnly: true, applicationServerKey: want });
}

/**
 * 条件をサーバーに送り、結果の文を返す (画面には書かない。どこに出すかは呼ぶ側が決める)。
 * 通知の許可が無ければ聞く (「このブラウザで受ける」の操作の中で呼ぶ)
 */
export async function sendPrefs(
  publicKey: string,
  prefs: PushPrefs,
): Promise<string> {
  try {
    const asked = Notification.permission === "default";
    const t0 = performance.now();
    const granted = (await Notification.requestPermission()) === "granted";
    alerter.refreshPermission();
    if (!granted)
      return permissionDeniedText(navigator.userAgent, {
        asked,
        quiet: performance.now() - t0 < QUIET_DENY_MS,
      });
    const had = await browserSubscription();
    const sub = await subscribe(publicKey);
    // 登録できても、届かない宛先を返すブラウザがある (Android の Edge は `permanently-removed.invalid`)。
    // サーバーに送っても断られるだけなので、ここで止めて、何ができないかと代わりの方法を返す
    const block = endpointBlock(sub.endpoint);
    if (block) {
      endpointBlocked = block;
      await sub.unsubscribe().catch(() => false);
      return pushBlockText(block, navigator.userAgent);
    }
    alerter.setPrefs(prefs);
    const res = await put(sub, prefs).catch((err: unknown) => err);
    // 公開モードは、ブラウザに購読があれば登録済みとみなす。初めての登録が通らなかったら、購読も消す
    if (isPublic() && !had && !(res instanceof Response && res.ok))
      await sub.unsubscribe().catch(() => false);
    if (!(res instanceof Response)) throw res;
    if (res.ok) {
      sync.attach();
      // 購読を作り直したときのために、お出かけ先も付け直す
      if (alerter.away) await sendAway(sub.endpoint, alerter.away);
    }
    return res.ok
      ? "保存しました"
      : `保存できませんでした (${res.status}): ${await res.text()}`;
  } catch (err) {
    return registerFailedText(err);
  }
}

/**
 * 人が替えた条件を端末に覚える。端末どうしでそろえていれば、それも送って結果の文を返す
 * (そろえていなければ null。Web Push の購読は呼ぶ側が送る)
 */
export function editPrefs(
  next: PushPrefs,
  a: Pick<typeof alerter, "prefs" | "setPrefs"> = alerter,
): Promise<string> | null {
  const before = a.prefs;
  a.setPrefs(next);
  return sync.edited(
    { prefs: before, only: null },
    { prefs: a.prefs, only: null },
  );
}

/** このブラウザの Web Push の購読。無ければ null (Service Worker が用意できるのは待たない) */
export async function browserSubscription(): Promise<PushSubscription | null> {
  if (!("serviceWorker" in navigator)) return null;
  const reg = await navigator.serviceWorker.getRegistration();
  return (await reg?.pushManager?.getSubscription()) ?? null;
}

/** お出かけ先を、このブラウザの購読に付ける (null は外す)。送れたら true */
async function sendAway(endpoint: string, away: Away | null): Promise<boolean> {
  const res = await fetch("/api/push/away", {
    method: "PUT",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({
      endpoint,
      place: away?.place ?? null,
      until: away?.until,
    }),
  });
  return res.ok;
}

/**
 * お出かけ先を替える (null は消す)。端末に覚え、このブラウザが Web Push に登録してあれば購読にも付ける
 * (市町村と、そこから引いた地域だけを送る。緯度・経度は送らない)。結果の文を返す
 */
export async function setAway(place: Home | null): Promise<string> {
  const away = place ? { place, until: awayUntil(Date.now()) } : null;
  alerter.keepAway(away);
  const done = place
    ? `${place.name}を${awayEnds(away?.until ?? 0)}まで足しました`
    : "お出かけ先を消しました";
  let sent = false;
  let subscribed = false;
  try {
    const sub = await browserSubscription();
    subscribed = sub !== null;
    if (sub) sent = await sendAway(sub.endpoint, away);
  } catch {
    // 下の文で伝える
  }
  if (sent) return done;
  if (!subscribed)
    return place
      ? `${done}。このブラウザは Web Push に登録していないので、開いている間だけ知らせます`
      : done;
  return place
    ? `${done}。サーバーに送れなかったので、開いている間だけ知らせます`
    : `${done}。サーバーからは消せませんでした。次の朝に消えます`;
}

/** お出かけ先が消える時刻 (「12/23 5:00」) */
export const awayEnds = (until: number): string =>
  new Date(until).toLocaleString("ja-JP", {
    timeZone: "Asia/Tokyo",
    month: "numeric",
    day: "numeric",
    hour: "numeric",
    minute: "2-digit",
  });

/** 条件を送る列。「通知」の窓と地図のメニューで 1 本を使う */
const queue = createQueue();

/** 送る仕事を順に並べる。返すのは、それが最後の 1 つだったときの結果 (後ろにまだ並んでいれば null) */
export const queuePrefs = queue.push;

/** 並んでいる送信が全部終わるのを待つ (窓を開き直したとき、送る途中の条件より古い条件を読まないように) */
export const prefsSettled = queue.settled;

// ---- 住んでいる地域を探す (市町村等の表と面。地図と同じファイルを、要るときに 1 度だけ読む) ----

let citiesLoad:
  Promise<{ cities: Cities; quakeNames: Map<string, string> }> | undefined;

/** 市町村等の表と、地震情報／細分区域の名前 */
export function loadCities(): Promise<{
  cities: Cities;
  quakeNames: Map<string, string>;
}> {
  citiesLoad ??= Promise.all([
    fetch("/areas/cities.json").then((r) => r.json() as Promise<Cities>),
    fetch("/areas/quake-areas.geojson").then(
      (r) =>
        r.json() as Promise<{
          features: { properties: { code: string; name: string } }[];
        }>,
    ),
  ]).then(([cities, quake]) => ({
    cities,
    quakeNames: new Map(
      quake.features.map((f) => [f.properties.code, f.properties.name]),
    ),
  }));
  // 読めなかったときは次に読み直す
  citiesLoad.catch(() => (citiesLoad = undefined));
  return citiesLoad;
}

let areasLoad: Promise<AreaFeature[]> | undefined;
function loadWarningAreas(): Promise<AreaFeature[]> {
  areasLoad ??= fetch("/areas/warning-areas.geojson")
    .then((r) => r.json() as Promise<{ features: AreaFeature[] }>)
    .then((fc) => fc.features);
  areasLoad.catch(() => (areasLoad = undefined));
  return areasLoad;
}

/** 緯度・経度が入る市町村等を、住んでいる地域の形で返す。海の上や日本の外なら null */
export async function homeAt(lat: number, lon: number): Promise<Home | null> {
  const [{ cities, quakeNames }, features] = await Promise.all([
    loadCities(),
    loadWarningAreas(),
  ]);
  const code = cityAt(lat, lon, features);
  return code ? homeOf(code, cities, quakeNames) : null;
}

/**
 * 端末の位置を 1 回だけ取り、入る市町村等を返す (押したときだけ呼ぶ)。位置は端末の中で使うだけ。
 * 取れなければ、訳を書いた Error (句点は付けない)
 */
export async function whereAmI(): Promise<Home> {
  if (!("geolocation" in navigator))
    throw new Error("このブラウザは位置を取れません");
  const pos = await new Promise<GeolocationPosition>((ok, ng) =>
    navigator.geolocation.getCurrentPosition(
      ok,
      (err) =>
        ng(
          new Error(
            err.code === err.PERMISSION_DENIED
              ? "位置の利用が許可されていません"
              : "位置を取れませんでした",
          ),
        ),
      { maximumAge: 10 * 60_000, timeout: 20_000 },
    ),
  );
  let home: Home | null;
  try {
    home = await homeAt(pos.coords.latitude, pos.coords.longitude);
  } catch (err) {
    throw new Error(failureText("市町村を探せませんでした", err), {
      cause: err,
    });
  }
  if (!home) throw new Error("いまの位置が入る市町村が見つかりませんでした");
  return home;
}

let hereFinder: ReturnType<typeof createHereFinder> | undefined;
/** 現在地を受けた回数。前の位置の探す途中に新しい位置が来たら、前のほうの答えを使わない */
let hereSeq = 0;

/**
 * 地図の現在地から、いる市町村等を `alerter.here` に入れる (開いているときの「住んでいる地域と現在地」に使う)。
 * 別の市町村等に入ったら、そこにもう出ている警報・津波・噴火警報を知らせる (`alerter.moveHere`)。
 * 位置が無い (地図の現在地がオフ・まだ取れない) なら空にする。
 * 前の市町村等の中にいる間は面を引き直さない (`createHereFinder`)。
 * **緯度・経度はサーバーに送らず、覚えもしない** (住んでいる地域と同じ)。`alerter.here` もメモリだけ
 */
export async function trackHere(
  at: { lat: number; lon: number } | undefined,
): Promise<void> {
  const seq = ++hereSeq;
  if (!at) {
    // 地図の effect の中から同期で呼ばれるので、読む状態を effect の依存にしない
    untrack(() => alerter.moveHere(null, live));
    return;
  }
  try {
    const [{ cities, quakeNames }, features] = await Promise.all([
      loadCities(),
      loadWarningAreas(),
    ]);
    if (seq !== hereSeq) return;
    hereFinder ??= createHereFinder(features);
    const code = hereFinder(at.lat, at.lon);
    if (code === (alerter.here?.code ?? null)) return;
    alerter.moveHere(code ? homeOf(code, cities, quakeNames) : null, live);
  } catch {
    // 面を読めなければ、住んでいる地域だけで知らせる (次の位置で読み直す)
  }
}

/**
 * 住んでいる地域を変えて覚える (地図のメニューから)。条件のほかの所は、このブラウザが Web Push に
 * 登録してあればサーバーの条件、無ければ端末に覚えた条件のまま。返すのは知らせる文
 */
export async function saveHome(home: Home): Promise<string> {
  // 「通知」の窓で変えた条件をまだ送っている途中なら、それが終わってからサーバーの条件を読む
  // (古い条件に住んでいる地域だけを足して送り、窓で変えた所を戻さない)
  await prefsSettled();
  // 端末どうしでそろえていれば、端末の条件が正しい。購読の条件はサーバーが替える
  if (sync.state === "synced") {
    const prefs = normalizePrefs({ ...alerter.prefs, home });
    const saved = editPrefs(prefs);
    const failed = await syncWebhookPrefs(prefs);
    const result = await saved;
    return [
      `${home.name}を住んでいる地域にしました`,
      ...(result && result !== "保存しました" ? [result] : []),
      ...(failed ? [failed] : []),
    ].join("。");
  }
  let state: PushState | null = null;
  try {
    state = await readPushState();
  } catch {
    // サーバーの登録を読めなくても、端末には覚える (そう知らせる)
  }
  const plan = planHomeSave(state, alerter.prefs, home);
  void editPrefs(plan.prefs);
  // Webhook にも同じ条件を使う (「通知」の窓で変えたときと同じ)
  const hook = isPublic() ? null : syncWebhookPrefs(plan.prefs);
  const key = plan.publicKey;
  const result =
    key === null ? null : await queuePrefs(() => sendPrefs(key, plan.prefs));
  const failed = await hook;
  const note =
    result === null || result === "保存しました"
      ? plan.note
      : `${plan.note}。${result}`;
  // 鍵が替わっていて購読を作り直せなかったときは、その文も添える
  const all = state?.note ? `${note}。${state.note}` : note;
  return failed ? `${all}。${failed}` : all;
}
