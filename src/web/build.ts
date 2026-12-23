/**
 * 画面を組む (Bun.build)。.NET の実行イメージに入れるもの (Dockerfile の web の段)・Mac と Windows の配布物 (.github/bundle.sh) と、手元で確かめるもの。
 *
 *   bun src/web/build.ts [出力先 (既定 dist/web)]
 *
 * 出力:
 * - `wwwroot/_app/immutable/` … 画面の JS (ESM・圧縮・分けて読む)・CSS (src/web/css/app.css から)・MapLibre の worker。
 *   どれも名前に中身の hash が付く (サーバーは `immutable` で 1 年覚えさせる)
 * - `wwwroot/service-worker.js` … Service Worker (src/service-worker/index.ts。IIFE、名前は今のまま)
 * - `wwwroot/` のほか … static/ の中身をそのまま
 * - `assets.json` … サーバーが読む表。入口の JS・CSS・先に読む JS (modulepreload)・管理画面の JS と CSS と、ファイルごとの型と ETag
 *   (ETag は中身の BLAKE2b-256 の先 16 桁)
 * - `licenses/` … 画面に入った npm のパッケージのライセンスの文と、一覧 (npm.txt。名前・バージョン・種類)
 */
import { copyFile, cp, mkdir, readdir, rm } from "node:fs/promises";
import { join, relative, resolve } from "node:path";

import { generate } from "./gen-icons.ts";

const root = join(import.meta.dir, "../..");
const out = process.argv[2] ?? join(root, "dist/web");
const www = join(out, "wwwroot");
const immutable = join(www, "_app/immutable");
const PREFIX = "/_app/immutable/";

/** 名前に付ける短い hash (中身から) */
const shortHash = (bytes: Uint8Array | string) =>
  new Bun.CryptoHasher("sha256").update(bytes).digest("base64url").slice(0, 8);

function fail(message: string): never {
  console.error(message);
  process.exit(1);
}

function check(result: Bun.BuildOutput, what: string): Bun.BuildOutput {
  if (!result.success) {
    for (const log of result.logs) console.error(log);
    fail(`${what} を組めませんでした`);
  }
  for (const log of result.logs) if (log.level === "warning") console.warn(log);
  return result;
}

// アイコンの表が古ければ止まる (足したら gen-icons.ts を走らせて、出来たものもコミットする)
const icons = join(import.meta.dir, "icons.gen.ts");
if (
  (await Bun.file(icons)
    .text()
    .catch(() => "")) !== generate()
)
  fail(
    "src/web/icons.gen.ts が古いです。bun src/web/gen-icons.ts を走らせてください",
  );

await rm(out, { recursive: true, force: true });
await mkdir(immutable, { recursive: true });

// static/ の中身をそのまま
await cp(join(root, "static"), www, { recursive: true });

// MapLibre の worker (1 つで完結した ES モジュール) は、組み直さずに hash の名前で写す
const workerSource = await Bun.file(
  join(root, "node_modules/maplibre-gl/dist/maplibre-gl-worker.mjs"),
).bytes();
const workerName = `maplibre-gl-worker-${shortHash(workerSource)}.js`;
await Bun.write(join(immutable, workerName), workerSource);

const main = check(
  await Bun.build({
    entrypoints: [join(import.meta.dir, "main.ts")],
    outdir: immutable,
    target: "browser",
    format: "esm",
    splitting: true,
    minify: true,
    metafile: true,
    naming: {
      entry: "[name]-[hash].[ext]",
      chunk: "chunk-[hash].[ext]",
      asset: "[name]-[hash].[ext]",
    },
    publicPath: PREFIX,
    define: { MAPLIBRE_WORKER_URL: JSON.stringify(PREFIX + workerName) },
  }),
  "画面の JS",
);

const css = check(
  await Bun.build({
    entrypoints: [join(import.meta.dir, "css/app.css")],
    outdir: immutable,
    target: "browser",
    minify: true,
    metafile: true,
    naming: { entry: "[name]-[hash].[ext]", asset: "[name]-[hash].[ext]" },
    publicPath: PREFIX,
  }),
  "画面の CSS",
);

// 管理画面だけが読むもの。見る人の JS と CSS には混ぜない
const admin = check(
  await Bun.build({
    entrypoints: [
      join(import.meta.dir, "admin.ts"),
      join(import.meta.dir, "css/admin.css"),
    ],
    outdir: immutable,
    target: "browser",
    format: "esm",
    minify: true,
    metafile: true,
    naming: { entry: "[name]-[hash].[ext]" },
    publicPath: PREFIX,
  }),
  "管理画面",
);

const serviceWorker = check(
  await Bun.build({
    entrypoints: [join(root, "src/service-worker/index.ts")],
    outdir: www,
    target: "browser",
    format: "iife",
    minify: true,
    metafile: true,
    naming: "service-worker.js",
  }),
  "Service Worker",
);

const urlOf = (path: string) => `/${relative(www, path).replaceAll("\\", "/")}`;
const entry = main.outputs.find((o) => o.kind === "entry-point");
if (!entry) fail("画面の JS の入口がありません");
const stylesheets = css.outputs
  .filter((o) => o.path.endsWith(".css"))
  .map((o) => urlOf(o.path));

/** 入口が読み込みで (動的な import() でなく) 読む JS を辿る (先に読ませる modulepreload) */
async function preloads(
  path: string,
  seen = new Set<string>(),
): Promise<string[]> {
  const text = await Bun.file(path).text();
  const re = /(?:^|[;}])\s*import\s*(?:[^"'()]*?from\s*)?["']\.\/([^"']+)["']/g;
  for (const m of text.matchAll(re)) {
    const file = join(immutable, m[1] as string);
    if (seen.has(file)) continue;
    seen.add(file);
    await preloads(file, seen);
  }
  return [...seen].map(urlOf);
}

async function walk(dir: string): Promise<string[]> {
  const list = await readdir(dir, { withFileTypes: true });
  const nested = await Promise.all(
    list.map((d) =>
      d.isDirectory()
        ? walk(join(dir, d.name))
        : Promise.resolve([join(dir, d.name)]),
    ),
  );
  return nested.flat();
}

const files: Record<string, { type: string; etag: string }> = {};
for (const path of (await walk(www)).sort()) {
  const hash = new Bun.CryptoHasher("blake2b256")
    .update(await Bun.file(path).bytes())
    .digest("hex")
    .slice(0, 16);
  files[urlOf(path)] = { type: Bun.file(path).type, etag: `"${hash}"` };
}

const assets = {
  builtAt: new Date().toUTCString(),
  entry: urlOf(entry.path),
  styles: stylesheets,
  preload: await preloads(entry.path),
  admin: admin.outputs.map((o) => urlOf(o.path)),
  files,
};
await Bun.write(
  join(out, "assets.json"),
  `${JSON.stringify(assets, null, 2)}\n`,
);

// 画面に入った npm のパッケージのライセンス (配る実行ファイルとイメージに添える)。
// 組んだものの入力 (metafile) から node_modules の下のパッケージを拾う。MapLibre の worker (組まずに写した) と
// アイコン (gen-icons.ts が icons.gen.ts に写した Lucide) は足す
const used = new Set(
  ["maplibre-gl", "@iconify-json/lucide"].map((p) =>
    resolve(root, "node_modules", p),
  ),
);
for (const result of [main, css, admin, serviceWorker])
  for (const input of Object.keys(result.metafile?.inputs ?? {})) {
    const m = /^(.*node_modules\/(?:@[^/]+\/)?[^/]+)\//.exec(input);
    if (m) used.add(resolve(m[1] as string));
  }
const notices: string[] = [];
for (const dir of [...used].sort()) {
  const pkg = await Bun.file(join(dir, "package.json")).json();
  const texts = (await readdir(dir, { withFileTypes: true }))
    .filter((e) => e.isFile() && /^(licen[cs]e|notice|copying)/i.test(e.name))
    .map((e) => e.name);
  // 文を同梱していないパッケージ (pmtiles など) は、名前とライセンスの種類だけを npm.txt に残す
  const to = join(out, "licenses", pkg.name);
  await mkdir(to, { recursive: true });
  for (const name of texts) await copyFile(join(dir, name), join(to, name));
  notices.push(
    `${pkg.name} ${pkg.version} ${pkg.license ?? "(package.json に無い。文を見る)"}`,
  );
}
await Bun.write(join(out, "licenses/npm.txt"), `${notices.join("\n")}\n`);

console.log(`組みました: ${out} (ファイル ${Object.keys(files).length} 個)`);
