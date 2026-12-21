/**
 * `bun tools/traveltime/build.ts <tjma2001.zip> <SHA-256> <書く先>`: 気象庁の JMA2001 走時表を、地図の画面が読む JSON にする
 * (tools/traveltime/build.sh から呼ぶ)。
 *
 * 元の 1 行は「P <P 波の走時> S <S 波の走時> <深さ km> <震央距離 km>」。深さ 0〜700 km・震央距離 0〜2000 km の格子
 * (気象庁のページの刻み) が、深さごとに距離の順に並ぶ。格子に欠けがあれば止める (画面は格子がそろっている前提で引く)。
 */
import { readZip } from "../areas/zip.ts";

/** 画面が読む形 (`#lib/map/waves.ts` の `TravelTable`) */
interface Out {
  depths: number[];
  dists: number[];
  /** p[深さの番号][距離の番号] = P 波の走時 (秒) */
  p: number[][];
  s: number[][];
}

export function parseTable(text: string): Out {
  const rows: [number, number, number, number][] = [];
  for (const line of text.split("\n")) {
    if (!line.trim()) continue;
    const m = /^P\s+([\d.]+)\s+S\s+([\d.]+)\s+(\d+)\s+(\d+)\s*$/.exec(line);
    if (!m) throw new Error(`読めない行: ${line}`);
    rows.push([Number(m[1]), Number(m[2]), Number(m[3]), Number(m[4])]);
  }
  const depths = [...new Set(rows.map((r) => r[2]))].sort((a, b) => a - b);
  const dists = [...new Set(rows.map((r) => r[3]))].sort((a, b) => a - b);
  const di = new Map(depths.map((d, i) => [d, i]));
  const xi = new Map(dists.map((x, i) => [x, i]));
  const p = depths.map(() => dists.map(() => Number.NaN));
  const s = depths.map(() => dists.map(() => Number.NaN));
  const round = (t: number) => Math.round(t * 10) / 10;
  for (const [tp, ts, d, x] of rows) {
    const i = di.get(d) ?? -1;
    const j = xi.get(x) ?? -1;
    p[i]![j] = round(tp);
    s[i]![j] = round(ts);
  }
  if ([...p, ...s].some((r) => r.some((t) => Number.isNaN(t))))
    throw new Error("格子に欠けがあります");
  return { depths, dists, p, s };
}

if (import.meta.main) {
  const [zip, want, out] = process.argv.slice(2);
  if (!zip || !want || !out)
    throw new Error("zip と SHA-256 と書く先を渡してください");
  const buf = Buffer.from(await Bun.file(zip).bytes());
  const got = new Bun.CryptoHasher("sha256").update(buf).digest("hex");
  if (got !== want) throw new Error(`SHA-256 が違います: ${got}`);
  const entry = readZip(buf).find((e) => e.name === "tjma2001");
  if (!entry) throw new Error("zip に tjma2001 がありません");
  const t = parseTable(entry.data().toString("latin1"));
  await Bun.write(out, JSON.stringify(t));
  console.log(`深さ ${t.depths.length} 段・距離 ${t.dists.length} 段`);
}
