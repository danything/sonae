// 画面の値 (view) の golden。Store の golden (store.json) の読み出しを材料に、TS の format・view・model で
// 一覧の行と数を作る (view-lib.ts)。.NET の試験 (ViewGoldenTests.cs) が同じ材料を Views.Of に通して比べる
import { view, viewCases } from "./view-lib.ts";
import { writeGolden } from "./write.ts";

const out: Record<string, unknown> = {};
for (const [name, c] of Object.entries(viewCases()))
  out[name] = { input: c, view: view(c) };
writeGolden("view", out);
