// Bun 版の読み手の出力を golden にして書く (.NET 版の試験が同じ入力で比べる。dotnet/tests/Sonae.Tests/Golden.cs)
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const ROOT = join(import.meta.dir, "..", "..", "..");
const OUT = join(ROOT, "dotnet", "tests", "Sonae.Tests", "Golden");

/** tests/fixtures の下のファイル */
export const fixture = (path: string) =>
  readFileSync(join(ROOT, "tests", "fixtures", path), "utf8");

/** { 名前: 出力 } を Golden/<組>.json に書く。undefined は JSON.stringify と同じく書かない */
export function writeGolden(group: string, cases: Record<string, unknown>) {
  mkdirSync(OUT, { recursive: true });
  const file = join(OUT, `${group}.json`);
  writeFileSync(file, `${JSON.stringify(cases)}\n`);
  // リポジトリの整形 (bun fmt --check) に合わせる
  Bun.spawnSync(["bun", "fmt", file]);
  console.log(`${group}: ${Object.keys(cases).length} 件`);
}
