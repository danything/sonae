// 画面の値 (view) の golden。Store の golden (store.json) の読み出しを材料に、TS の format・view・model で
// 一覧の行と数 (view-lib.ts) と一覧の列の分 (list-lib.ts) を作る。.NET の試験 (ViewGoldenTests.cs) が同じ材料を Views.Of に通して比べる
import { listView } from "./list-lib.ts";
import { view, viewCases } from "./view-lib.ts";
import { writeGolden } from "./write.ts";

const out: Record<string, unknown> = {};
for (const [name, c] of Object.entries(viewCases()))
  out[name] = { input: c, view: { ...view(c), ...listView(c) } };
writeGolden("view", out);
