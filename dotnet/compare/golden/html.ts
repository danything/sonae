// 画面の HTML の golden。Bun 版の部品 (.svelte) を svelte/server の render で描く (view.ts と同じ場合と材料)。
// .NET の試験 (SliceGoldenTests.cs) が同じ値で RazorSlice を描き、両方を同じ正規化 (HtmlNormal.cs) に通して比べる。
// 名前は "<部品>/<場合>#<鍵>"。部品を足すときは、ここに描き方を足す
import { plugin } from "bun";
import { loadNodeIcon } from "@iconify/utils/lib/loader/node-loader";
import { compile, compileModule } from "svelte/compiler";
import { render } from "svelte/server";

import {
  detailCases,
  detailName,
  detailProps,
  synthetic,
} from "./detail-lib.ts";
import { timeline, viewCases } from "./view-lib.ts";
import { writeGolden } from "./write.ts";

// .svelte を読めるようにする (サーバー向けに compile。CSS は描かない)。部品が読む .svelte.ts (runes) と、
// unplugin-icons の `~icons/lucide/*` (同じ形の svg の部品を作る)、CSS だけの import (空にする) も
const ts = new Bun.Transpiler({ loader: "ts" });
plugin({
  name: "svelte",
  setup(build) {
    build.onResolve({ filter: /^~icons\// }, ({ path }) => ({
      path: path.slice("~icons/".length),
      namespace: "icon",
    }));
    build.onLoad({ filter: /.*/, namespace: "icon" }, async ({ path }) => {
      const [set = "", name = ""] = path.split("/");
      // unplugin-icons (compiler: "svelte") の SvelteCompiler と同じ形
      const svg =
        (await loadNodeIcon(set, name, { addXmlNs: false, scale: 1.2 })) ?? "";
      const open = svg.indexOf(">", svg.indexOf("<svg "));
      const close = svg.lastIndexOf("</svg");
      const sfc = `<script>const{...p}=$props()</script>${svg.slice(0, open)} {...p}>${svg.slice(open + 1, close)}${svg.slice(close)}`;
      return {
        contents: compile(sfc, {
          filename: `${path}.svelte`,
          generate: "server",
        }).js.code,
        loader: "js",
      };
    });
    build.onLoad({ filter: /\.css$/ }, () => ({ contents: "", loader: "js" }));
    build.onLoad({ filter: /\.svelte\.ts$/ }, async ({ path }) => ({
      contents: compileModule(ts.transformSync(await Bun.file(path).text()), {
        filename: path,
        generate: "server",
      }).js.code,
      loader: "js",
    }));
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
const { default: Detail } = await import("./Detail.svelte");

const out: Record<string, string> = {};
for (const [name, c] of Object.entries(viewCases()))
  for (const g of timeline(c))
    for (const r of g.rows)
      out[`row/${name}#${r.key}`] = render(RowItem, { props: { r } }).body;
// 詳しい内容 (帯と、選んだ種類の部品)。名前は "detail/<Store の golden>|<query>" (いま出ている緊急地震速報の形は後ろに "|active")
for (const c of detailCases())
  out[`detail/${detailName(c)}`] = render(Detail, {
    props: { d: detailProps(c) },
  }).body;
writeGolden("html", out);
writeGolden("detail-input", synthetic());
