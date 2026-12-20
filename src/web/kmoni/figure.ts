/**
 * 強震モニタの図 (`KmoniFigure.svelte` を写したもの)。公式のページと同じく、背景の地図・揺れの画像・凡例の 3 枚を同じ大きさで重ねる
 * (「強震モニタ」の窓と地図の左下の小さな枠が使う)。どれも見る人のブラウザが防災科研から直接読み、色は読まない (canvas に描かない)。
 * 揺れの画像は、先に読み終えた 1 枚 (`shown`) だけを出す。幅は置く側が決め、高さは画像の縦横の比 (352 × 400) で決まる
 */
import { jstSeconds } from "#lib/format.ts";
import { KMONI_BASE_MAP, KMONI_SCALE, KMONI_SIZE } from "#lib/kmoni.ts";

import { h } from "../h.ts";
import type { KmoniShot } from "../state/kmoni-feed.ts";
import { when } from "../dialogs/when.ts";

/** 重ねる 1 枚 (3 枚とも同じ大きさ。参照元は付けない) */
const layer = (
  src: string | (() => string),
  alt: string | (() => string),
  id?: string,
) =>
  h("img", {
    src,
    alt,
    width: KMONI_SIZE.width,
    height: KMONI_SIZE.height,
    referrerpolicy: "no-referrer",
    draggable: "false",
    "data-testid": id,
  });

/** `testid` から `<testid>-figure` と `<testid>-shindo` (揺れの画像) を作る */
export function kmoniFigure(
  shown: () => KmoniShot | null,
  testid: string,
): HTMLDivElement {
  return h(
    "div",
    { class: "figure c-kmoni-figure", "data-testid": `${testid}-figure` },
    layer(KMONI_BASE_MAP, ""),
    when(shown, () =>
      layer(
        () => shown()?.url ?? "",
        () => `地表のリアルタイム震度 (${jstSeconds(shown()?.at ?? "")})`,
        `${testid}-shindo`,
      ),
    ),
    layer(KMONI_SCALE, "凡例 (リアルタイム震度の色)"),
  );
}
