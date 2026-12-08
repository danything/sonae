import { untrack } from "svelte";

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

/** 出している 1 枚 (URL と、その画像の時刻) */
export interface KmoniShot {
  url: string;
  at: string;
}

/**
 * **強震モニタの画像を読む 1 つの仕組み**。「強震モニタ」の窓 (`KmoniDialog`) と地図の左下の小さな枠 (`KmoniMini`) は、
 * これが読んだ同じ 1 枚を出す (同じ画像を 2 回読まない。docs/ui.md の「強震モニタ」)。
 *
 * - 画像は見る人のブラウザが `Image` で防災科研 (長周期地震動モニタ) から直接読む。sonae のサーバーは触れず、色も読まない (`#lib/kmoni.ts`)
 * - 読むのは、窓か小さな枠が出ていて (`active`) 画面 (タブ) が見えていて、ほかの窓に覆われていない (`covered`) 間だけ。
 *   1 秒ごとに、端末の時計の「いま − 数秒」の 1 枚を読む。読めたら出している 1 枚と入れ替え、読めなければ出している 1 枚を残す
 *   (壊れた画像を出さない)。1 枚は `KMONI_LOAD_TIMEOUT_MS` まで待ち、過ぎたら読めなかったことにする
 * - ソフトウェアで描いている端末 (`data-lite`) と動きを減らす設定では、出し始めに 1 枚だけ読んで止める (▶ で 1 秒ごとに読む)
 * - 人が押した ⏸ / ▶ は、窓を開き直しても上書きしない
 * - どちらも出さなくなったら、出していた 1 枚を捨てる (次に出すとき古い画像を出さない)
 *
 * `$effect` を使うので、コンポーネントの初期化の中で呼ぶ
 */
export function createKmoniFeed(
  active: () => boolean,
  covered: () => boolean = () => false,
) {
  let shown = $state<KmoniShot | null>(null);
  /** 1 秒ごとに読んでいるか。人が止めるか、自動で読まない端末では止まる */
  let playing = $state(true);
  /** 自動で読まない端末か (ソフトウェアで描いている・動きを減らす設定) */
  let still = $state(false);
  /** 画面 (タブ) が見えているか */
  let visible = $state(true);
  /** 何秒前の画像を読むかと、続けて読めた・読めなかった回数。読み始めるたびと、出さなくなったときに始めの値に戻す */
  let lag = $state.raw<KmoniLag>(startLag());
  /** 止めている間に 1 枚だけ読み直す合図 (窓を開いたとき) */
  let kick = $state(0);
  let lastKick = 0;
  /** 最後に読み始めた時刻 (ミリ秒)。止めて始め直しても、1 秒より短い間隔で読まない */
  let lastStart = 0;

  $effect(() => {
    const reduce = matchMedia("(prefers-reduced-motion: reduce)");
    const seen = () => (still = reduce.matches || isLite());
    seen();
    reduce.addEventListener("change", seen);
    const onvisible = () => (visible = document.visibilityState === "visible");
    onvisible();
    document.addEventListener("visibilitychange", onvisible);
    return () => {
      reduce.removeEventListener("change", seen);
      document.removeEventListener("visibilitychange", onvisible);
    };
  });

  // 出し始めるたびに、自動で読まない端末では止めて始める。出さなくなったら出していた 1 枚を捨てる。
  // 出している間に端末の設定が替わっても、人が押した ⏸ / ▶ は上書きしない
  const on = $derived(active());
  const hidden = $derived(covered());
  $effect(() => {
    if (on) {
      playing = !untrack(() => still);
    } else {
      shown = null;
      lag = startLag();
    }
  });

  // 読む。出していて画面が見えていて、ほかの窓に覆われていない間だけ。
  // 止めている間は、まだ 1 枚も出していないか、読み直す合図があれば 1 枚だけ読む
  $effect(() => {
    if (!on || !visible || hidden) return;
    const auto = playing;
    const k = kick;
    // 出している 1 枚が替わるたびに読む間を数え直さないよう、shown は追わない
    if (
      !kmoniStarts({
        playing: auto,
        shown: untrack(() => shown) !== null,
        kicked: k !== lastKick,
      })
    )
      return;
    lastKick = k;
    // 長く読めなかった後の遅れを持ち越さない
    lag = startLag();
    let stopped = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    /** 読みかけの 1 枚をやめる */
    let cancel: (() => void) | undefined;
    const tick = () => {
      lastStart = Date.now();
      const ms = lastStart - lag.lag * 1000;
      const url = kmoniShindoUrl(ms);
      const img = new Image();
      img.referrerPolicy = "no-referrer";
      cancel = probeKmoni(img, url, KMONI_LOAD_TIMEOUT_MS, (ok) => {
        if (stopped) return;
        lag = nextLag(lag, ok);
        if (ok)
          shown = {
            url,
            at: new Date(Math.floor(ms / 1000) * 1000).toISOString(),
          };
        if (kmoniContinues(auto, ok, lag.fails)) schedule();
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
      // 読みかけの 1 枚は捨てる (出さなくなった後に読み終えても出さない)
      cancel?.();
    };
  });

  return {
    get shown() {
      return shown;
    },
    get playing() {
      return playing;
    },
    set playing(v: boolean) {
      playing = v;
    },
    get still() {
      return still;
    },
    /** 続けて読めていないか (窓に「読めていません」と出す) */
    get failing() {
      return lag.fails >= KMONI_FAIL_NOTE_AFTER;
    },
    /**
     * 窓を開いた。止まっていて自動で読まない端末なら、止めたまま 1 枚だけ読み直す (小さな枠が前に読んだ古い 1 枚を窓に出し続けない)。
     * 人が押した ⏸ / ▶ は上書きしない (▶ で読ませている間はそのまま続け、⏸ で止めた後に開き直しても止めたまま)
     */
    opened() {
      if (kmoniKickOnOpen(still, playing)) kick++;
    },
  };
}

export type KmoniFeed = ReturnType<typeof createKmoniFeed>;
