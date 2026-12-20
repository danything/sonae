/**
 * サーバー (Razor の Slices/Map.cshtml) が描く地図の箱を、試験のために HTML にする (型を 2 重に持たないよう、cshtml を読んで
 * Item(...) の呼び出しとアイコン (空の svg) と出典のリンクだけを置き換える)
 */
import { readFileSync } from "node:fs";

const src = readFileSync(
  new URL("../../dotnet/src/Sonae/Slices/Map.cshtml", import.meta.url),
  "utf8",
);

const item = (id: string, label: string, on: boolean) =>
  `<button type="button" role="menuitemradio" class="menu-item" aria-checked="${on}" data-testid="${id}">${label}</button>`;

/** 地図の箱 (`.c-map`) の HTML */
export function mapBox(about = "/?about=1"): string {
  const body = src.slice(src.indexOf('<div class="c-map"'));
  return body
    .replace(/@\{([^}]*)\}/g, (_, calls: string) =>
      [...calls.matchAll(/Item\("([^"]+)", "([^"]+)"(, true)?\)/g)]
        .map((m) => item(m[1] ?? "", m[2] ?? "", m[3] !== undefined))
        .join(""),
    )
    .replace(/@Icons\.Svg\("[^"]+"\)/g, "<svg></svg>")
    .replace("@about", about)
    .replace(/@\("([^"]*)"\)/g, "$1");
}
