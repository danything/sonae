/**
 * **強震モニタの画像を読む 1 つの仕組み**。「強震モニタ」の窓と地図の左下の小さな枠は、これが読んだ同じ 1 枚を出す
 * (同じ画像を 2 回読まない。docs/ui.md の「強震モニタ」)。
 *
 * - 画像は見る人のブラウザが `Image` で防災科研から直接読む。sonae のサーバーは触れず、色も読まない (`#lib/kmoni.ts`)
 * - 読むのは、窓か小さな枠が出ていて (`active`) 画面 (タブ) が見えていて、ほかの窓に覆われていない (`covered`) 間だけ。
 *   1 秒ごとに「いま − 数秒」の 1 枚を読み、読めたら入れ替え、読めなければ出している 1 枚を残す。
 *   1 枚は `KMONI_LOAD_TIMEOUT_MS` まで待つ
 * - ソフトウェアで描いている端末 (`data-lite`) と動きを減らす設定では、出し始めに 1 枚だけ読んで止める (▶ で 1 秒ごとに読む)
 * - 人が押した ⏸ / ▶ は、窓を開き直しても上書きしない
 * - どちらも出さなくなったら、出していた 1 枚を捨てる (次に出すとき古い画像を出さない)
 *
 * effect を使うので、持ち主 (root・部品の mount) の中で呼ぶ。止まるのは持ち主が止まるとき
 */
import {
  KMONI_FAIL_NOTE_AFTER,
  KMONI_LOAD_TIMEOUT_MS,
  KMONI_TICK_MS,
  kmoniContinues,
  kmoniKickOnOpen,
  type KmoniLag,
  kmoniShindoUrl,
  kmoniStarts,
  nextLag,
  probeKmoni,
  startLag,
} from "#lib/kmoni.ts";
import { isLite } from "#lib/lite.ts";

import { computed, effect, signal, untrack } from "../signal.ts";

/** 出している 1 枚 (URL と、その画像の時刻) */
export interface KmoniShot {
  url: string;
  at: string;
}

export function createKmoniFeed(
  active: () => boolean,
  covered: () => boolean = () => false,
) {
  const shown = signal<KmoniShot | null>(null);
  /** 1 秒ごとに読んでいるか。人が止めるか、自動で読まない端末では止まる */
  const playing = signal(true);
  /** 自動で読まない端末か (ソフトウェアで描いている・動きを減らす設定) */
  const still = signal(false);
  /** 画面 (タブ) が見えているか */
  const visible = signal(true);
  const lag = signal<KmoniLag>(startLag());
  /** 止めている間に 1 枚だけ読み直す合図 (窓を開いたとき) */
  const kick = signal(0);
  let lastKick = 0;
  let lastStart = 0;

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

  const on = computed(active);
  const hidden = computed(covered);
  effect(() => {
    if (on.value) {
      playing.value = !untrack(() => still.value);
    } else {
      shown.value = null;
      lag.value = startLag();
    }
  });

  effect(() => {
    if (!on.value || !visible.value || hidden.value) return;
    const auto = playing.value;
    const k = kick.value;
    if (
      !kmoniStarts({
        playing: auto,
        shown: shown.peek() !== null,
        kicked: k !== lastKick,
      })
    )
      return;
    lastKick = k;
    lag.value = startLag();
    let stopped = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let cancel: (() => void) | undefined;
    const tick = () => {
      lastStart = Date.now();
      const ms = lastStart - lag.peek().lag * 1000;
      const url = kmoniShindoUrl(ms);
      const img = new Image();
      img.referrerPolicy = "no-referrer";
      cancel = probeKmoni(img, url, KMONI_LOAD_TIMEOUT_MS, (ok) => {
        if (stopped) return;
        lag.value = nextLag(lag.peek(), ok);
        if (ok)
          shown.value = {
            url,
            at: new Date(Math.floor(ms / 1000) * 1000).toISOString(),
          };
        if (kmoniContinues(auto, ok, lag.peek().fails)) schedule();
      });
    };
    const schedule = () => {
      timer = setTimeout(
        tick,
        Math.max(0, lastStart + KMONI_TICK_MS - Date.now()),
      );
    };
    schedule();
    return () => {
      stopped = true;
      clearTimeout(timer);
      cancel?.();
    };
  });

  return {
    get shown() {
      return shown.value;
    },
    get playing() {
      return playing.value;
    },
    set playing(v: boolean) {
      playing.value = v;
    },
    get still() {
      return still.value;
    },
    /** 続けて読めていないか (窓に「読めていません」と出す) */
    get failing() {
      return lag.value.fails >= KMONI_FAIL_NOTE_AFTER;
    },
    /**
     * 窓を開いた。止まっていて自動で読まない端末なら、止めたまま 1 枚だけ読み直す (小さな枠が前に読んだ古い 1 枚を
     * 窓に出し続けない)。人が押した ⏸ / ▶ は上書きしない
     */
    opened() {
      if (kmoniKickOnOpen(still.peek(), playing.peek())) kick.value++;
    },
  };
}

export type KmoniFeed = ReturnType<typeof createKmoniFeed>;
