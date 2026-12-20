// 画面の HTML の golden。Bun 版の部品 (.svelte) を svelte/server の render で描く (view.ts と同じ場合と材料)。
// .NET の試験 (SliceGoldenTests.cs) が同じ値で RazorSlice を描き、両方を同じ正規化 (HtmlNormal.cs) に通して比べる。
// 名前は "<部品>/<場合>#<鍵>"。部品を足すときは、ここに描き方を足す
import { readFileSync } from "node:fs";
import { join } from "node:path";

import { plugin } from "bun";
import { compile, compileModule } from "svelte/compiler";
import { render } from "svelte/server";

import lucide from "@iconify-json/lucide/icons.json" with { type: "json" };

import { iconOf } from "../../../src/web/gen-icons.ts";
import {
  detailCases,
  detailName,
  detailProps,
  synthetic,
  typhoonProbCases,
} from "./detail-lib.ts";
import { listInputs, listView } from "./list-lib.ts";
import { timeline, view, viewCases } from "./view-lib.ts";
import { writeGolden } from "./write.ts";

// .svelte を読めるようにする (サーバー向けに compile。CSS は描かない)。アイコン (~icons/lucide/*) は unplugin-icons の
// svelte の形 (`<svg viewBox width height {...props}>`) を同じ表 (gen-icons.ts の iconOf) から作る。.svelte.ts (runes の入った TS) も読む
const ts = new Bun.Transpiler({ loader: "ts" });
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
const { default: ListCol } = await import("./ListCol.svelte");
const { default: Calendar } =
  await import("../../../src/lib/components/Calendar.svelte");
const { default: Detail } = await import("./Detail.svelte");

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

// ヘッダー・dock・下のタブ・「出典と注意」(ヘッダーと dock と about の組)
const { default: Dock } = await import("./Dock.svelte");
const { default: Tabbar } = await import("./Tabbar.svelte");
const { default: SearchField } =
  await import("../../../src/lib/components/SearchField.svelte");
const { default: AboutDialog } =
  await import("../../../src/lib/components/AboutDialog.svelte");
out["search/h"] = render(SearchField, {
  props: { value: "", onplace: () => {} },
}).body;
const USERS = {
  none: null,
  trusted: { subject: "trusted-network", name: "家のネットワーク" },
  oidc: { subject: "u1", name: "山田" },
};
const cases = viewCases();
for (const [name, c] of Object.entries(cases)) {
  const v = { ...view(c), ...listView(c) };
  const pin = v.dockPin && { ...v.dockPin, red: v.dockPin.red ?? false };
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
// 詳しい内容 (帯と、選んだ種類の部品)。名前は "detail/<Store の golden>|<query>" (いま出ている緊急地震速報の形は後ろに "|active")
for (const c of detailCases())
  out[`detail/${detailName(c)}`] = render(Detail, {
    props: { d: detailProps(c) },
  }).body;
// 住んでいる地域が暴風域に入る確率の節 (読み込んだ後の形)。名前は "typhoon-prob/<材料>|<一連の番号>|<home>"
const { default: TyphoonProb } = await import("./TyphoonProb.svelte");
const cities = JSON.parse(
  readFileSync(
    join(import.meta.dir, "..", "..", "..", "static", "areas", "cities.json"),
    "utf8",
  ),
) as Record<string, string[]>;
const input = { ...synthetic() } as Record<
  string,
  ReturnType<typeof synthetic>[string]
>;
const storeJson = JSON.parse(
  readFileSync(
    join(
      import.meta.dir,
      "..",
      "..",
      "tests",
      "Sonae.Tests",
      "Golden",
      "store.json",
    ),
    "utf8",
  ),
) as typeof input;
for (const name of typhoonProbCases()) {
  const [st, series, home] = name.split("|") as [string, string, string];
  const r = (input[st] ?? storeJson[st])!.reads;
  const w = r.weatherInfos.find((x) => x.series === series)!;
  const [code, , , homeName] = home.split(",");
  out[`typhoon-prob/${name}`] = render(TyphoonProb, {
    props: {
      w,
      home: home ? { name: homeName ?? "" } : null,
      prob:
        (r.typhoonProbabilities ?? []).find((x) => x?.series === series) ??
        null,
      area: (code && cities[code]?.[4]) || null,
    },
  }).body;
}
writeGolden("html", out);
writeGolden("detail-input", synthetic());
