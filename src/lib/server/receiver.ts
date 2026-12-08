/**
 * 受信を起こす。hooks.server.ts の init から 1 回だけ呼ぶ (docs/design.md の 2 章)。
 * 1 つのプロセスで受信も配信もする (Wolfx の「不要な重複接続を避ける」と P2P の「IP ごとに 2 接続まで」を守るため、レプリカは 1 つ)。
 */

import type { EventEmitter } from "node:events";

import { SOURCE_LABEL } from "#lib/format.ts";
import type { SourceId, SourceStatus } from "#lib/model.ts";

import { Broker } from "./broker.ts";
import { db } from "./db.ts";
import { Pusher, vapidFromEnv } from "./push.ts";
import { RtsBoard } from "./rts-board.ts";
import { publicOrigin } from "./site.ts";
import { axisSource, axisToken, axisTokenStore } from "./sources/axis.ts";
import { cwaSource } from "./sources/cwa.ts";
import { emscSource } from "./sources/emsc.ts";
import { geonetSource } from "./sources/geonet.ts";
import { bosaiEqvolSource } from "./sources/jma-bosai-eqvol.ts";
import { bosaiWeatherSource } from "./sources/jma-bosai-weather.ts";
import { bosaiTsunamiSource } from "./sources/jma-bosai.ts";
import { jmaSource, jmaWeatherSource } from "./sources/jma.ts";
import { msilKey, msilSource } from "./sources/msil.ts";
import { p2pSource } from "./sources/p2p.ts";
import { ptwcSource } from "./sources/ptwc.ts";
import { roadDiscoverOn } from "./sources/road-discover.ts";
import { roadSource, roadUrls } from "./sources/roads.ts";
import { seisSource } from "./sources/seisjs.ts";
import { tremSource } from "./sources/trem.ts";
import type { Incoming, Source, SourceContext } from "./sources/types.ts";
import { usgsSource } from "./sources/usgs.ts";
import { wolfxSource } from "./sources/wolfx.ts";
import { youtubeKey, youtubeSource } from "./sources/youtube.ts";
import { Store } from "./store.ts";
import { QUAKE_WINDOW_MS, TideProbe } from "./tide-probe.ts";
import { type Voicevox, voicevoxFromEnv } from "./voicevox.ts";
import { Webhooks } from "./webhook.ts";

interface App {
  store: Store;
  broker: Broker;
  sources: Source[];
  /** 設定で切ってある情報源の状態 (`off`)。受信はしないが、「受信の状態」に並べる */
  off: SourceStatus[];
  /** Web Push の送り手。VAPID の鍵が無ければ無い (機能を切る) */
  pusher?: Pusher;
  /** Webhook (Discord・Slack など) の送り手。鍵は要らないので、いつもある */
  webhooks: Webhooks;
  /**
   * 台湾の観測点のいまの揺れ (TREM-RTS)。メモリだけに持ち、開いている画面に配る (地図の点の色だけ)。
   * DB にも Broker にも入れないので、Web Push・Webhook・読み上げには届かない (docs/design.md の 2.9)
   */
  rts: RtsBoard;
  /** Wolfx SeisJS の観測点のいまの揺れ。`rts` と同じく地図の点の色だけ (docs/design.md の 2.10) */
  seis: RtsBoard;
  /** 読み上げの音を作る VOICEVOX。`VOICEVOX_URL` が無ければ無い (画面は端末の読み上げで読む) */
  voice?: Voicevox;
  stopVoice?: () => void;
  stop?: () => void;
}

// 開発サーバーがモジュールを読み直しても、受信を二重に起こさない
const g = globalThis as typeof globalThis & { __sonae?: App };

/** DB と配り手。受信を起こしていなくても使える (画面の load から読む) */
export function app(): App {
  if (!g.__sonae) {
    const d = db();
    const { vapid, problem } = vapidFromEnv();
    if (problem) console.warn(`[push] ${problem}。Web Push は切ります`);
    g.__sonae = {
      store: new Store(d),
      broker: new Broker(),
      sources: [],
      off: [],
      pusher: vapid ? new Pusher(d, vapid) : undefined,
      webhooks: new Webhooks(d, { origin: publicOrigin() }),
      rts: new RtsBoard(),
      // SeisJS は観測点ごとに約 1 秒ごとに来る。見た目が変わらなければ 5 秒に 1 回だけ配る (画面は 10 秒で灰色に戻す)
      seis: new RtsBoard(Date.now, {
        events: { stations: "seis-stations", frame: "seis" },
        minRepeatMs: 5_000,
      }),
      voice: voicevoxFromEnv(d),
    };
  }
  return g.__sonae;
}

/** VOICEVOX につなぎ始める (受信を止めていても、「試しに鳴らす」で読み上げられるように)。hooks の init から 1 回だけ */
export function startVoice(): void {
  const a = app();
  if (!a.voice) {
    console.log(
      "[voicevox] VOICEVOX_URL が無いので、読み上げは端末の読み上げ (speechSynthesis) で読みます",
    );
    return;
  }
  if (a.stopVoice) return;
  a.stopVoice = a.voice.start();
  (process as EventEmitter).once("sveltekit:shutdown", () => {
    a.stopVoice?.();
    a.stopVoice = undefined;
  });
}

export function statuses(): SourceStatus[] {
  const a = app();
  return [...a.sources.map((s) => s.status()), ...a.off];
}

export function startReceiving(): void {
  const a = app();
  if (a.stop) return;
  const controller = new AbortController();
  const ctx: SourceContext = {
    seen: (source, key) => a.store.seen(source, key),
    emit(m: Incoming) {
      for (const e of a.store.ingest(m)) a.broker.publish(e);
    },
    onStatus(s) {
      const why =
        s.state === "retrying" && s.lastError ? ` (${s.lastError})` : "";
      console.log(`[${s.id}] ${s.state}${why}`);
    },
  };
  const eqvol = jmaSource(ctx);
  const weather = jmaWeatherSource(ctx);
  a.sources = [
    eqvol,
    // 地震火山の XML が取れない間だけ、気象庁ホームページの津波と火山の JSON を取る予備 (docs/design.md の 2.1)
    bosaiEqvolSource(ctx, { primary: () => eqvol.status() }),
    weather,
    // 気象 XML が取れない間だけ、気象庁ホームページの JSON を取る予備 (docs/design.md の 2.8)
    bosaiWeatherSource(ctx, { primary: () => weather.status() }),
    p2pSource(ctx),
    wolfxSource(ctx),
    usgsSource(ctx),
    ptwcSource(ctx),
    emscSource(ctx),
    bosaiTsunamiSource(ctx),
    geonetSource(ctx),
  ];
  a.off = [];
  /** 情報源を起こすか、切ってあれば状態 `off` を並べてログに出す */
  const add = (
    s: Source | undefined,
    id: SourceId,
    reason: string,
    log: string,
  ) => {
    if (s) {
      a.sources.push(s);
      return;
    }
    a.off.push({ id, state: "off", reason, since: new Date().toISOString() });
    console.log(`[${id}] ${log}`);
  };
  const isOff = (name: string) =>
    process.env[name]?.trim().toLowerCase() === "off";
  // 台湾の観測点の揺れ。受けたものは a.rts に入れるだけ (ctx の emit を渡さないので、通知には届かない)。
  // 非商用の条件のデータなので、ExpTech の同意が無いまま商用や公開のインスタンスで立てるときに
  // `SONAE_TREM=off` で切れるようにしておく (README・docs/design.md の 2.9)
  add(
    isOff("SONAE_TREM")
      ? undefined
      : tremSource(a.rts, { onStatus: ctx.onStatus }),
    "trem",
    "SONAE_TREM=off で切ってあります",
    "SONAE_TREM=off なので、TREM の受信は切ってあります",
  );
  // 有志の観測点の揺れ (Wolfx SeisJS)。受けたものは a.seis に入れるだけ。帯域を多く使う (観測点 1 か所あたり 1 日 110 MB ほど) ので
  // `SONAE_SEISJS=off` で切れるようにしておく (docs/install.md)
  add(
    isOff("SONAE_SEISJS")
      ? undefined
      : seisSource(a.seis, { onStatus: ctx.onStatus }),
    "seisjs",
    "SONAE_SEISJS=off で切ってあります",
    "SONAE_SEISJS=off なので、SeisJS の受信は切ってあります",
  );
  // 台湾の中央氣象署は授権碼が要る。無ければ作らない (docs/cwa.md)
  add(
    cwaSource(ctx),
    "cwa",
    "授権碼がありません",
    "授権碼 (CWA_API_KEY) が無いので、中央氣象署の受信は切ってあります",
  );
  // AXIS の緊急地震速報と気象庁の電文 (jmx-*)。家庭ごとに AXIS に登録したトークンが要り、無ければ作らない (docs/design.md の 2.1)。
  // 月末に替わるトークンは DB の設定に覚える
  add(
    axisSource(ctx, axisToken(), axisTokenStore(a.store.db)),
    "axis",
    "トークンがありません",
    "AXIS のトークン (AXIS_TOKEN) が無いので、AXIS の受信は切ってあります",
  );
  // 海しるの点の層 (海底地殻変動観測点・海域火山・海上保安部署等・潮汐推算の地点)。API のキーが要り、無ければ層を出さないだけ (docs/design.md の 2.11)。
  // 取ったものは表 layer_cache に置くだけで、通知には届かない
  add(
    msilSource(a.store.db, msilKey(), { onStatus: ctx.onStatus }),
    "msil",
    "API のキーがありません",
    "海しるの API のキー (MSIL_API_KEY) が無いので、海しるの層は出しません",
  );
  // YouTube のライブカメラのいまの配信を確かめる。API のキーが要り、無ければ地図の中で再生しないだけ (docs/design.md の 2.13)。
  // 確かめたものはメモリに置くだけで、通知には届かない
  add(
    youtubeSource(youtubeKey(), { onStatus: ctx.onStatus }),
    "youtube",
    "API のキーがありません",
    "YouTube Data API のキー (YOUTUBE_API_KEY) が無いので、ライブカメラは地図の中で再生せず、リンクだけを出します",
  );
  // 災害時の通行止め (国土交通省の通れるマップの GeoJSON)。URL は国土交通省 道路局のページから自動で見つけ、
  // `SONAE_ROAD_GEOJSON` に登録したものと合わせる (docs/design.md の 2.12)。`SONAE_ROAD_DISCOVER=off` で自動の発見を切る。
  // 取ったものは表 layer_cache に置くだけで、通知には届かない
  const road = roadUrls();
  for (const r of road.rejected)
    console.warn(`[roads] ${r.url} は使いません (${r.why})`);
  const discover = roadDiscoverOn();
  if (!discover)
    console.log(
      "[roads] SONAE_ROAD_DISCOVER=off なので、災害を自動では見つけません",
    );
  const roads = roadSource(a.store.db, road.urls, {
    onStatus: ctx.onStatus,
    discover,
  });
  if (roads) a.sources.push(roads);
  else
    a.off.push({
      id: "roads",
      state: "off",
      reason: "SONAE_ROAD_DISCOVER=off で切ってあり、URL も登録されていません",
      since: new Date().toISOString(),
    });
  for (const s of a.sources) {
    s.run(controller.signal).catch((err: unknown) =>
      console.error(`[${s.id}] 受信が止まりました: ${err}`),
    );
  }
  // 潮位観測情報の遅れを、津波・大きな地震・波浪警報の間だけ測る (docs/design.md の「測り直し」)。情報源ではないので
  // 「受信の状態」には並べない。`SONAE_TIDE_PROBE=off` で切る
  if (isOff("SONAE_TIDE_PROBE"))
    console.log(
      "[tide-probe] SONAE_TIDE_PROBE=off なので、潮位観測情報の遅れは測りません",
    );
  else {
    try {
      new TideProbe(a.store.db, {
        state: () => ({
          tsunamis: a.store.tsunamis(20),
          quakes: a.store.quakesSince(
            new Date(Date.now() - QUAKE_WINDOW_MS).toISOString(),
          ),
          warnings: a.store.warnings(),
        }),
      })
        .run(controller.signal)
        .catch((err: unknown) =>
          console.error(`[tide-probe] 測るのが止まりました: ${err}`),
        );
    } catch (err) {
      console.error(`[tide-probe] 測り始められませんでした: ${err}`);
    }
  }
  // 受けたものを Web Push でも知らせる (鍵が無ければ何もしない)
  const pusher = a.pusher;
  const unpush = pusher
    ? a.broker.subscribe((e) => {
        pusher
          .handle(e)
          .catch((err: unknown) =>
            console.warn(`[push] 知らせられませんでした: ${err}`),
          );
      })
    : undefined;
  // 受けたものを Webhook (Discord・Slack など) にも送る (登録が無ければ何もしない)
  const webhooks = a.webhooks;
  const unhook = a.broker.subscribe((e) => {
    webhooks
      .handle(e)
      .catch((err: unknown) =>
        console.warn(`[webhook] 知らせられませんでした: ${err}`),
      );
  });
  // 読み上げの音を前もって作る (VOICEVOX が無ければ何もしない)
  const voice = a.voice;
  const unvoice = voice
    ? a.broker.subscribe((e) => voice.handle(e))
    : undefined;
  console.log(
    pusher
      ? "[push] Web Push を送ります"
      : "[push] VAPID の鍵 (VAPID_PRIVATE_JWK) が無いので、Web Push は切ってあります",
  );
  // 古い原文と、Web Push・Webhook の送った控えを捨てる (1 時間ごと)
  const prune = setInterval(() => {
    try {
      a.store.prune();
      a.pusher?.prune();
      a.webhooks.prune();
    } catch (err) {
      console.warn(`[store] 古い原文を捨てられませんでした: ${err}`);
    }
  }, 60 * 60_000);
  a.stop = () => {
    controller.abort();
    clearInterval(prune);
    unpush?.();
    unhook();
    unvoice?.();
    a.stop = undefined;
  };
  // adapter-bun は SIGTERM で HTTP を止めたあと、この合図を出して、イベントループが空くのを待つ。
  // 受信のループを止めないと、プロセスが終わらない (k8s の入れ替えが遅れる)
  (process as EventEmitter).once("sveltekit:shutdown", () => a.stop?.());
  // 並べるのは実際に起こした情報源 (切ってあるもの (`a.off`) は上で別に出している)。
  // 手で書いた一覧だと、足した情報源が漏れる
  console.log(
    `[receiver] ${a.sources.map((s) => SOURCE_LABEL[s.id]).join("・")} の受信を始めました`,
  );
}
