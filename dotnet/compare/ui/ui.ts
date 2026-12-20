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
//   スクリプトはまだ動かない時点。スクリプトの要求を止めておき、撮ってから通す (タイミングで揺れないように)。
//   B も一覧と詳しい内容をサーバーで描くので、その時点の画素・DOM・aria・style も A と比べる
// - JS 無し (javaScriptEnabled: false) の場合 (nojs-*) も比べる。時計は止められないので、サーバーが描いた字のまま
// - B は描き直さないこと (サーバーが描いた要素が、スクリプトが動いた後も文書に残る) も見る (表の「描き直し」。数は消えた要素)。
//   TS が描き直すと決めたもの (カレンダーの中・強震モニタと通知の窓) は数えない
// - SSE の更新 (SSE_SIDE=a|b): 受信を入れた A だけ・B だけを起こして、開いた後に WebSocket のまね (ws.ts) から地震を 1 通流し、
//   落ち着いた姿を比べる。a で撮って <出力>/sse-a に置き、b で撮って比べ、<出力>/summary-sse.txt に書く。
//   detail は、流した地震を選んで開いてから同じ地震の続報を流す (選んでいる詳しい内容が替わる)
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
 * サーバーの「いま」に頼る時刻 (受信の状態と中継の取得の時刻・強震モニタの画像の時刻)。A と B を起こした時刻で変わるので、
 * 撮る前に中の数字を 0 にする (画像・DOM・ariaSnapshot がそろって同じ扱いになる)
 */
const NOW_TEXT = ["[data-testid='status'] dd", "[data-testid='kmoni-time']"];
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

/** JS 無しで開く URL (広い形とスマホ × light)。選択なし・地震・about・詳しい内容の各種と、無い id */
const NOJS = URLS.map(([n]) => n);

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

/** TS が描き直すと決めたもの (中の要素は数えない) */
const REDRAWN = ["#menu-cal", "dialog.c-kmoni", "dialog.c-push"];

/** スクリプトが動く前に、サーバーが描いた要素を覚える */
const markDrawn = (page: Page) =>
  page.evaluate((redrawn) => {
    (globalThis as unknown as { __drawn: Element[] }).__drawn = [
      ...document.querySelectorAll(".shell *"),
    ].filter((e) => !redrawn.some((sel) => e.closest(sel)));
  }, REDRAWN);

/** 覚えた要素のうち、文書から消えたもの (タグと、近い data-testid か class) */
const lostDrawn = (page: Page) =>
  page.evaluate(() => {
    const drawn = (globalThis as unknown as { __drawn?: Element[] }).__drawn;
    return (drawn ?? [])
      .filter((e) => !e.isConnected)
      .map((e) => {
        const near = e.closest("[data-testid]")?.getAttribute("data-testid");
        const cls = e.getAttribute("class")?.split(" ")[0];
        return `${e.localName}${near ? ` (${near})` : cls ? ` .${cls}` : ""}`;
      });
  });

async function context(
  vp: Vp,
  scheme: "light" | "dark",
  base: string,
  nojs = false,
): Promise<BrowserContext> {
  const v = VIEWPORTS[vp];
  const ctx = await browser.newContext({
    javaScriptEnabled: !nojs,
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
      // <template> は描いたものでなく、TS が clone する型 (.NET 版の bind) なので外す
      if (
        tag === "script" ||
        tag === "style" ||
        tag === "noscript" ||
        tag === "template"
      )
        return;
      const attrs: string[] = [];
      for (const a of n.attributes) {
        // 描き方の印の属性 (SvelteKit の data-sveltekit-*、.NET 版の部品の data-mount・枠の data-slot・router の data-reset・
        // HTML だけで動かす窓とメニューとテーマの印・bind の印)
        if (
          /^data-(sveltekit-|mount$|slot$|reset$|dialog-open$|theme-mode$|menu$|text$|set$|list$|key$|tpl$|action$|html$|part$|unplaced$)/.test(
            a.name,
          )
        )
          continue;
        let v = a.value;
        // style は書き方 (末尾の ; や空白) が違っても同じなので、ブラウザが組み直した形で比べる
        if (a.name === "style" && "style" in n)
          v = (n as HTMLElement).style.cssText;
        // 空の style (style="") は無いのと同じ
        if (a.name === "style" && !v) continue;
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
      // bind が字を入れるだけの包み (.NET 版の属性の無い <span data-text>。A は字をそのまま置く) は無いものとする
      if (tag === "span" && attrs.length === 0 && n.hasAttribute("data-text")) {
        for (const c of n.childNodes) walk(c, d);
        return;
      }
      // 見た目に効かない包み (SvelteKit の根と .NET 版の地図の `display: contents` の箱、.NET 版の窓の枠 data-slot="dialogs") は
      // 無いものとして、子をその深さに出す
      const bare =
        attrs.length === 0 || attrs[0] === 'style="display: contents;"';
      if (
        tag === "div" &&
        attrs.length <= 1 &&
        bare &&
        (attrs.length === 1 || n.hasAttribute("data-slot"))
      ) {
        for (const c of n.childNodes) walk(c, d);
        return;
      }
      attrs.sort();
      lines.push(
        `${"  ".repeat(d)}<${tag}${attrs.length ? " " + attrs.join(" ") : ""}>`,
      );
      for (const c of n.childNodes) walk(c, d + 1);
    };
    walk(document.body, 0);
    return lines.join("\n");
  });

/**
 * 自動で振る id (メニューの menu-*・検索の候補の places-*。A は Svelte の uid、B は部品ごとの名前) を、出た順の番号
 * (menu-#1 など) に置き換える。その id を指すもの (aria-controls・popovertarget・anchor-name の --menu-* など) も同じに
 */
function autoIds(dom: string): string {
  const map = new Map<string, string>();
  const count = new Map<string, number>();
  for (const m of dom.matchAll(
    / id="((menu|places)-[^"]*?)(?:-trigger|-box)?"/g,
  )) {
    const [, base, kind] = m as unknown as [string, string, string];
    if (map.has(base)) continue;
    const n = (count.get(kind) ?? 0) + 1;
    count.set(kind, n);
    map.set(base, `${kind}-#${n}`);
  }
  if (!map.size) return dom;
  const keys = [...map.keys()].sort((a, b) => b.length - a.length);
  return dom.replace(
    new RegExp(`(^|[^\\w-]|--)(${keys.join("|")})(?![A-Za-z0-9_])`, "gm"),
    (_, pre: string, k: string) => pre + map.get(k)!,
  );
}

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
    domOf(page).then(autoIds),
    page.locator("body").ariaSnapshot(),
    styleOf(page),
  ]);
  return { png, dom, aria, style };
}

/**
 * 1 つの場合を 1 つの側で開いて撮る。act が無ければ、スクリプトが動く前 (DOMContentLoaded の時点) にも撮る。
 * nojs なら JS を切って開く (時計は止めない。DCL は撮らない)
 */
async function run(
  base: string,
  vp: Vp,
  scheme: "light" | "dark",
  path: string,
  act?: (p: Page, vp: Vp) => Promise<void>,
  nojs = false,
): Promise<{ dcl?: Shot; shot: Shot; lost?: string[] }> {
  const ctx = await context(vp, scheme, base, nojs);
  try {
    const page = await ctx.newPage();
    const quiet = track(page);
    if (!nojs) {
      await page.clock.install({ time: NOW });
      await page.clock.setFixedTime(NOW);
    }
    let dcl: Shot | undefined;
    if (!act && !nojs) {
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
      dcl = await capture(page);
      await markDrawn(page);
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
    const lost = dcl ? await lostDrawn(page) : undefined;
    return { dcl, shot: await capture(page), lost };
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

/**
 * 行の違い (Myers の差分)。かたまり (hunk) ごとに、A の何行目か・消えた行・足された行を返す。
 * 違いが多すぎる (編集の数が MAX_EDIT を超える) ときは、共通の頭と尾を除いた真ん中を 1 つのかたまりにする
 */
const MAX_EDIT = 2_000;
interface Hunk {
  at: number;
  del: string[];
  add: string[];
}
function hunks(x: string[], y: string[]): Hunk[] {
  const n = x.length;
  const m = y.length;
  const off = n + m;
  const trace: Int32Array[] = [];
  const v = new Int32Array(2 * off + 2);
  let found = -1;
  for (let d = 0; d <= Math.min(off, MAX_EDIT) && found < 0; d++) {
    trace.push(v.slice());
    for (let k = -d; k <= d; k += 2) {
      let i =
        k === -d || (k !== d && v[off + k - 1]! < v[off + k + 1]!)
          ? v[off + k + 1]!
          : v[off + k - 1]! + 1;
      let j = i - k;
      while (i < n && j < m && x[i] === y[j]) {
        i++;
        j++;
      }
      v[off + k] = i;
      if (i >= n && j >= m) {
        found = d;
        break;
      }
    }
  }
  if (found < 0) {
    let s = 0;
    while (s < n && s < m && x[s] === y[s]) s++;
    let e = 0;
    while (e < n - s && e < m - s && x[n - 1 - e] === y[m - 1 - e]) e++;
    return [{ at: s, del: x.slice(s, n - e), add: y.slice(s, m - e) }];
  }
  // 後ろからたどって、1 行ずつの「同じ・消す・足す」を並べる
  const ops: ("=" | "-" | "+")[] = [];
  let i = n;
  let j = m;
  for (let d = found; d > 0; d--) {
    const pv = trace[d]!;
    const k = i - j;
    const down = k === -d || (k !== d && pv[off + k - 1]! < pv[off + k + 1]!);
    const pk = down ? k + 1 : k - 1;
    const pi = pv[off + pk]!;
    const pj = pi - pk;
    while (i > pi && j > pj) {
      ops.push("=");
      i--;
      j--;
    }
    ops.push(down ? "+" : "-");
    i = pi;
    j = pj;
  }
  for (; i > 0; i--) ops.push("=");
  ops.reverse();
  const out: Hunk[] = [];
  let open: Hunk | null = null;
  let xi = 0;
  let yi = 0;
  for (const o of ops) {
    if (o === "=") {
      open = null;
      xi++;
      yi++;
      continue;
    }
    if (!open) out.push((open = { at: xi, del: [], add: [] }));
    if (o === "-") open.del.push(x[xi++]!);
    else open.add.push(y[yi++]!);
  }
  return out;
}

/** 行の違いを短く出す (かたまりの数と、初めの 3 つを 4 行ずつ)。全文は <file>.a.txt と .b.txt に書く */
function lines(
  a: string,
  b: string,
  file: string,
): { n: number; text: string } | null {
  if (a === b) return null;
  writeFileSync(`${file}.a.txt`, a);
  writeFileSync(`${file}.b.txt`, b);
  const hs = hunks(a.split("\n"), b.split("\n"));
  const cut = (l: string[]) =>
    l.slice(0, 4).map((t) => (t.length > 160 ? t.slice(0, 160) + "…" : t));
  const out = [
    `  ${hs.length} か所 (A ${hs.reduce((s, h) => s + h.del.length, 0)} 行 / B ${hs.reduce((s, h) => s + h.add.length, 0)} 行)`,
  ];
  for (const h of hs.slice(0, 3))
    out.push(
      `  @ ${h.at + 1} 行目 (-${h.del.length} +${h.add.length})`,
      ...cut(h.del).map((t) => `  - ${t}`),
      ...cut(h.add).map((t) => `  + ${t}`),
    );
  return { n: hs.length, text: out.join("\n") };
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

// ---- SSE の更新 (SSE_SIDE=a|b。SSE_SEND は ws.ts の口) ----
const SSE_SIDE = process.env.SSE_SIDE ?? "";
const SSE_SEND = process.env.SSE_SEND ?? "";
if (SSE_SIDE) {
  const dir = `${out}/sse-${SSE_SIDE}`;
  mkdirSync(dir, { recursive: true });
  const todo = (["desktop", "mobile"] as Vp[]).flatMap((vp) =>
    [
      { name: "list", path: "/", act: undefined, follow: false },
      {
        name: "tab-list",
        path: "/",
        act:
          vp === "mobile"
            ? STATES.find((x) => x.name === "tab-list")?.act
            : undefined,
        follow: false,
      },
      { name: "detail", path: "/", act: undefined, follow: true },
    ]
      .filter((t) => t.name !== "tab-list" || t.act)
      .map((t) => ({ ...t, vp })),
  );
  const rowsSse: string[] = [];
  const detailsSse: string[] = [];
  let badSse = 0;
  for (const [i, t] of todo.entries()) {
    const name = `${t.vp}-light-sse-${t.name}`;
    const ctx = await context(t.vp, "light", baseA);
    let shot: Shot;
    try {
      const page = await ctx.newPage();
      const quiet = track(page);
      await page.clock.install({ time: NOW });
      await page.clock.setFixedTime(NOW);
      await page.goto(baseA + t.path, { waitUntil: "domcontentloaded" });
      await settle(page, quiet);
      if (t.act) {
        await t.act(page, t.vp);
        await settle(page, quiet);
      }
      // サーバーがまねにつながっているのを確かめてから 1 通流す (場合ごとに別の地震。時刻は止めた時刻の少し前)
      for (let k = 0; ; k++) {
        const n = Number(await (await fetch(`${SSE_SEND}/clients`)).text());
        if (n > 0) break;
        if (k > 120)
          throw new Error("サーバーが WebSocket のまねにつながりません");
        await new Promise((r) => setTimeout(r, 500));
      }
      const at = t.follow ? NOW - 30_000 : NOW - 60_000 * (i + 1);
      const send = async (v: number) => {
        const sent = await fetch(
          `${SSE_SEND}/send?n=${i + 1}&at=${at}&v=${v}`,
          { method: "POST" },
        );
        if (!sent.ok) throw new Error(`まねが送れません: ${sent.status}`);
        await new Promise((r) => setTimeout(r, 1_000));
        await settle(page, quiet);
      };
      if (t.follow) {
        // 流した地震 (いちばん新しい地震) を選んで開き、同じ地震の続報を流す
        await send(0);
        const href = await page
          .locator("#list a[href*='q=']")
          .first()
          .getAttribute("href");
        if (!href) throw new Error("流した地震の行がありません");
        await page.goto(new URL(href, baseA).href, {
          waitUntil: "domcontentloaded",
        });
        await settle(page, quiet);
      }
      await send(t.follow ? 1 : 0);
      shot = await capture(page);
    } finally {
      await ctx.close();
    }
    writeFileSync(`${dir}/${name}.png`, shot.png);
    writeFileSync(
      `${dir}/${name}.json`,
      JSON.stringify({ dom: shot.dom, aria: shot.aria, style: shot.style }),
    );
    console.log(`${name}: 撮った`);
    if (SSE_SIDE !== "b") continue;
    // b: a の姿と比べる
    const a = JSON.parse(
      readFileSync(`${out}/sse-a/${name}.json`, "utf8"),
    ) as Omit<Shot, "png">;
    const file = `${out}/${name}`;
    const n = pixels(readFileSync(`${out}/sse-a/${name}.png`), shot.png, file);
    const found: string[] = [];
    const cell = [name, n < 0 ? "大きさ" : String(n)];
    if (n !== 0) found.push(`画素 ${n}`);
    for (const [k, label] of [
      ["dom", "DOM"],
      ["aria", "ariaSnapshot"],
      ["style", "computed style"],
    ] as const) {
      const d = lines(a[k], shot[k], `${file}.${k}`);
      cell.push(String(d?.n ?? 0));
      if (d) found.push(`${label}\n${d.text}`);
    }
    rowsSse.push(cell.join("\t"));
    if (found.length) {
      badSse++;
      detailsSse.push(`${name}: ${found.join("\n  ")}`);
    }
  }
  await browser.close();
  if (SSE_SIDE === "b") {
    const report = [
      `SSE の更新の突き合わせ: ${rowsSse.length} 件、違う場合 ${badSse} 件`,
      "",
      "場合\t画素\tDOM\taria\tstyle",
      ...rowsSse,
      "",
      ...detailsSse,
    ].join("\n");
    writeFileSync(`${out}/summary-sse.txt`, report + "\n");
    console.log(report);
    process.exit(badSse ? 1 : 0);
  }
  process.exit(0);
}

const notes: string[] = [];
const rows: string[] = [];
const details: string[] = [];
let total = 0;
let bad = 0;
const skipped = URLS.filter(([, p]) => !p).map(([n]) => n);
if (skipped.length)
  notes.push(`DB に無いので飛ばした URL: ${skipped.join(", ")}`);

for (const vp of Object.keys(VIEWPORTS) as Vp[])
  for (const scheme of ["light", "dark"] as const) {
    const todo: {
      name: string;
      path: string;
      act?: (p: Page, vp: Vp) => Promise<void>;
      nojs?: boolean;
    }[] = [
      ...(scheme === "light"
        ? URLS.filter(
            (u): u is [string, string] => !!u[1] && NOJS.includes(u[0]),
          ).map(([name, path]) => ({ name: `nojs-${name}`, path, nojs: true }))
        : []),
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
        x = await run(baseA, vp, scheme, t.path, t.act, t.nojs);
      } catch (e) {
        details.push(`${name}: A で開けない (${String(e).split("\n")[0]})`);
        rows.push(`${name}\tA で開けない`);
        bad++;
        continue;
      }
      try {
        y = await run(baseB, vp, scheme, t.path, t.act, t.nojs);
      } catch (e) {
        details.push(`${name}: B で開けない (${String(e).split("\n")[0]})`);
        rows.push(`${name}\tB で開けない`);
        bad++;
        continue;
      }
      // 表の 1 行 (画素の数・DOM などはかたまりの数。0 は同じ) と、違いの詳しいところ
      const cell: Record<string, string> = {};
      const found: string[] = [];
      const px = (n: number) => (n < 0 ? "大きさ" : String(n));
      if (x.dcl && y.dcl) {
        total++;
        const n = pixels(x.dcl.png, y.dcl.png, `${file}.dcl`);
        const ds = (["dom", "aria", "style"] as const).map((k) =>
          lines(x.dcl![k], y.dcl![k], `${file}.dcl.${k}`),
        );
        cell.dcl = [px(n), ...ds.map((d) => String(d?.n ?? 0))].join("/");
        if (n !== 0) found.push(`DOMContentLoaded の画素 ${px(n)}`);
        ds.forEach((d, i) => {
          if (d)
            found.push(
              `DOMContentLoaded の ${["DOM", "ariaSnapshot", "computed style"][i]}\n${d.text}`,
            );
        });
      }
      total++;
      const n = pixels(x.shot.png, y.shot.png, file);
      cell.px = px(n);
      if (n !== 0) found.push(`画素 ${px(n)}`);
      for (const [k, label] of [
        ["dom", "DOM"],
        ["aria", "ariaSnapshot"],
        ["style", "computed style"],
      ] as const) {
        const d = lines(x.shot[k], y.shot[k], `${file}.${k}`);
        cell[k] = String(d?.n ?? 0);
        if (d) found.push(`${label}\n${d.text}`);
      }
      // B が描き直した (サーバーが描いた要素が消えた) か
      if (y.lost) {
        cell.lost = String(y.lost.length);
        if (y.lost.length)
          found.push(
            `描き直し ${y.lost.length} 個\n  ${[...new Set(y.lost)].slice(0, 12).join("\n  ")}`,
          );
      }
      rows.push(
        [
          name,
          cell.px,
          cell.dcl ?? "",
          cell.dom,
          cell.aria,
          cell.style,
          cell.lost ?? "",
        ].join("\t"),
      );
      if (found.length) {
        bad++;
        details.push(`${name}: ${found.join("\n  ")}`);
      }
      console.log(`${name}: ${found.length ? "違う" : "同じ"}`);
    }
  }
await browser.close();

const report = [
  `画面の突き合わせ: スクリーンショット ${total} 枚、違う場合 ${bad} 件 (時刻は ${cases.now} に止めた)`,
  ...notes,
  "",
  "場合\t画素\tDCL (画素/DOM/aria/style)\tDOM\taria\tstyle\t描き直し (DOM・aria・style は違うかたまりの数、描き直しは B で消えた要素の数)",
  ...rows,
  "",
  ...details,
].join("\n");
writeFileSync(`${out}/summary.txt`, report + "\n");
console.log(report.split("\n\n").slice(0, 2).join("\n\n"));
process.exit(bad ? 1 : 0);
