/**
 * 防災科研の強震モニタの「リアルタイム震度」を、「強震モニタ」の窓と地図の左下の小さな枠にそのまま出すための URL と時刻 (docs/design.md 1 章の「入れない」・docs/ui.md)。
 *
 * 見る人のブラウザが `<img>` で防災科研 (長周期地震動モニタ www.lmoni.bosai.go.jp。強震モニタ本体は HTTP だけで、HTTPS の sonae からは読めない) から
 * 直接読む。sonae のサーバーは画像にも時刻の JSON にも触れない (中継・キャッシュ・取得をしない)。画像の色は読まず、数値にも通知にも使わない。
 * 時刻の JSON (`latest.json`) は CORS のヘッダーが無くブラウザから読めないので使わず、端末の時計から「いま − 数秒」の画像を選ぶ
 */

/** 強震モニタの公式のページ (HTTP だけ。リンクで開くだけ) */
export const KMONI_URL = "http://www.kmoni.bosai.go.jp/";
/** 長周期地震動モニタの公式のページ (画像はここから読む) */
export const LMONI_URL = "https://www.lmoni.bosai.go.jp/monitor/";
/** 強震モニタの利用条件 (出典の書き方と、お断りしていること) */
export const KMONI_TERMS_URL =
  "https://www.kyoshin.bosai.go.jp/ja/about_kmoni/";

const LMONI = "https://www.lmoni.bosai.go.jp";
/** 背景の地図 (公式のページと同じもの。揺れの画像と同じ 352 × 400) */
export const KMONI_BASE_MAP = `${LMONI}/img_svr/data/map_img/CommonImg/base_map_w.gif`;
/** 地表のリアルタイム震度の凡例 (同じ大きさで、地図に重ねて出す) */
export const KMONI_SCALE = `${LMONI}/monitor/data/data/map_img/ScaleImg2/nied_jma_s_w_scale.png`;
/** 画像の幅と高さ (px) */
export const KMONI_SIZE = { width: 352, height: 400 } as const;

/** 読む間隔。防災科研は 1 秒ごとに画像を作るので、これより短くしない */
export const KMONI_TICK_MS = 1000;
/**
 * 1 枚を読むのを待つ上限。読み込みが返らないまま止まる (モバイル回線で起きる) と次の 1 枚へ進めず、
 * 「読めていません」も出ないので、過ぎたら読めなかったことにする
 */
export const KMONI_LOAD_TIMEOUT_MS = 5000;
/**
 * 端末の時計から何秒前の画像を読むか (始めの値と、詰める・遅らせる幅)。防災科研の画像は 1 秒ほど遅れてできる
 * (2026-12-01 に確かめた。いまの秒はまだ空のことがある)。読めなかったら 1 秒遅らせ、続けて読めたら 1 秒詰める。
 * 読み始めるたび (出し始め・画面がまた見えたとき・▶・止めている端末で 1 枚読み直すとき) に始めの値に戻す
 */
export const KMONI_LAG = { start: 2, min: 1, max: 15 } as const;
/** 何回続けて読めたら 1 秒詰めるか */
export const KMONI_SHRINK_AFTER = 10;
/**
 * 続けて読めなかったとき、何回目まで遅らせるか。画像がまだできていない (遅れが足りない・端末の時計が少し進んでいる) なら数秒で読めるようになる。
 * それより長く読めないのは通信か配信元の問題なので、遅れを伸ばし続けない (戻ったときに古い画像を出し続けないため)
 */
export const KMONI_GROW_LIMIT = 5;

const JST_MS = 9 * 60 * 60 * 1000;

/** 時刻 (ミリ秒) を日本時間の `YYYYMMDDhhmmss` にする */
export function jstStamp(ms: number): string {
  const d = new Date(Math.floor(ms / 1000) * 1000 + JST_MS);
  const p = (n: number, w = 2) => String(n).padStart(w, "0");
  return `${p(d.getUTCFullYear(), 4)}${p(d.getUTCMonth() + 1)}${p(d.getUTCDate())}${p(d.getUTCHours())}${p(d.getUTCMinutes())}${p(d.getUTCSeconds())}`;
}

/** その時刻 (ミリ秒。秒より下は切り捨て) の地表のリアルタイム震度の画像 */
export function kmoniShindoUrl(ms: number): string {
  const s = jstStamp(ms);
  return `${LMONI}/img_svr/data/map_img/RealTimeImg/jma_s/${s.slice(0, 8)}/${s}.jma_s.gif`;
}

/** 遅れ (秒) と、続けて読めた回数・続けて読めなかった回数 */
export interface KmoniLag {
  lag: number;
  streak: number;
  fails: number;
}

/** 始めの遅れ (読み始めるたび) */
export const startLag = (): KmoniLag => ({
  lag: KMONI_LAG.start,
  streak: 0,
  fails: 0,
});

/**
 * 1 枚を読んだ後の遅れ。読めなければ、続けて `KMONI_GROW_LIMIT` 回目までは 1 秒遅らせる (上限まで)。
 * `KMONI_SHRINK_AFTER` 回続けて読めたら 1 秒詰める (下限まで)。端末の時計が少し進んでいても遅れていても、読める所に寄っていく
 */
export function nextLag(
  { lag, streak, fails }: KmoniLag,
  ok: boolean,
): KmoniLag {
  if (!ok) {
    const grow = fails < KMONI_GROW_LIMIT;
    return {
      lag: grow ? Math.min(lag + 1, KMONI_LAG.max) : lag,
      streak: 0,
      fails: fails + 1,
    };
  }
  if (streak + 1 >= KMONI_SHRINK_AFTER && lag > KMONI_LAG.min)
    return { lag: lag - 1, streak: 0, fails: 0 };
  return { lag, streak: streak + 1, fails: 0 };
}

/** 何回続けて読めなかったら、窓に「読めていません」と、小さな枠に注意の三角を出すか */
export const KMONI_FAIL_NOTE_AFTER = 5;

/**
 * 地図の左下の小さな強震モニタを出すか (docs/ui.md の「強震モニタ」)。既定で出し、隠していても緊急地震速報 (取消を除く。`eew`)
 * が出ている間は出す。スマホの形は地図のタブだけ (一覧のタブでは出さない)
 */
export function kmoniMiniShown(o: {
  hidden: boolean;
  eew: boolean;
  phone: boolean;
  mapTab: boolean;
}): boolean {
  return (!o.hidden || o.eew) && (!o.phone || o.mapTab);
}

/**
 * 読み始めるか。1 秒ごとに読む (`playing`) なら読む。止めている間は、まだ 1 枚も出していない (`shown` が無い) か、
 * 1 枚だけ読み直す合図 (`kicked`。窓を開いたとき) があるときだけ 1 枚読む
 */
export const kmoniStarts = (o: {
  playing: boolean;
  shown: boolean;
  kicked: boolean;
}): boolean => o.playing || !o.shown || o.kicked;

/**
 * 1 枚を読んだ後に、次を読むか。1 秒ごとに読んでいれば読む。止めている間の 1 枚は、読めなかったときだけ
 * 読み直し、`KMONI_FAIL_NOTE_AFTER` 回続けて読めなければやめる (▶ か窓を開き直すまで)
 */
export const kmoniContinues = (
  playing: boolean,
  ok: boolean,
  fails: number,
): boolean => playing || (!ok && fails < KMONI_FAIL_NOTE_AFTER);

/** 窓を開いたときに 1 枚だけ読み直すか。止まっていて自動で読まない端末のときだけ (人が押した ⏸ / ▶ は変えない) */
export const kmoniKickOnOpen = (still: boolean, playing: boolean): boolean =>
  still && !playing;

/** 画像を読む先 (`HTMLImageElement` のうち使うところだけ。試験で差し替える) */
export type KmoniProbe = Pick<HTMLImageElement, "src" | "onload" | "onerror">;

/**
 * 1 枚を読む。読めたか (`true`)、読めなかったか・`timeoutMs` を過ぎたか (`false`) を 1 回だけ `done` に渡す。
 * 読めなかったら読み込みを捨てる。返す関数で、途中でやめる (その後は `done` を呼ばない)
 */
export function probeKmoni(
  img: KmoniProbe,
  url: string,
  timeoutMs: number,
  done: (ok: boolean) => void,
): () => void {
  let settled = false;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const finish = (ok: boolean) => {
    if (settled) return;
    settled = true;
    clearTimeout(timer);
    if (!ok) img.src = "";
    done(ok);
  };
  img.onload = () => finish(true);
  img.onerror = () => finish(false);
  img.src = url;
  if (!settled) timer = setTimeout(() => finish(false), timeoutMs);
  return () => {
    if (settled) return;
    settled = true;
    clearTimeout(timer);
    img.src = "";
  };
}
