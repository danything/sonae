/**
 * 重ねる図 (雨雲・雨雲 (いま→予測)・今後の雨・今後の雪・雷・竜巻・キキクル・ハザードマップ・地震の備えの図) と、
 * 線状降水帯・台風の層 (QuakeMap.svelte の同じ所を写したもの。docs/map.md)。
 * 気象庁の時刻の表は、出している間だけ取り直す。画面が見えていない間と、地震か降灰予報の範囲を見ている間は止める
 */
import type { Map as MapLibreMap } from "maplibre-gl";

import { isLite } from "#lib/lite.ts";
import {
  forecastFrames,
  latestAnalysis,
  N3_STALE_MS,
  N3_TILE_ZOOMS,
  N3_TIMES_URL,
  nextN3Poll,
  NOWC_RETRY_MS,
  type NowcFrame,
  type NowcKind,
  nowcOf,
  nowcStale,
  nowcTiles,
  RASRF_POLL_MS,
  RASRF_TILE_ZOOMS,
  RASRF_TIMES_URL,
  rasrfStale,
  rasrfTiles,
  slmcsFeatures,
  slmcsUrl,
  stampIso,
} from "#lib/map/nowc.ts";
import {
  LOOP_SLOTS,
  LOOP_WAIT_MAX_MS,
  LOOP_WAIT_MS,
  loopForecast,
  loopLayerId,
  loopReady,
  nextSlot,
  settleSlot,
  slotDelay,
} from "#lib/map/rain-loop.ts";
import {
  latestRain,
  nextRainPoll,
  RAIN_RETRY_MS,
  RAIN_TILE_ZOOMS,
  RAIN_TIMES_URL,
  type RainFrame,
  rainStale,
  rainTiles,
} from "#lib/map/rain.ts";
import {
  designatedRiverUrl,
  floodTiles,
  latestRisk,
  nextRiskPoll,
  RISK_RETRY_MS,
  RISK_TILE_ZOOMS,
  RISK_TIMES_URL,
  type RiskFrame,
  type RiskKind,
  riskOf,
  riskStale,
  riskTiles,
  RIVER_MAP_URL,
  riverFeatures,
  riverSegments,
} from "#lib/map/risk.ts";
import {
  SNOW_POLL_MS,
  SNOW_SEASON_MS,
  SNOW_TILE_ZOOMS,
  SNOW_TIMES_URL,
  type SnowFrame,
  snowFrames,
  snowOf,
  snowStale,
  snowTiles,
} from "#lib/map/snow.ts";
import {
  DEPTH_LAYER_PREFIXES,
  depthOpacity,
  HAZARDS,
  hazardCovers,
  hazardFamily,
  hazardVisibility,
  loopOpacity,
  loopShown,
  loopVisibility,
  nowcShown,
  nowcVisibility,
  overlayVisibility,
  rainShown,
  rainVisibility,
  rasrfVisibility,
  riskShown,
  riskVisibility,
  snowShown,
  snowVisibility,
} from "#lib/map/style.ts";
import {
  type TrackPoint,
  TYPHOON_TRACK_URL,
  typhoonFeatures,
} from "#lib/map/typhoon.ts";

import {
  computed,
  effect,
  onCleanup,
  type ReadSignal,
  type Signal,
  signal,
  untrack,
} from "../signal.ts";
import { type MapCtx, setData, setTiles, sig } from "./context.ts";

/**
 * 気象庁の時刻の表を、出している間だけ取り直す (雨雲・キキクル・雷と竜巻・今後の雨・今後の雪・線状降水帯)。
 * `use` は読んだ表を使い、次に取るまでのミリ秒を返す。`fail` は読めなかったとき。表は配信の CDN が 60 秒覚え、
 * サーバーの中継はその残りの間だけ覚えるので、ブラウザのキャッシュは ETag で確かめ直す。返らないまま止まると
 * 次を取らないので、10 秒で失敗にして `retry` 後に取り直す。止めるときは返した関数を呼ぶ
 */
export function pollTimes(
  url: string,
  use: (raw: unknown) => number,
  fail: () => void,
  retry = NOWC_RETRY_MS,
): () => void {
  let stopped = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const poll = async () => {
    let wait = retry;
    try {
      const r = await fetch(url, {
        cache: "no-cache",
        referrerPolicy: "no-referrer",
        signal: AbortSignal.timeout(10_000),
      });
      if (!r.ok) throw new Error(`targetTimes: ${r.status}`);
      const raw: unknown = await r.json();
      if (stopped) return;
      wait = use(raw);
    } catch (err) {
      if (stopped) return;
      console.warn(`気象庁の時刻の表を読めませんでした (${url}): ${err}`);
      fail();
    }
    timer = setTimeout(() => void poll(), wait);
  };
  void poll();
  return () => {
    stopped = true;
    clearTimeout(timer);
  };
}

/** 凡例が読む重ねる図の様子 */
export interface Weather {
  chosenHazard: ReadSignal<(typeof HAZARDS)[number] | undefined>;
  family: ReadSignal<ReturnType<typeof hazardFamily>>;
  covered: ReadSignal<boolean>;
  rainOn: ReadSignal<boolean>;
  rainFrame: Signal<RainFrame | null>;
  rainFailed: Signal<boolean>;
  rainOld: ReadSignal<boolean>;
  chosenRisk: ReadSignal<RiskKind | undefined>;
  riskOn: ReadSignal<boolean>;
  riskFrame: Signal<(RiskFrame & { element: RiskKind["element"] }) | null>;
  riskFailed: Signal<boolean>;
  riskOld: ReadSignal<boolean>;
  riskReady: ReadSignal<boolean>;
  chosenNowc: ReadSignal<NowcKind | undefined>;
  nowcOn: ReadSignal<boolean>;
  nowcFrame: Signal<(NowcFrame & { element: NowcKind["element"] }) | null>;
  nowcFailed: Signal<boolean>;
  nowcOld: ReadSignal<boolean>;
  nowcReady: ReadSignal<boolean>;
  forecastChosen: ReadSignal<boolean>;
  forecast: Signal<NowcFrame[]>;
  forecastStep: Signal<number>;
  forecastFailed: Signal<boolean>;
  forecastFrame: ReadSignal<NowcFrame | null>;
  forecastOld: ReadSignal<boolean>;
  chosenSnow: ReadSignal<ReturnType<typeof snowOf>>;
  snowOn: ReadSignal<boolean>;
  snow: Signal<SnowFrame[]>;
  snowStep: Signal<number>;
  snowFailed: Signal<boolean>;
  snowNone: Signal<boolean>;
  snowSeason: Signal<boolean | null>;
  snowFrame: ReadSignal<SnowFrame | null>;
  snowOld: ReadSignal<boolean>;
  loopChosen: ReadSignal<boolean>;
  loopOn: ReadSignal<boolean>;
  loopFrames: ReadSignal<NowcFrame[]>;
  loopSlots: ReadSignal<boolean[]>;
  loopStep: Signal<number>;
  loopPlaying: Signal<boolean>;
  loopFrame: ReadSignal<NowcFrame | null>;
  slmcsAt: Signal<string | null>;
}

export function setupWeather(ctx: MapCtx): Weather {
  const { hazard, pageVisible } = ctx;
  const map = ctx.map;
  const focusShown = ctx.focusShown;

  // 画面が見えているか・自動で替えない端末か
  const seen = () => {
    pageVisible.value = document.visibilityState === "visible";
  };
  seen();
  document.addEventListener("visibilitychange", seen);
  onCleanup(() => document.removeEventListener("visibilitychange", seen));
  if (typeof matchMedia === "function") {
    const reduce = matchMedia("(prefers-reduced-motion: reduce)");
    const still = () => {
      ctx.loopStill.value = reduce.matches || isLite();
    };
    still();
    reduce.addEventListener("change", still);
    onCleanup(() => reduce.removeEventListener("change", still));
  }

  // 色の濃さを替えたら、気象庁の図の層の不透明度を替える (雨雲 (いま→予測) は枚ごとの所で替える)
  effect(() => {
    const m = map.value;
    if (!m) return;
    const o = depthOpacity(ctx.colorDepth.value);
    for (const l of m.getStyle().layers ?? [])
      if (
        l.type === "raster" &&
        DEPTH_LAYER_PREFIXES.some(
          (pre) =>
            l.id.startsWith(`${pre}-`) &&
            /^\d+$/.test(l.id.slice(pre.length + 1)),
        )
      )
        m.setPaintProperty(l.id, "raster-opacity", o);
  });

  const chosenHazard = computed(() =>
    HAZARDS.find((h) => h.id === hazard.value),
  );
  /** 凡例の上で切り替えられる図 (洪水の 3 つ。無ければ空) */
  const family = computed(() => hazardFamily(hazard.value));
  /** 選んだハザードマップが、いまのズームで地図に重なっているか */
  const covered = computed(() => hazardCovers(hazard.value, ctx.zoom.value));

  // ---- 雨雲 (気象庁の高解像度降水ナウキャストのいま。docs/map.md の「雨雲」) ----
  const rainOn = computed(() => rainShown(hazard.value, focusShown.value));
  const loopOn = computed(() => loopShown(hazard.value, focusShown.value));
  const rainFrame = signal<RainFrame | null>(null);
  /** 最後に時刻の表を取得した時刻 (雨雲が古いかを決める) と、そのとき読めなかったか */
  const rainChecked = signal(0);
  const rainFailed = signal(false);
  effect(() => {
    if (!map.value || !(rainOn.value || loopOn.value) || !pageVisible.value)
      return;
    // 選び直したときと画面に戻ったときは、取れるまでの間も前の雨雲が古いかを今の時刻で決める
    // (長く裏にいた後に、前の雨雲を「5 分ごとに更新」と出さない)
    rainChecked.value = Date.now();
    return pollTimes(
      RAIN_TIMES_URL,
      (raw) => {
        const f = latestRain(raw);
        rainChecked.value = Date.now();
        if (!f) throw new Error("targetTimes: 観測の時刻がありません");
        if (f.validtime !== rainFrame.peek()?.validtime) rainFrame.value = f;
        rainFailed.value = false;
        return nextRainPoll(f, Date.now());
      },
      () => {
        rainChecked.value = Date.now();
        rainFailed.value = true;
      },
      RAIN_RETRY_MS,
    );
  });
  // いまの 1 枚に差し替える (5 分ごと)。段ごとの source の URL を替える。雨雲 (いま→予測) のいまの枚も同じ
  effect(() => {
    const m = map.value;
    const f = rainFrame.value;
    if (!m || !f) return;
    const url = rainTiles(f);
    for (const n of RAIN_TILE_ZOOMS)
      for (const id of [`rain-${n}`, loopLayerId(0, n)]) setTiles(m, id, url);
  });
  /** 雨雲が古いか (15 分より前の観測しか取れていない) */
  const rainOld = computed(() => {
    const f = rainFrame.value;
    return (
      f !== null && rainChecked.value > 0 && rainStale(f, rainChecked.value)
    );
  });

  // ---- キキクル (気象庁の土砂・大雨・浸水・洪水の危険度。docs/map.md の「キキクル」) ----
  const chosenRisk = computed(() => riskOf(hazard.value));
  const riskOn = computed(() => riskShown(hazard.value, focusShown.value));
  const riskFrame = signal<
    (RiskFrame & { element: RiskKind["element"] }) | null
  >(null);
  const riskChecked = signal(0);
  const riskFailed = signal(false);
  effect(() => {
    const element = chosenRisk.value?.element;
    if (!map.value || !element || !riskOn.value || !pageVisible.value) return;
    if (riskFrame.peek()?.element !== element) {
      riskFrame.value = null;
      riskFailed.value = false;
    }
    riskChecked.value = Date.now();
    return pollTimes(
      RISK_TIMES_URL,
      (raw) => {
        const f = latestRisk(raw, element);
        riskChecked.value = Date.now();
        if (!f) throw new Error("targetTimes: キキクルの時刻がありません");
        const cur = riskFrame.peek();
        if (
          cur?.element !== element ||
          cur.validtime !== f.validtime ||
          cur.member !== f.member
        )
          riskFrame.value = { ...f, element };
        riskFailed.value = false;
        return nextRiskPoll(f, Date.now());
      },
      () => {
        riskChecked.value = Date.now();
        riskFailed.value = true;
      },
      RISK_RETRY_MS,
    );
  });
  // いまの 1 枚に差し替える (10 分ごと・土砂と大雨などを選び替えたとき)。洪水は川の線の source を差し替え、
  // 洪水予報の出ている指定河川の区間 (段のあるもの。出ていなければ空) を読む
  effect(() => {
    const m = map.value;
    const frame = riskFrame.value;
    if (!m || !frame) return;
    const river = frame.element === "flood";
    const url = river ? floodTiles(frame) : riskTiles(frame, frame.element);
    for (const n of RISK_TILE_ZOOMS)
      setTiles(m, river ? `riskflood-${n}` : `risk-${n}`, url);
    if (!river) return;
    const aborter = new AbortController();
    void (async () => {
      try {
        const r = await fetch(designatedRiverUrl(frame), {
          referrerPolicy: "no-referrer",
          signal: AbortSignal.any([
            aborter.signal,
            AbortSignal.timeout(15_000),
          ]),
        });
        if (!r.ok) throw new Error(`designated_river: ${r.status}`);
        const segments = riverSegments(await r.json());
        const cur = map.peek();
        if (cur) setData(cur, "river", riverFeatures(segments));
      } catch (err) {
        if (aborter.signal.aborted) return;
        // 読めなければ前の区間を残す (古い区間は凡例の時刻で分かる)
        console.warn(`指定河川の洪水予報の区間を読めませんでした: ${err}`);
      }
    })();
    return () => aborter.abort();
  });
  // 指定河川の地図 (水色の線。変わらない) は、洪水を選んだときに 1 度だけ読む。読めなかったとき (オフラインなど) に
  // 選び直せば読み直せるよう、洪水を外したら読み直す印を戻す (2 度目はブラウザのキャッシュから読む)
  let riverMapLoaded = false;
  effect(() => {
    const m = map.value;
    if (!m) return;
    if (chosenRisk.value?.draw !== "river" || !riskOn.value) {
      riverMapLoaded = false;
      return;
    }
    if (riverMapLoaded || !m.getSource("river-map")) return;
    riverMapLoaded = true;
    setData(m, "river-map", RIVER_MAP_URL);
  });
  const riskOld = computed(() => {
    const f = riskFrame.value;
    return (
      f !== null && riskChecked.value > 0 && riskStale(f, riskChecked.value)
    );
  });
  /** いまのキキクルの 1 枚が、選んでいるキキクルのものか (選び替えた直後の前の 1 枚は出さない) */
  const riskReady = computed(() => {
    const f = riskFrame.value;
    return f !== null && f.element === chosenRisk.value?.element;
  });

  // ---- 雷・竜巻 (気象庁のナウキャストのいまの解析。docs/map.md の「雷・竜巻」) ----
  const chosenNowc = computed(() => nowcOf(hazard.value));
  /** 雷・竜巻・今後の雨を出しているか (選んでいて、地震か降灰予報の範囲を見ていない) */
  const nowcOn = computed(() => nowcShown(hazard.value, focusShown.value));
  const nowcFrame = signal<
    (NowcFrame & { element: NowcKind["element"] }) | null
  >(null);
  const nowcChecked = signal(0);
  const nowcFailed = signal(false);
  effect(() => {
    const element = chosenNowc.value?.element;
    if (!map.value || !element || !nowcOn.value || !pageVisible.value) return;
    if (nowcFrame.peek()?.element !== element) {
      nowcFrame.value = null;
      nowcFailed.value = false;
    }
    nowcChecked.value = Date.now();
    return pollTimes(
      N3_TIMES_URL,
      (raw) => {
        const f = latestAnalysis(raw, element);
        nowcChecked.value = Date.now();
        if (!f) throw new Error("targetTimes: 解析の時刻がありません");
        const cur = nowcFrame.peek();
        if (cur?.element !== element || cur.validtime !== f.validtime)
          nowcFrame.value = { ...f, element };
        nowcFailed.value = false;
        return nextN3Poll(f, Date.now());
      },
      () => {
        nowcChecked.value = Date.now();
        nowcFailed.value = true;
      },
    );
  });
  effect(() => {
    const m = map.value;
    const f = nowcFrame.value;
    if (!m || !f) return;
    const url = nowcTiles(f, f.element);
    for (const n of N3_TILE_ZOOMS) setTiles(m, `nowc-${n}`, url);
  });
  const nowcOld = computed(() => {
    const f = nowcFrame.value;
    return (
      f !== null && nowcChecked.value > 0 && nowcStale(f, nowcChecked.value)
    );
  });
  const nowcReady = computed(() => {
    const f = nowcFrame.value;
    return f !== null && f.element === chosenNowc.value?.element;
  });

  // ---- 今後の雨 (気象庁の降水短時間予報。docs/map.md の「今後の雨」) ----
  // 予測の並び (1 時間ごと) を取り、選んでいる何時間先かの 1 枚を出す。時刻は ‹ › で人が動かす (自動では動かさない)
  const forecastChosen = computed(() => hazard.value === "rain-forecast");
  const forecast = signal<NowcFrame[]>([]);
  /** 選んでいる予測 (並びの何番目か)。新しい予測が来ても、何時間先かを保つ */
  const forecastStep = signal(0);
  const forecastChecked = signal(0);
  const forecastFailed = signal(false);
  effect(() => {
    if (
      !map.value ||
      !((forecastChosen.value && nowcOn.value) || loopOn.value) ||
      !pageVisible.value
    )
      return;
    forecastChecked.value = Date.now();
    return pollTimes(
      RASRF_TIMES_URL,
      (raw) => {
        const frames = forecastFrames(raw);
        forecastChecked.value = Date.now();
        if (frames.length === 0)
          throw new Error("targetTimes: 予測の時刻がありません");
        const cur = forecast.peek();
        if (
          cur.length !== frames.length ||
          cur[0]?.basetime !== frames[0]?.basetime
        )
          forecast.value = frames;
        forecastFailed.value = false;
        return RASRF_POLL_MS;
      },
      () => {
        forecastChecked.value = Date.now();
        forecastFailed.value = true;
      },
    );
  });
  const forecastFrame = computed(
    () =>
      forecast.value[Math.min(forecastStep.value, forecast.value.length - 1)] ??
      null,
  );
  effect(() => {
    const m = map.value;
    const f = forecastFrame.value;
    if (!m || !f) return;
    const url = rasrfTiles(f);
    for (const n of RASRF_TILE_ZOOMS) setTiles(m, `rasrf-${n}`, url);
  });
  const forecastOld = computed(() => {
    const f = forecastFrame.value;
    return (
      f !== null &&
      forecastChecked.value > 0 &&
      rasrfStale(f, forecastChecked.value)
    );
  });

  // ---- 今後の雪 (気象庁の解析積雪深・解析降雪量と降雪短時間予報。docs/map.md の「今後の雪」) ----
  // 時刻の表をサーバーの中継から取り、いちばん新しい解析 (いま) と 6 時間先までの予測を並べる。‹ › で人が動かす
  // (自動では動かさない)。取るのは出している間だけ。冬でない間は表が空で、凡例にそう書く
  const chosenSnow = computed(() => snowOf(hazard.value, ctx.snowHours.value));
  const snowOn = computed(() => snowShown(hazard.value, focusShown.value));
  const snow = signal<SnowFrame[]>([]);
  /** 並びが、いま選んでいる要素 (積雪の深さか降雪量) のものか */
  const snowElement = signal<string | null>(null);
  /** 選んでいる枚 (0 が解析のいま)。新しい解析が来ても、何時間先かを保つ */
  const snowStep = signal(0);
  const snowChecked = signal(0);
  const snowFailed = signal(false);
  /** 表は読めたが、その要素の解析が無い (冬でない間) */
  const snowNone = signal(false);
  /**
   * 気象庁が今後の雪を配信している時期か (冬の間だけ配信する)。配信の無い時期は選択肢の「今後の雪」を出さない。
   * 地図ができたときと、その後は SNOW_SEASON_MS ごとに時刻の表を 1 度読んで決める (サーバーの中継が覚えるので、
   * 家族の何台が開いても気象庁へは 1 回)。まだ分からない・読めない (null) ときは出す
   */
  const snowSeason = signal<boolean | null>(null);
  /** 配信の有無を最後に確かめた時刻 (画面に戻るたびに読み直さない) */
  let snowSeasonAt = Number.NEGATIVE_INFINITY;
  effect(() => {
    if (!map.value || !pageVisible.value) return;
    let stopped = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const check = async () => {
      snowSeasonAt = Date.now();
      try {
        const r = await fetch(SNOW_TIMES_URL, {
          referrerPolicy: "no-referrer",
          signal: AbortSignal.timeout(10_000),
        });
        if (r.ok) {
          const has = snowFrames(await r.json(), "snowd").length > 0;
          if (!stopped) snowSeason.value = has;
        }
      } catch {
        // 分からないままにする (選択肢は出す)
      }
      if (!stopped) timer = setTimeout(() => void check(), SNOW_SEASON_MS);
    };
    // 裏から戻ったときは、前に確かめてから SNOW_SEASON_MS たっていなければ、その残りだけ待つ
    const left = snowSeasonAt + SNOW_SEASON_MS - Date.now();
    if (left > 0) timer = setTimeout(() => void check(), left);
    else void check();
    return () => {
      stopped = true;
      clearTimeout(timer);
    };
  });
  effect(() => {
    const element = chosenSnow.value?.element;
    if (!map.value || !element || !snowOn.value || !pageVisible.value) return;
    if (snowElement.peek() !== element) {
      snow.value = [];
      snowElement.value = element;
      snowStep.value = 0;
      snowFailed.value = false;
      snowNone.value = false;
    }
    snowChecked.value = Date.now();
    return pollTimes(
      SNOW_TIMES_URL,
      (raw) => {
        const frames = snowFrames(raw, element);
        snowChecked.value = Date.now();
        snowFailed.value = false;
        snowNone.value = frames.length === 0;
        const cur = snow.peek();
        if (
          cur.length !== frames.length ||
          cur[0]?.validtime !== frames[0]?.validtime
        ) {
          snow.value = frames;
          // 予測が減ったら、選んでいる枚を並びの中へ戻す (‹ を押しても動かないように見えない)
          snowStep.value = Math.max(
            0,
            Math.min(snowStep.peek(), frames.length - 1),
          );
        }
        return SNOW_POLL_MS;
      },
      () => {
        snowChecked.value = Date.now();
        snowFailed.value = true;
      },
    );
  });
  const snowFrame = computed(() =>
    snowElement.value === chosenSnow.value?.element
      ? (snow.value[Math.min(snowStep.value, snow.value.length - 1)] ?? null)
      : null,
  );
  effect(() => {
    const m = map.value;
    const f = snowFrame.value;
    const chosen = chosenSnow.value;
    if (!m || !f || !chosen) return;
    const url = snowTiles(f, chosen.element);
    for (const n of SNOW_TILE_ZOOMS) setTiles(m, `snow-${n}`, url);
  });
  const snowOld = computed(() => {
    const f = snowFrame.value;
    return (
      f !== null && snowChecked.value > 0 && snowStale(f, snowChecked.value)
    );
  });

  // ---- 雨雲 (いま→予測)。docs/map.md の「雨雲 (いま→予測)」 ----
  // いまの観測 (雨雲) と、今後の雨の 3 時間先までの枚を、決めた間で順に見せ続ける。枚ごとの層は全部出してタイルを持ち、
  // 見せる枚だけ透明度を上げる (MapLibre の層の出し入れで替える)。画面が見えていない間・ソフトウェアで描いている端末
  // (`data-lite`)・動きを減らす設定では、自動では替えない (人が並びのボタンで選ぶ)
  const loopChosen = computed(() => hazard.value === "rain-loop");
  /** 見せる予測 (いまの観測より先のものを 3 時間先まで) */
  const loopFrames = computed(() =>
    loopForecast(forecast.value, rainFrame.value?.validtime ?? null),
  );
  const loopSlots = computed(() =>
    loopReady(rainFrame.value !== null, loopFrames.value.length),
  );
  /** いま見せている枚 (0 がいま、1〜3 が予測) */
  const loopStep = signal(0);
  /** 自動で替えているか。人が止めるか、並びのボタンで枚を選ぶと止まる */
  const loopPlaying = signal(true);
  // 選び直したら、いまから始める。自動で替えない端末では止めたまま始める
  effect(() => {
    if (!loopChosen.value) return;
    loopStep.value = 0;
    loopPlaying.value = !ctx.loopStill.peek();
  });
  // 見せている枚が出せなくなったら、出せる最初の枚へ移す
  effect(() => {
    const s = settleSlot(loopStep.peek(), loopSlots.value);
    if (s !== loopStep.peek()) loopStep.value = s;
  });
  // 次の枚と、いまの枚を見せる間。どちらも数なので、新しい観測・予測が来ても (loopSlots の配列が作り直されても)
  // 値が同じなら下の再生の effect は走り直さない (数え始めた間を 0 に戻さない)
  const loopNext = computed(() => nextSlot(loopStep.value, loopSlots.value));
  const loopDelay = computed(() => slotDelay(loopStep.value, loopSlots.value));
  /** 枚の source のタイルを読み終えたか (いまのズームで読まない段は、読むものが無いので読み終えたとみなす) */
  const slotLoaded = (m: MapLibreMap, slot: number) =>
    RAIN_TILE_ZOOMS.every((n) => {
      const id = loopLayerId(slot, n);
      return !m.getSource(id) || m.isSourceLoaded(id);
    });
  effect(() => {
    const m = map.value;
    if (!m || !loopOn.value || !loopPlaying.value || !pageVisible.value) return;
    const step = loopStep.value;
    const next = loopNext.value;
    if (next === step) return;
    let timer: ReturnType<typeof setTimeout>;
    // 次の枚のタイルがまだなら少し待つ (いまの雨の無い所のように見せない)。待つのは 5 秒まで
    const go = (waited: number) => {
      if (slotLoaded(m, next) || waited >= LOOP_WAIT_MAX_MS)
        loopStep.value = next;
      else timer = setTimeout(() => go(waited + LOOP_WAIT_MS), LOOP_WAIT_MS);
    };
    timer = setTimeout(() => go(0), loopDelay.value);
    return () => clearTimeout(timer);
  });
  // 予測の枚の URL を差し替える (新しい予測が来たとき)。同じ URL は差し替えない (読み直して白く抜けるため)。
  // 地図の style を作り直す (setStyle) 所を足すときは、そこで loopUrls を空にする (空にしないと仮の URL のまま残る)
  const loopUrls = new Map<number, string>();
  effect(() => {
    const m = map.value;
    if (!m) return;
    const frames = loopFrames.value;
    for (const s of LOOP_SLOTS) {
      const f = s === 0 ? undefined : frames[s - 1];
      if (!f) continue;
      const url = rasrfTiles(f);
      if (loopUrls.get(s) === url) continue;
      loopUrls.set(s, url);
      for (const n of RAIN_TILE_ZOOMS) setTiles(m, loopLayerId(s, n), url);
    }
  });
  // 見せる枚だけ透明度を上げる (移り変わりの時間は 0。style.ts の層)
  effect(() => {
    const m = map.value;
    if (!m) return;
    const step = loopStep.value;
    const depth = ctx.colorDepth.value;
    for (const s of LOOP_SLOTS)
      for (const n of RAIN_TILE_ZOOMS)
        m.setPaintProperty(
          loopLayerId(s, n),
          "raster-opacity",
          loopOpacity(s, step, depth),
        );
  });
  /** 見せている枚の予測 (いまの枚なら null) */
  const loopFrame = computed(() =>
    loopStep.value === 0
      ? null
      : (loopFrames.value[loopStep.value - 1] ?? null),
  );

  // ---- 線状降水帯の雨域 (出ている間だけ、いつも描く。docs/map.md の「線状降水帯」) ----
  // 画面が見えている間は 10 分ごとに時刻の表を取り、いちばん新しい解析の雨域の GeoJSON を読む (無いときは空が返る)
  const slmcsAt = signal<string | null>(null);
  effect(() => {
    const m = map.value;
    if (!m || !pageVisible.value) return;
    let last = "";
    const aborter = new AbortController();
    const clear = () => {
      setData(m, "slmcs", { type: "FeatureCollection", features: [] });
      slmcsAt.value = null;
    };
    const stop = pollTimes(
      N3_TIMES_URL,
      (raw) => {
        const f = latestAnalysis(raw, "slmcs_unify");
        // 表から雨域が消えたときと、描いている雨域が古いまま新しい解析を読めないときは、古い線を残さない
        const shown = slmcsAt.peek();
        if (shown && Date.now() - Date.parse(shown) > N3_STALE_MS) clear();
        if (!f) {
          last = "";
          if (shown) clear();
          return NOWC_RETRY_MS;
        }
        if (f.validtime !== last) {
          last = f.validtime;
          void fetch(slmcsUrl(f), {
            referrerPolicy: "no-referrer",
            signal: AbortSignal.any([
              aborter.signal,
              AbortSignal.timeout(10_000),
            ]),
          })
            .then((r) => (r.ok ? r.json() : null))
            .then((j: unknown) => {
              if (aborter.signal.aborted) return;
              if (j === null) {
                last = "";
                return;
              }
              const fc = slmcsFeatures(j);
              setData(m, "slmcs", fc);
              slmcsAt.value =
                fc.features.length > 0 ? stampIso(f.validtime) : null;
            })
            .catch(() => {
              // 読めなければ前の雨域のまま、次の時刻の表で読み直す (古くなったら上で消す)
              last = "";
            });
        }
        return nextN3Poll(f, Date.now());
      },
      () => {
        // 時刻の表そのものを読めない間も、描いている雨域が古くなったら消す
        const shown = slmcsAt.peek();
        if (shown && Date.now() - Date.parse(shown) > N3_STALE_MS) clear();
      },
    );
    return () => {
      aborter.abort();
      stop();
    };
  });

  /** 気象警報・注意報の塗りを隠しているか (重ねる図が重なっているか、地震か降灰予報の範囲を見ているため) */
  ctx.warningsHidden = computed(
    () =>
      covered.value ||
      rainOn.value ||
      loopOn.value ||
      riskOn.value ||
      nowcOn.value ||
      snowOn.value ||
      focusShown.value,
  );
  effect(() => {
    const m = map.value;
    if (!m) return;
    const h = hazard.value;
    const f = focusShown.value;
    for (const [layer, on] of Object.entries({
      ...hazardVisibility(h),
      ...rainVisibility(h, f, rainFrame.value !== null),
      ...riskVisibility(h, f, riskReady.value),
      ...nowcVisibility(h, f, nowcReady.value),
      ...rasrfVisibility(h, f, forecastFrame.value !== null),
      ...snowVisibility(h, f, snowFrame.value !== null),
      ...loopVisibility(h, f, loopSlots.value),
      ...overlayVisibility(h, ctx.zoom.value, f),
    }))
      m.setLayoutProperty(layer, "visibility", on ? "visible" : "none");
    // 塗りを隠している間は、塗った所の吹き出しも出さない
    if (ctx.warningsHidden.value) ctx.popups.warning?.remove();
  });

  setupTyphoons(ctx);

  return {
    chosenHazard,
    family,
    covered,
    rainOn,
    rainFrame,
    rainFailed,
    rainOld,
    chosenRisk,
    riskOn,
    riskFrame,
    riskFailed,
    riskOld,
    riskReady,
    chosenNowc,
    nowcOn,
    nowcFrame,
    nowcFailed,
    nowcOld,
    nowcReady,
    forecastChosen,
    forecast,
    forecastStep,
    forecastFailed,
    forecastFrame,
    forecastOld,
    chosenSnow,
    snowOn,
    snow,
    snowStep,
    snowFailed,
    snowNone,
    snowSeason,
    snowFrame,
    snowOld,
    loopChosen,
    loopOn,
    loopFrames,
    loopSlots,
    loopStep,
    loopPlaying,
    loopFrame,
    slmcsAt,
  };
}

/** 台風の予報円・暴風警戒域・暴風域・強風域と中心 (docs/map.md の「台風」)。中身が変わったときだけ差し替える */
function setupTyphoons(ctx: MapCtx): void {
  const { p } = ctx;
  let typhoonSig = "";
  onCleanup(() => {
    typhoonSig = "";
  });
  // これまでの経路 (台風ごと)。台風の報が替わったときだけ、その台風の分を `/api/typhoon-track` から読み直す
  const tracks = signal<Record<string, TrackPoint[]>>({});
  const trackFor = new Map<string, string>();
  effect(() => {
    const want = new Map(
      p.typhoons.value.map((w) => [w.series, `${w.id}|${w.updatedAt}`]),
    );
    for (const s of trackFor.keys()) if (!want.has(s)) trackFor.delete(s);
    for (const [series, key] of want) {
      if (trackFor.get(series) === key) continue;
      trackFor.set(series, key);
      void fetch(`${TYPHOON_TRACK_URL}?series=${encodeURIComponent(series)}`)
        .then((r) => {
          if (!r.ok) throw new Error(String(r.status));
          return r.json() as Promise<{ points?: TrackPoint[] }>;
        })
        .then((j) => {
          if (j.points && trackFor.get(series) === key)
            tracks.value = { ...tracks.peek(), [series]: j.points };
        })
        .catch(() => {
          // 読めなければ経路を描かないだけ (予報円などは描く)。その台風の次の報で読み直す
        });
    }
  });
  effect(() => {
    const m = ctx.map.value;
    if (!m) return;
    const typhoons = p.typhoons.value;
    const typhoon = p.typhoon.value;
    const t = tracks.value;
    const shown = Object.fromEntries(
      typhoons.map((w) => [w.series, t[w.series] ?? []]),
    );
    const next = sig(
      typhoons.map((w) => [w.id, w.updatedAt]),
      typhoon?.series ?? null,
      Object.entries(shown).map(([s, pts]) => [
        s,
        pts.length,
        pts.at(-1)?.time ?? "",
      ]),
    );
    if (next === typhoonSig) return;
    typhoonSig = next;
    ctx.typhoonById.clear();
    for (const w of typhoons) ctx.typhoonById.set(w.id, w);
    const f = typhoonFeatures(typhoons, typhoon?.series ?? null, shown);
    setData(m, "typhoon", f.lines);
    setData(m, "typhoon-points", f.points);
    // 前の中身の吹き出しは閉じる
    untrack(() => ctx.popups.typhoon?.remove());
  });
}
