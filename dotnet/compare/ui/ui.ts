// 画面の突き合わせ。A (Bun 版) と B (.NET 版) を同じ条件の Chromium で開き、スクリーンショット (pixelmatch)・DOM・
// ariaSnapshot・data-testid の要素の computed style を比べる。違いは <出力>/summary.txt と差分の画像に出す。
// Playwright の公式のコンテナの Node で動かす (型は書くが、Node がそのまま読める形だけ使う)。
//
//   node ui.ts <A の URL> <B の URL> <cases.json> <出力のディレクトリ>
//
// 揺れを消すためにすること:
// - 時刻を止める (clock.install と setFixedTime。止める時刻は prepare.ts が DB から決める)。タイムゾーンと言語も固定
// - 動きを減らす設定 (reducedMotion) と、撮るときの animations: "disabled"・caret: "hide"
// - 自分のオリジンの外へは出さない (地図のタイルなど。page.route で断る)
// - 地図の canvas・強震モニタの画像・MASK に足したものは隠して撮り、サーバーの「いま」に頼る時刻は数字を 0 にする
// - 撮る前に、要求が 1.5 秒静かになり DOM が 1.2 秒変わらなくなるまで待つ (SSE はつないだままなので networkidle は使わない)
// - 「DOMContentLoaded の時点」は、本文の読み込みが終わり (readyState が loading でない)、CSS とフォントがそろい、
//   スクリプトはまだ動かない時点。スクリプトの要求を止めておき、撮ってから通す (タイミングで揺れないように)
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import {
  chromium,
  type BrowserContext,
  type Page,
  type Route,
} from "playwright";
import pixelmatch from "pixelmatch";
import pngjs from "pngjs";

const { PNG } = pngjs;
const [baseA, baseB, casesFile, out] = process.argv.slice(2);
if (!baseA || !baseB || !casesFile || !out) {
  console.error("usage: node ui.ts <A> <B> <cases.json> <out>");
  process.exit(2);
}
mkdirSync(out, { recursive: true });

interface Cases {
  now: string;
  ids: Record<string, string | null>;
}
const cases = JSON.parse(readFileSync(casesFile, "utf8")) as Cases;
const NOW = Date.parse(cases.now);
// 一部だけ走らせる (名前に含む字。例: ONLY=desktop-light)
const ONLY = process.env.ONLY ?? "";
// SAVE=1 なら、同じでも A と B の画像を書く (撮れたものを目で確かめるとき)
const SAVE = !!process.env.SAVE;

/**
 * 隠して撮るもの (地図の canvas・強震モニタの画像)。MASK (カンマ区切り) で足せる。
 * Playwright の mask は窓の上にも塗るので使わず、撮るときだけ visibility: hidden にする (並びは変わらない)
 */
const HIDE = [
  "canvas",
  "[data-testid$='-figure'] img",
  ...(process.env.MASK ?? "").split(",").filter(Boolean),
];
const HIDE_CSS = `${HIDE.join(",")} { visibility: hidden !important; }`;
/**
 * サーバーの「いま」に頼る時刻 (中継の取得の時刻・強震モニタの画像の時刻)。A と B を起こした時刻で変わるので、
 * 撮る前に中の数字を 0 にする (画像・DOM・ariaSnapshot がそろって同じ扱いになる)
 */
const NOW_TEXT = [
  "[data-testid='relay-status'] dd",
  "[data-testid='kmoni-time']",
];
const zeroNow = (page: Page) =>
  page.evaluate((sels) => {
    for (const el of document.querySelectorAll(sels.join(","))) {
      const w = document.createTreeWalker(el, NodeFilter.SHOW_TEXT);
      for (let n = w.nextNode(); n; n = w.nextNode())
        n.textContent = (n.textContent ?? "").replace(/[0-9]/g, "0");
    }
  }, NOW_TEXT);
const shoot = (page: Page) =>
  page.screenshot({ animations: "disabled", caret: "hide", style: HIDE_CSS });

const VIEWPORTS = {
  desktop: { width: 1280, height: 800, mobile: false },
  mobile: { width: 390, height: 844, mobile: true },
} as const;
type Vp = keyof typeof VIEWPORTS;

/** 開く URL。id は prepare.ts が DB から選んだもの (無ければ飛ばして、一覧にそう出す) */
const enc = (v: string | null | undefined) =>
  v ? encodeURIComponent(v) : null;
const URLS: [string, string | null][] = [
  ["top", "/"],
  ["quake", enc(cases.ids.q) && `/?q=${enc(cases.ids.q)}`],
  ["tsunami", enc(cases.ids.t) && `/?t=${enc(cases.ids.t)}`],
  ["eew", enc(cases.ids.e) && `/?e=${enc(cases.ids.e)}`],
  [
    "eew-training",
    enc(cases.ids.eTraining) && `/?e=${enc(cases.ids.eTraining)}`,
  ],
  ["volcano", enc(cases.ids.v) && `/?v=${enc(cases.ids.v)}`],
  ["weather-office", enc(cases.ids.wOffice) && `/?w=${enc(cases.ids.wOffice)}`],
  ["weather-info", enc(cases.ids.w) && `/?w=${enc(cases.ids.w)}`],
  ["info", enc(cases.ids.i) && `/?i=${enc(cases.ids.i)}`],
  ["foreign", enc(cases.ids.f) && `/?f=${enc(cases.ids.f)}`],
  ["about", "/?about=1"],
  ["missing", "/?q=no-such-quake"],
];

/** `/` で開いた状態。見えている 1 つ目を押す (チップと検索の欄は広い形とスマホの形で 2 つある) */
const vis = (p: Page, sel: string) =>
  p.locator(`${sel} >> visible=true`).first();
const STATES: {
  name: string;
  only?: Vp;
  act: (p: Page, vp: Vp) => Promise<void>;
}[] = [
  {
    name: "menu",
    act: (p, vp) =>
      vis(
        p,
        `[data-testid='${vp === "mobile" ? "tab-more" : "user-menu"}']`,
      ).click(),
  },
  {
    name: "push",
    act: (p, vp) =>
      vis(
        p,
        `[data-testid='${vp === "mobile" ? "tab-push" : "push-open"}']`,
      ).click(),
  },
  {
    name: "kmoni",
    act: async (p, vp) => {
      if (vp === "mobile") return vis(p, "[data-testid='tab-kmoni']").click();
      await vis(p, "[data-testid='user-menu']").click();
      await vis(p, "[data-testid='kmoni']").click();
    },
  },
  {
    name: "search",
    act: async (p, vp) => {
      if (vp === "mobile") await vis(p, "[data-testid='tab-list']").click();
      await vis(p, "[data-search-field]").fill("東京");
    },
  },
  {
    name: "chip",
    act: async (p, vp) => {
      if (vp === "mobile") await vis(p, "[data-testid='tab-list']").click();
      await vis(p, "[data-testid='filter-quake']").click();
    },
  },
  {
    name: "tab-list",
    only: "mobile",
    act: (p) => vis(p, "[data-testid='tab-list']").click(),
  },
];

interface Shot {
  png: Buffer;
  dom: string;
  aria: string;
  style: string;
}

async function context(
  vp: Vp,
  scheme: "light" | "dark",
  base: string,
): Promise<BrowserContext> {
  const v = VIEWPORTS[vp];
  const ctx = await browser.newContext({
    viewport: { width: v.width, height: v.height },
    deviceScaleFactor: 1,
    isMobile: v.mobile,
    hasTouch: v.mobile,
    colorScheme: scheme,
    reducedMotion: "reduce",
    locale: "ja-JP",
    timezoneId: "Asia/Tokyo",
    serviceWorkers: "block",
  });
  const origin = new URL(base).origin;
  await ctx.route("**/*", (r) =>
    new URL(r.request().url()).origin === origin
      ? r.fallback()
      : r.abort("blockedbyclient"),
  );
  return ctx;
}

/**
 * 要求が静かか: 終わっていないものが無く、最後の要求から 1.5 秒たった (SSE は閉じないので数えない)。
 * 強震モニタは読めないと 1 秒ごとに 5 回まで読み直してから「読めていません」を出すので、DOM だけ見ると途中で撮ってしまう
 */
function track(page: Page): () => boolean {
  const open = new Set<unknown>();
  let last = Date.now();
  page.on("request", (r) => {
    if (r.resourceType() === "eventsource") return;
    open.add(r);
    last = Date.now();
  });
  page.on("requestfinished", (r) => open.delete(r));
  page.on("requestfailed", (r) => open.delete(r));
  return () => open.size === 0 && Date.now() - last >= 1_500;
}

/** 要求が静かになり、DOM が 1.2 秒 (0.3 秒ごとに 4 回) 変わらなくなるまで待つ。20 秒で諦める */
async function settle(page: Page, quiet: () => boolean) {
  await page.waitForLoadState("load").catch(() => {});
  await page.evaluate(() => document.fonts.ready.then(() => undefined));
  let prev = "";
  let same = 0;
  for (const deadline = Date.now() + 20_000; Date.now() < deadline;) {
    const now = await page.evaluate(() => document.body?.innerHTML ?? "");
    same = now === prev && quiet() ? same + 1 : 0;
    prev = now;
    if (same >= 4) return;
    await new Promise((r) => setTimeout(r, 300));
  }
}

/** 落ち着いた本文の正規化した姿。描き方の印 (コメント・Svelte の svelte-xxxx・.NET 版の c-<部品> のクラス・空白だけの字) を消し、属性とクラスを並べ替え、空白を詰める */
const domOf = (page: Page) =>
  page.evaluate(() => {
    const lines: string[] = [];
    const walk = (n: Node, d: number) => {
      if (n.nodeType === Node.TEXT_NODE) {
        const t = (n.textContent ?? "").replace(/\s+/g, " ").trim();
        if (t) lines.push(`${"  ".repeat(d)}"${t}"`);
        return;
      }
      if (!(n instanceof Element)) return;
      const tag = n.localName;
      if (tag === "script" || tag === "style" || tag === "noscript") return;
      const attrs: string[] = [];
      for (const a of n.attributes) {
        let v = a.value;
        if (a.name === "class") {
          v = v
            .split(/\s+/)
            .filter((c) => c && !/^(svelte-[a-z0-9]+|c-[a-z0-9-]+)$/.test(c))
            .sort()
            .join(" ");
          if (!v) continue;
        }
        attrs.push(`${a.name}="${v}"`);
      }
      // 打った字・選んだ値は属性に出ないので足す
      if (
        n instanceof HTMLInputElement ||
        n instanceof HTMLTextAreaElement ||
        n instanceof HTMLSelectElement
      )
        if (n.value) attrs.push(`:value="${n.value}"`);
      attrs.sort();
      lines.push(
        `${"  ".repeat(d)}<${tag}${attrs.length ? " " + attrs.join(" ") : ""}>`,
      );
      for (const c of n.childNodes) walk(c, d + 1);
    };
    walk(document.body, 0);
    return lines.join("\n");
  });

/** data-testid の要素 (見えているもの) の位置と computed style の主なもの */
const STYLE_PROPS = [
  "display",
  "position",
  "visibility",
  "opacity",
  "z-index",
  "box-sizing",
  "color",
  "background-color",
  "background-image",
  "border-top-width",
  "border-top-style",
  "border-top-color",
  "border-bottom-width",
  "border-bottom-color",
  "border-radius",
  "font-family",
  "font-size",
  "font-weight",
  "line-height",
  "letter-spacing",
  "text-align",
  "text-decoration-line",
  "white-space",
  "padding",
  "margin",
  "gap",
  "flex-direction",
  "align-items",
  "justify-content",
  "overflow",
  "box-shadow",
  "outline-style",
  "cursor",
  "transform",
];
const styleOf = (page: Page) =>
  page.evaluate((props) => {
    const seen = new Map<string, number>();
    const lines: string[] = [];
    for (const el of document.querySelectorAll<HTMLElement>("[data-testid]")) {
      const id = el.dataset.testid!;
      const i = seen.get(id) ?? 0;
      seen.set(id, i + 1);
      const r = el.getBoundingClientRect();
      if (r.width === 0 && r.height === 0) continue;
      const cs = getComputedStyle(el);
      const key = i ? `${id}#${i}` : id;
      lines.push(
        `${key} rect=${Math.round(r.x)},${Math.round(r.y)},${Math.round(r.width)}x${Math.round(r.height)}`,
      );
      for (const p of props)
        lines.push(`${key} ${p}=${cs.getPropertyValue(p)}`);
    }
    return lines.join("\n");
  }, STYLE_PROPS);

async function capture(page: Page): Promise<Shot> {
  await zeroNow(page);
  const png = await shoot(page);
  const [dom, aria, style] = await Promise.all([
    domOf(page),
    page.locator("body").ariaSnapshot(),
    styleOf(page),
  ]);
  return { png, dom, aria, style };
}

/** 1 つの場合を 1 つの側で開いて撮る。dcl なら、スクリプトが動く前にも撮る */
async function run(
  base: string,
  vp: Vp,
  scheme: "light" | "dark",
  path: string,
  act?: (p: Page, vp: Vp) => Promise<void>,
): Promise<{ dcl?: Buffer; shot: Shot }> {
  const ctx = await context(vp, scheme, base);
  try {
    const page = await ctx.newPage();
    const quiet = track(page);
    await page.clock.install({ time: NOW });
    await page.clock.setFixedTime(NOW);
    let dcl: Buffer | undefined;
    if (!act) {
      // スクリプトの要求を止めておく (本文の中の script も、読み込みは要求なので止まる)
      const held: Route[] = [];
      let hold = true;
      await page.route("**/*", (r) => {
        const t = r.request().resourceType();
        if (hold && (t === "script" || /\.m?js(\?|$)/.test(r.request().url())))
          held.push(r);
        else return r.fallback();
      });
      await page.goto(base + path, { waitUntil: "commit" });
      await page.waitForFunction(
        () =>
          document.readyState !== "loading" &&
          [
            ...document.querySelectorAll<HTMLLinkElement>(
              "link[rel=stylesheet]",
            ),
          ].every((l) => l.sheet),
      );
      await page.evaluate(() => document.fonts.ready.then(() => undefined));
      await zeroNow(page);
      dcl = await shoot(page);
      hold = false;
      await Promise.all(held.map((r) => r.fallback()));
    } else {
      await page.goto(base + path, { waitUntil: "domcontentloaded" });
    }
    await settle(page, quiet);
    if (act) {
      await act(page, vp);
      await settle(page, quiet);
    }
    return { dcl, shot: await capture(page) };
  } finally {
    await ctx.close();
  }
}

/** 2 つの PNG の違う画素の数。違えば差分の画像を書く */
function pixels(a: Buffer, b: Buffer, file: string): number {
  const x = PNG.sync.read(a);
  const y = PNG.sync.read(b);
  if (x.width !== y.width || x.height !== y.height) return -1;
  const diff = new PNG({ width: x.width, height: x.height });
  const n = pixelmatch(x.data, y.data, diff.data, x.width, x.height, {
    threshold: 0,
  });
  if (n > 0 || SAVE) {
    writeFileSync(`${file}.diff.png`, PNG.sync.write(diff));
    writeFileSync(`${file}.a.png`, a);
    writeFileSync(`${file}.b.png`, b);
  }
  return n;
}

/** 行の違い。共通の頭と尾を除いた真ん中を、短く出す (行の数と最初の 6 行ずつ) */
function lines(a: string, b: string, file: string): string | null {
  if (a === b) return null;
  const x = a.split("\n");
  const y = b.split("\n");
  let s = 0;
  while (s < x.length && s < y.length && x[s] === y[s]) s++;
  let e = 0;
  while (
    e < x.length - s &&
    e < y.length - s &&
    x[x.length - 1 - e] === y[y.length - 1 - e]
  )
    e++;
  const mx = x.slice(s, x.length - e);
  const my = y.slice(s, y.length - e);
  writeFileSync(`${file}.a.txt`, a);
  writeFileSync(`${file}.b.txt`, b);
  const cut = (l: string[]) =>
    l.slice(0, 6).map((t) => (t.length > 160 ? t.slice(0, 160) + "…" : t));
  return [
    `  ${s + 1} 行目から A ${mx.length} 行 / B ${my.length} 行`,
    ...cut(mx).map((t) => `  - ${t}`),
    ...cut(my).map((t) => `  + ${t}`),
  ].join("\n");
}

// 両方が起きるまで待つ
for (const base of [baseA, baseB])
  for (let i = 0; ; i++) {
    try {
      if ((await fetch(`${base}/health`)).ok) break;
    } catch {
      // 起きるまで待つ
    }
    if (i > 120) throw new Error(`${base} が起きません`);
    await new Promise((r) => setTimeout(r, 500));
  }

const browser = await chromium.launch({ args: ["--disable-dev-shm-usage"] });
const summary: string[] = [];
let total = 0;
let bad = 0;
const skipped = URLS.filter(([, p]) => !p).map(([n]) => n);
if (skipped.length)
  summary.push(`DB に無いので飛ばした URL: ${skipped.join(", ")}`);

for (const vp of Object.keys(VIEWPORTS) as Vp[])
  for (const scheme of ["light", "dark"] as const) {
    const todo: {
      name: string;
      path: string;
      act?: (p: Page, vp: Vp) => Promise<void>;
    }[] = [
      ...URLS.filter((u): u is [string, string] => !!u[1]).map(
        ([name, path]) => ({ name, path }),
      ),
      ...STATES.filter((s) => !s.only || s.only === vp).map((s) => ({
        name: `open-${s.name}`,
        path: "/",
        act: s.act,
      })),
    ];
    for (const t of todo) {
      const name = `${vp}-${scheme}-${t.name}`;
      if (ONLY && !name.includes(ONLY)) continue;
      const file = `${out}/${name}`;
      let x: Awaited<ReturnType<typeof run>>;
      let y: Awaited<ReturnType<typeof run>>;
      try {
        x = await run(baseA, vp, scheme, t.path, t.act);
      } catch (e) {
        summary.push(`${name}: A で開けない (${String(e).split("\n")[0]})`);
        bad++;
        continue;
      }
      try {
        y = await run(baseB, vp, scheme, t.path, t.act);
      } catch (e) {
        summary.push(`${name}: B で開けない (${String(e).split("\n")[0]})`);
        bad++;
        continue;
      }
      const found: string[] = [];
      if (x.dcl && y.dcl) {
        total++;
        const n = pixels(x.dcl, y.dcl, `${file}.dcl`);
        if (n !== 0)
          found.push(`DOMContentLoaded の画素 ${n < 0 ? "大きさが違う" : n}`);
      }
      total++;
      const n = pixels(x.shot.png, y.shot.png, file);
      if (n !== 0) found.push(`画素 ${n < 0 ? "大きさが違う" : n}`);
      for (const [k, label] of [
        ["dom", "DOM"],
        ["aria", "ariaSnapshot"],
        ["style", "computed style"],
      ] as const) {
        const d = lines(x.shot[k], y.shot[k], `${file}.${k}`);
        if (d) found.push(`${label}\n${d}`);
      }
      if (found.length) {
        bad++;
        summary.push(`${name}: ${found.join("\n  ")}`);
      }
      console.log(`${name}: ${found.length ? "違う" : "同じ"}`);
    }
  }
await browser.close();

summary.unshift(
  `画面の突き合わせ: スクリーンショット ${total} 枚、違う場合 ${bad} 件 (時刻は ${cases.now} に止めた)`,
);
writeFileSync(`${out}/summary.txt`, summary.join("\n") + "\n");
console.log(summary.join("\n"));
process.exit(bad ? 1 : 0);
