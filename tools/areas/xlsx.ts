/**
 * 気象庁のコード表 (xlsx) のシートを読む小さな道具 (tools/areas/cities.ts と tools/stations/build.ts で使う)。
 * xlsx は zip なので `zip.ts` で開き、共有文字列 (sharedStrings.xml) とシートの XML を正規表現で読む。
 * 振り仮名 (rPh) は外し、本文の字だけをつなぐ。
 */

import type { ZipEntry } from "./zip.ts";

const unescape = (s: string) =>
  s
    .replaceAll("&lt;", "<")
    .replaceAll("&gt;", ">")
    .replaceAll("&quot;", '"')
    .replaceAll("&apos;", "'")
    .replaceAll("&amp;", "&");

/**
 * シートの行を、列の字 (A・B…) から値への表にして返す。`sheet` はシートのタブの名前
 * (コード表の「24」など)。`xl/workbook.xml` と `xl/_rels/workbook.xml.rels` からシートのファイルを引く
 */
export function sheetRows(
  entries: ZipEntry[],
  sheet: string,
): Record<string, string>[] {
  const text = (name: string) => {
    const e = entries.find((x) => x.name === name);
    if (!e) throw new Error(`xlsx に ${name} がありません`);
    return e.data().toString("utf8");
  };
  const name = sheet.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  const rid = new RegExp(`<sheet name="${name}"[^>]*r:id="([^"]+)"`).exec(
    text("xl/workbook.xml"),
  )?.[1];
  const target = rid
    ? new RegExp(`Id="${rid}"[^>]*Target="([^"]+)"`).exec(
        text("xl/_rels/workbook.xml.rels"),
      )?.[1]
    : undefined;
  if (!target) throw new Error(`シート「${sheet}」がありません`);
  const strings = [
    ...text("xl/sharedStrings.xml").matchAll(/<si>([\s\S]*?)<\/si>/g),
  ].map((m) =>
    unescape(
      [
        ...(m[1] ?? "")
          .replace(/<rPh[\s\S]*?<\/rPh>/g, "")
          .matchAll(/<t[^>]*>([\s\S]*?)<\/t>/g),
      ]
        .map((t) => t[1])
        .join(""),
    ),
  );
  const rows: Record<string, string>[] = [];
  for (const r of text(`xl/${target.replace(/^\/?xl\//, "")}`).matchAll(
    /<row [^>]*>([\s\S]*?)<\/row>/g,
  )) {
    const cells: Record<string, string> = {};
    for (const c of (r[1] ?? "").matchAll(
      /<c r="([A-Z]+)\d+"([^>]*?)(?:\/>|>([\s\S]*?)<\/c>)/g,
    )) {
      const v = /<v>([\s\S]*?)<\/v>/.exec(c[3] ?? "")?.[1];
      if (v === undefined || !c[1]) continue;
      cells[c[1]] = /t="s"/.test(c[2] ?? "")
        ? (strings[Number(v)] ?? "")
        : unescape(v);
    }
    rows.push(cells);
  }
  return rows;
}
