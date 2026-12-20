// 画面の HTML の golden。Bun 版の部品 (.svelte) を svelte/server の render で描く (view.ts と同じ場合と材料)。
// .NET の試験 (SliceGoldenTests.cs) が同じ値で RazorSlice を描き、両方を同じ正規化 (HtmlNormal.cs) に通して比べる。
// 名前は "<部品>/<場合>#<鍵>"。部品を足すときは、ここに描き方を足す
import lucide from "@iconify-json/lucide/icons.json" with { type: "json" };
import { plugin } from "bun";
import { compile, compileModule } from "svelte/compiler";
import { render } from "svelte/server";

import { iconOf } from "../../../src/web/gen-icons.ts";
import { timeline, view, viewCases } from "./view-lib.ts";
import { writeGolden } from "./write.ts";

// .svelte と .svelte.ts を読めるようにする (サーバー向けに compile。CSS は描かない)。
// アイコン (~icons/lucide/*) は unplugin-icons の svelte の形 (<svg {...props}>) を作る
const ts = new Bun.Transpiler({ loader: "ts" });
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
    build.onLoad({ filter: /\.svelte\.ts$/ }, async ({ path }) => ({
      contents: compileModule(ts.transformSync(await Bun.file(path).text()), {
        filename: path,
        generate: "server",
      }).js.code,
      loader: "js",
    }));
    build.onResolve({ filter: /^~icons\/lucide\// }, ({ path }) => ({
      path: path.slice("~icons/lucide/".length),
      namespace: "icon",
    }));
    build.onLoad({ filter: /.*/, namespace: "icon" }, ({ path }) => {
      const { body, viewBox } = iconOf(
        lucide as Parameters<typeof iconOf>[0],
        path,
      );
      const source = `<script>let props = $props();</script><svg viewBox=${JSON.stringify(viewBox)} width="1.2em" height="1.2em" {...props}>{@html ${JSON.stringify(body)}}</svg>`;
      return {
        contents: compile(source, {
          filename: `${path}.svelte`,
          generate: "server",
        }).js.code,
        loader: "js",
      };
    });
  },
});
const { default: RowItem } = await import("./RowItem.svelte");
const { default: Dock } = await import("./Dock.svelte");
const { default: Tabbar } = await import("./Tabbar.svelte");
const { default: SearchField } =
  await import("../../../src/lib/components/SearchField.svelte");
const { default: AboutDialog } =
  await import("../../../src/lib/components/AboutDialog.svelte");

const out: Record<string, string> = {};
const cases = viewCases();
for (const [name, c] of Object.entries(cases))
  for (const g of timeline(c))
    for (const r of g.rows)
      out[`row/${name}#${r.key}`] = render(RowItem, { props: { r } }).body;

// ヘッダー・dock・下のタブ・「出典と注意」(ヘッダーと dock と about の組)
out["search/h"] = render(SearchField, {
  props: { value: "", onplace: () => {} },
}).body;
const USERS = {
  none: null,
  trusted: { subject: "trusted-network", name: "家のネットワーク" },
  oidc: { subject: "u1", name: "山田" },
};
for (const [name, c] of Object.entries(cases)) {
  const v = view(c);
  const pin = v.dockPin && {
    href: v.dockPin.href,
    label: v.dockPin.label,
    red: v.dockPin.class.includes("eew-warning"),
  };
  out[`dock/${name}`] = render(Dock, {
    props: { tab: v.tab, counts: v.counts, pin },
  }).body;
  out[`tabbar/${name}`] = render(Tabbar, {
    props: { tab: v.tab, user: USERS.trusted, aboutHref: v.aboutHref },
  }).body;
}
for (const [user, u] of Object.entries(USERS))
  out[`tabbar/user-${user}`] = render(Tabbar, {
    props: { tab: "map", user: u, aboutHref: "/?about=1" },
  }).body;
for (const name of ["jma-all", "jma-all@status"]) {
  const c = cases[name]!;
  out[`about/${name}`] = render(AboutDialog, {
    props: {
      open: false,
      onclose: () => {},
      connected: false,
      statuses: c.statuses ?? [],
      relay: c.relay ?? [],
    },
  }).body;
}
writeGolden("html", out);
