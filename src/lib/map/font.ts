/**
 * 地図の字と印に使う端末の字体。字体のファイルは外から読まない (MapLibre は glyphs の URL が無いと、この名前を
 * CSS の字体として端末の中で字を描く。docs/map.md)。地図のスタイル・台風の層・tools/gsi/build.ts の注記が使う
 */
export const TEXT_FONT = ["Noto Sans JP", "sans-serif"];

/** `TEXT_FONT` を CSS の font の書き方にしたもの (canvas に印の字を描くとき) */
export const TEXT_FONT_CSS = TEXT_FONT.map((f) =>
  f.includes(" ") ? `"${f}"` : f,
).join(", ");
