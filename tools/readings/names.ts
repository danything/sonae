/**
 * 読み上げに出る地名と、気象庁のコード表の「ふりがな」の表 `tools/readings/names.tsv` を作る。
 * tools/areas/build-weather.sh から呼ぶ (ふだんは使わず、エンジンの読みと比べる tools/readings/check.ts が読む)。
 *
 * 出力の列: 種別・コード・名前・ふりがな。同じ名前と読みの組は、種別ごとに 1 行にまとめる
 */

import { readFileSync, writeFileSync } from "node:fs";

import { sheetRows } from "../areas/xlsx.ts";
import { readZip, type ZipEntry } from "../areas/zip.ts";

const [codeZip, out] = process.argv.slice(2);
if (!codeZip || !out)
  throw new Error("コード表の zip と、出す所を渡してください");

const zip = readZip(readFileSync(codeZip));
const book = (match: (e: ZipEntry) => boolean) => {
  const e = zip.find(match);
  if (!e) throw new Error("コード表に、読むはずの xlsx がありません");
  return readZip(e.data());
};
const city = book((e) =>
  e.name.includes("AreaInformationCity-AreaForecastLocalM"),
);
// 地震火山関連コード表は名前が Shift_JIS なので、中のシート (津波予報区の 31) で見分ける
const quake = book(
  (e) =>
    e.name.endsWith(".xlsx") &&
    readZip(e.data()).some(
      (x) =>
        x.name === "xl/workbook.xml" &&
        /<sheet [^>]*name="31"/.test(x.data().toString("utf8")),
    ),
);

const sources: [string, Record<string, string>[], [string, string, string]][] =
  [
    [
      "市町村等",
      sheetRows(city, "AreaInformationCity").filter((r) => r.F === "1"),
      ["A", "C", "D"],
    ],
    [
      "府県予報区・細分区域",
      sheetRows(city, "AreaForecastLocalM（コード表）"),
      ["A", "B", "C"],
    ],
    ["緊急地震速報の地方", sheetRows(quake, "21"), ["A", "B", "C"]],
    ["緊急地震速報の府県予報区", sheetRows(quake, "22"), ["A", "B", "C"]],
    ["地震情報の細分区域", sheetRows(quake, "24"), ["A", "B", "C"]],
    ["津波予報区", sheetRows(quake, "31"), ["A", "B", "C"]],
    // シートの名前の後ろに空白が付いている
    ["火山", sheetRows(quake, "82 "), ["A", "B", "C"]],
  ];

const lines: string[] = [];
for (const [kind, rows, [code, name, kana]] of sources) {
  const seen = new Set<string>();
  for (const r of rows) {
    const n = r[name]?.trim();
    const k = r[kana]?.replace(/\s/g, "").normalize("NFC");
    if (!/^\d+$/.test(r[code] ?? "") || !n || !k || seen.has(`${n}\t${k}`))
      continue;
    seen.add(`${n}\t${k}`);
    lines.push([kind, r[code], n, k].join("\t"));
  }
  if (seen.size === 0) throw new Error(`コード表から ${kind} が読めません`);
  console.log(`${kind}: ${seen.size} 件`);
}
writeFileSync(out, `${lines.join("\n")}\n`);
