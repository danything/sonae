// 画面の HTML の golden。Bun 版の部品 (.svelte) を svelte/server の render で描く (view.ts と同じ場合と材料)。
// .NET の試験 (SliceGoldenTests.cs) が同じ値で RazorSlice を描き、両方を同じ正規化 (HtmlNormal.cs) に通して比べる。
// 名前は "<部品>/<場合>#<鍵>"。部品を足すときは、ここに描き方を足す
import { plugin } from "bun";
import { compile } from "svelte/compiler";
import { render } from "svelte/server";

import lucide from "@iconify-json/lucide/icons.json" with { type: "json" };

import { iconOf } from "../../../src/web/gen-icons.ts";
import { listInputs } from "./list-lib.ts";
import { timeline, view, viewCases } from "./view-lib.ts";
import { writeGolden } from "./write.ts";

// .svelte を読めるようにする (サーバー向けに compile。CSS は描かない)。アイコン (~icons/lucide/*) は unplugin-icons の
// svelte の形 (`<svg viewBox width height {...props}>`) を同じ表 (gen-icons.ts の iconOf) から作る
plugin({
  name: "svelte",
  setup(build) {
    build.onResolve({ filter: /^~icons\/lucide\// }, ({ path }) => ({
      path: path.slice("~icons/lucide/".length),
      namespace: "icons",
    }));
    build.onLoad({ filter: /.*/, namespace: "icons" }, ({ path }) => {
      const { body, viewBox } = iconOf(lucide, path);
      const source = `<script>const{...p}=$props()</script><svg viewBox="${viewBox}" width="1.2em" height="1.2em" {...p}>${body}</svg>`;
      return {
        contents: compile(source, { generate: "server", css: "external" }).js
          .code,
        loader: "js",
      };
    });
    build.onLoad({ filter: /\.css$/ }, () => ({ contents: "", loader: "js" }));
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
const { default: ListCol } = await import("./ListCol.svelte");
const { default: Calendar } =
  await import("../../../src/lib/components/Calendar.svelte");

const out: Record<string, string> = {};
for (const [name, c] of Object.entries(viewCases()))
  for (const g of timeline(c))
    for (const r of g.rows)
      out[`row/${name}#${r.key}`] = render(RowItem, { props: { r } }).body;
// 一覧の列 (選んでいない場合) と、カレンダー (選んだ場合も。選んだ日の月を開く)
for (const [name, c] of Object.entries(viewCases())) {
  const l = listInputs(c);
  if (!l.selected)
    out[`list/${name}`] = render(ListCol, {
      props: { l, counts: view(c).counts },
    }).body;
  out[`calendar/${name}`] = render(Calendar, {
    props: {
      marks: l.marks,
      today: l.today,
      pinned: l.pinnedDay,
      onpick: () => {},
    },
  }).body;
}
writeGolden("html", out);
