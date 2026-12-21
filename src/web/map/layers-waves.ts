/**
 * 緊急地震速報の P 波・S 波の広がりの円を描く (docs/map.md の「緊急地震速報の揺れの広がり」)。
 *
 * - 円を描く緊急地震速報 (`waveSources`) が出たときに、初めて走時表を読む
 * - 円は CSS で動かさず、地図のデータを 1 秒ごとに差し替える。画面 (タブ) が見えない間は止める
 * - ソフトウェアで描いている端末 (`data-lite`) と動きを減らす設定では 1 秒ごとには描き直さず、報が替わったときと、
 *   円が出る・消える時刻 (波が地表に届く・時間切れ) にだけ描く
 *   (強震モニタが出し始めに 1 枚だけ読んで止まるのと同じ。docs/design.md の 6.3)
 * - 取消・最終報・発生から `WAVE_MAX_MS` を過ぎたら消す
 */
import { isLite } from "#lib/lite.ts";
import {
  nextWaveChange,
  TRAVEL_URL,
  type TravelTable,
  WAVE_TICK_MS,
  waveFeatures,
  waveSources,
} from "#lib/map/waves.ts";

import { effect, signal } from "../signal.ts";
import { type MapCtx, setData, sig } from "./context.ts";
import { eewSig } from "./layers-quake.ts";

export function setupWaveLayers(ctx: MapCtx): void {
  const { p } = ctx;
  const table = signal<TravelTable | null>(null);
  /** 1 秒ごとには描き直さない端末か (ソフトウェアで描いている・動きを減らす設定) */
  const still = signal(false);
  /** 画面 (タブ) が見えているか */
  const visible = signal(true);
  let loading = false;

  effect(() => {
    const reduce = matchMedia("(prefers-reduced-motion: reduce)");
    const seen = () => (still.value = reduce.matches || isLite());
    seen();
    reduce.addEventListener("change", seen);
    const onvisible = () =>
      (visible.value = document.visibilityState === "visible");
    onvisible();
    document.addEventListener("visibilitychange", onvisible);
    return () => {
      reduce.removeEventListener("change", seen);
      document.removeEventListener("visibilitychange", onvisible);
    };
  });

  // 走時表は、円を描く緊急地震速報が初めて出たときに読む (読めなければ、次の報で読み直す)
  effect(() => {
    const eews = p.eews.value;
    if (table.value || loading || waveSources(eews, Date.now()).length === 0)
      return;
    loading = true;
    fetch(TRAVEL_URL)
      .then((r) => {
        if (!r.ok) throw new Error(`jma2001.json: ${r.status}`);
        return r.json() as Promise<TravelTable>;
      })
      .then((t) => {
        table.value = t;
      })
      .catch((err: unknown) => {
        console.warn(`走時表を読めませんでした: ${err}`);
        loading = false;
      });
  });

  let drawnSig = "";
  let drawnMap: unknown = null;
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const eews = p.eews.value;
    const t = table.value;
    const moving = !still.value && visible.value;
    // 地図を作り直したら、前の地図に描いた印は使えない
    if (map !== drawnMap) drawnSig = "";
    drawnMap = map;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const tick = (force: boolean) => {
      const now = Date.now();
      const ids = waveSources(eews, now).map((s) => s.eventId);
      // 止めている端末は、報か描く地震の組が替わったときと、円が出る・消える時刻 (`nextWaveChange`) にだけ描く
      const next = sig(eewSig(eews), ids, t !== null);
      if (moving || force || next !== drawnSig) {
        drawnSig = next;
        setData(map, "eew-waves", waveFeatures(eews, t, now));
      }
      // 描く地震が無くなったら (取消・最終報・時間切れ) 消して止まる
      if (ids.length === 0 || !t) return;
      if (moving) {
        timer = setTimeout(
          () => tick(false),
          WAVE_TICK_MS - (Date.now() % WAVE_TICK_MS),
        );
        return;
      }
      const at = nextWaveChange(eews, t, now);
      if (at !== null)
        timer = setTimeout(() => tick(true), at - Date.now() + 50);
    };
    tick(false);
    return () => clearTimeout(timer);
  });
}
