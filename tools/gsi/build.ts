/**
 * 地理院地図Vector (国土地理院最適化ベクトルタイル) の注記の層とスプライトを、sonae が自分で配る形にする
 * (docs/map.md)。コンテナの中で動かす:
 *
 *   wslc run --rm -v "$PWD:/w" -w /w oven/bun:1.4.5-slim bun tools/gsi/build.ts
 *
 * - 元は国土地理院が公開しているスタイル (https://github.com/gsi-cyberjapan/optimal_bvmap の
 *   style/std.json) とスプライト。国土地理院コンテンツ利用規約 (公共データ利用規約 第 1.0 版) で、出典を書けば使える
 * - 注記 (Anno) の層だけを取り出す。道路は sonae の写真の上で読める色で自分で描く (`src/lib/map/style.ts`)
 * - 字体 (glyphs) は読まない。text-font を端末の字体に替え、MapLibre が端末の中で字を描く (外から字体を読まない)
 * - 写真の上で読めるよう、字は白、縁を黒く太くする
 */

import { TEXT_FONT } from "#lib/map/font.ts";

import { fetchBytes } from "../areas/fetch.ts";

const BASE = "https://gsi-cyberjapan.github.io/optimal_bvmap/";
const OUT = "static/map/gsi";

type Layer = {
  id: string;
  source?: string;
  "source-layer"?: string;
  layout?: Record<string, unknown>;
  paint?: Record<string, unknown>;
};

// 取るのは tools/areas/fetch.ts (1 回 60 秒・10 MB まで。試し直し方もそこに書いてある)
const get = (path: string) =>
  fetchBytes(`${BASE}${path}`, { seconds: 60, maxMB: 10 });
const style = JSON.parse(
  new TextDecoder().decode(await get("style/std.json")),
) as {
  layers: Layer[];
};
const anno = style.layers
  .filter((l) => l["source-layer"] === "Anno")
  .map((l) => ({
    ...l,
    id: `gsi-${l.id}`,
    source: "gsi",
    layout: { ...l.layout, "text-font": TEXT_FONT },
    paint: {
      ...l.paint,
      "text-color": "#ffffff",
      "text-halo-color": "rgba(0,0,0,0.85)",
      "text-halo-width": 1.6,
    },
  }));
if (anno.length === 0)
  throw new Error("注記の層がありません (std.json の形式が変わった)");
await Bun.write(`${OUT}/anno.json`, `${JSON.stringify(anno)}\n`);

for (const name of ["std.json", "std.png", "std@2x.json", "std@2x.png"]) {
  await Bun.write(`${OUT}/sprite/${name}`, await get(`sprite/${name}`));
}
console.log(`注記の層 ${anno.length} とスプライトを ${OUT} に書きました`);
