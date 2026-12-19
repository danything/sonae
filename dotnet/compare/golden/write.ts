// Bun 版の読み手の出力を golden にして書く (.NET 版の試験が同じ入力で比べる。dotnet/tests/Sonae.Tests/Golden.cs)
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const ROOT = join(import.meta.dir, "..", "..", "..");
const OUT = join(ROOT, "dotnet", "tests", "Sonae.Tests", "Golden");

/** tests/fixtures の下のファイル */
export const fixture = (path: string) => readFileSync(join(ROOT, "tests", "fixtures", path), "utf8");

/** { 名前: 出力 } を Golden/<組>.json に書く。undefined は JSON.stringify と同じく書かない */
export function writeGolden(group: string, cases: Record<string, unknown>) {
  mkdirSync(OUT, { recursive: true });
  writeFileSync(join(OUT, `${group}.json`), `${JSON.stringify(cases, null, 1)}\n`);
  console.log(`${group}: ${Object.keys(cases).length} 件`);
}
