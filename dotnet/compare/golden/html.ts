// 画面の HTML の golden。Bun 版の部品 (.svelte) を svelte/server の render で描く (view.ts と同じ場合と材料)。
// .NET の試験 (SliceGoldenTests.cs) が同じ値で RazorSlice を描き、両方を同じ正規化 (HtmlNormal.cs) に通して比べる。
// 名前は "<部品>/<場合>#<鍵>"。部品を足すときは、ここに描き方を足す
import { plugin } from "bun";
import { compile } from "svelte/compiler";
import { render } from "svelte/server";

import { timeline, viewCases } from "./view-lib.ts";
import { writeGolden } from "./write.ts";

// .svelte を読めるようにする (サーバー向けに compile。CSS は描かない)
plugin({
  name: "svelte",
  setup(build) {
    build.onLoad({ filter: /\.svelte$/ }, async ({ path }) => ({
      contents: compile(await Bun.file(path).text(), {
        filename: path,
        generate: "server",
        css: "external",
      }).js.code,
      loader: "js",
    }));
  },
});
const { default: RowItem } = await import("./RowItem.svelte");

const out: Record<string, string> = {};
for (const [name, c] of Object.entries(viewCases()))
  for (const g of timeline(c))
    for (const r of g.rows)
      out[`row/${name}#${r.key}`] = render(RowItem, { props: { r } }).body;
writeGolden("html", out);
