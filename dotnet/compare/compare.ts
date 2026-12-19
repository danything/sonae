// Bun 版 (A) と .NET 版 (B) に同じ要求を順に投げ、応答 (状態・ヘッダー・本文のバイト) を突き合わせる。
// 最後に、それぞれの配信元のまね (upstream.py) が受けた要求の並びも突き合わせる (覚える・まとめる・控えるの振る舞い)。
//
//   bun compare.ts <A の URL> <B の URL> <A のまねの URL> <B のまねの URL>
//
// 違いはそのまま出し、1 つでもあれば終了コード 1。わざと違うもの (KNOWN) は数えずに出す
const [a, b, proxyA, proxyB] = process.argv.slice(2);
if (!a || !b || !proxyA || !proxyB) {
  console.error("usage: bun compare.ts <A> <B> <proxyA> <proxyB>");
  process.exit(2);
}

interface Req {
  name: string;
  path: string;
  method?: string;
  headers?: Record<string, string>;
}

const BBOX =
  "15028131.257091936,4383204.9499851465,15654303.392804097,5009377.085697311";
const GETMAP = `SERVICE=WMS&VERSION=1.3.0&REQUEST=GetMap&BBOX=${BBOX}&CRS=EPSG:3857&WIDTH=512&HEIGHT=512&LAYERS=P-Y2024-MAP-AVR-TTL_MTTL-T30_I55_PD&STYLES=&FORMAT=image/png&TRANSPARENT=TRUE`;
const gz = { "accept-encoding": "gzip, br" };
const html = { accept: "text/html" };

const REQS: Req[] = [
  { name: "health", path: "/health" },
  { name: "health HEAD", path: "/health", method: "HEAD" },
  { name: "health POST", path: "/health", method: "POST" },
  { name: "health OPTIONS", path: "/health", method: "OPTIONS" },
  { name: "health の末尾の /", path: "/health/" },
  { name: "health の末尾の / と問い合わせ", path: "/health/?x=1" },
  { name: "privacy", path: "/privacy" },
  { name: "privacy HEAD", path: "/privacy", method: "HEAD" },
  {
    name: "JSON の POST (405)",
    path: "/health",
    method: "POST",
    headers: { "content-type": "application/json" },
  },
  {
    name: "フォームの POST に JSON で答える",
    path: "/health",
    method: "POST",
    headers: { accept: "application/json" },
  },
  {
    name: "同じオリジンのフォームの POST",
    path: "/health",
    method: "POST",
    headers: { origin: "https://SELF" },
  },
  { name: "末尾の / の POST", path: "/health/", method: "POST" },
  { name: "時刻の表 (miss)", path: "/relay/jmatile/nowc/targetTimes_N1.json" },
  { name: "時刻の表 (hit)", path: "/relay/jmatile/nowc/targetTimes_N1.json" },
  {
    name: "時刻の表 (ETag が合えば 304)",
    path: "/relay/jmatile/nowc/targetTimes_N1.json",
    headers: { "if-none-match": 'W/"tt1"' },
  },
  {
    name: "雨雲のタイル (Age を引く)",
    path: "/relay/jmatile/nowc/20261219000000/none/20261219000000/surf/hrpns/10/908/403.png",
  },
  {
    name: "gzip の geojson (gzip を受ける)",
    path: "/relay/jmatile/map/none/none/none/surf/designated_river/data.geojson",
    headers: gz,
  },
  {
    name: "gzip の geojson (受けないので開く)",
    path: "/relay/jmatile/map/none/none/none/surf/designated_river/data.geojson",
  },
  {
    name: "写真 (max-age 無し)",
    path: "/relay/gsi/seamlessphoto/14/14540/6451.jpg",
  },
  {
    name: "写真 (hit)",
    path: "/relay/gsi/seamlessphoto/14/14540/6451.jpg",
    method: "HEAD",
  },
  {
    name: "ハザードマップ 404 (覚える)",
    path: "/relay/disaportal/x_y/10/908/403.png",
  },
  {
    name: "ハザードマップ 404 (hit)",
    path: "/relay/disaportal/x_y/10/908/403.png",
  },
  { name: "凡例 403 (不調に数える)", path: "/relay/disaportal-legend/a.png" },
  {
    name: "凡例 403 (15 秒は取り直さない)",
    path: "/relay/disaportal-legend/a.png",
  },
  { name: "活断層図 500", path: "/relay/gsi/afm/14/1/1.png" },
  {
    name: "活断層図 500 (15 秒は取り直さない)",
    path: "/relay/gsi/afm/14/1/1.png",
  },
  {
    name: "PMTiles の範囲",
    path: "/relay/gsi-vector/optimal_bvmap-v1/optimal_bvmap-v1.pmtiles",
    headers: { range: "bytes=0-15" },
  },
  {
    name: "PMTiles の範囲 (hit)",
    path: "/relay/gsi-vector/optimal_bvmap-v1/optimal_bvmap-v1.pmtiles",
    headers: { range: "bytes=0-15" },
  },
  {
    name: "PMTiles の別の範囲",
    path: "/relay/gsi-vector/optimal_bvmap-v1/optimal_bvmap-v1.pmtiles",
    headers: { range: "bytes=100-199" },
  },
  {
    name: "PMTiles の Range 無し",
    path: "/relay/gsi-vector/optimal_bvmap-v1/optimal_bvmap-v1.pmtiles",
  },
  {
    name: "PMTiles の大きすぎる Range",
    path: "/relay/gsi-vector/optimal_bvmap-v1/optimal_bvmap-v1.pmtiles",
    headers: { range: "bytes=0-99999999" },
  },
  {
    name: "PMTiles の読めない Range",
    path: "/relay/gsi-vector/optimal_bvmap-v1/optimal_bvmap-v1.pmtiles",
    headers: { range: "bytes=0-" },
  },
  {
    name: "地名検索",
    path: `/relay/gsi-search/AddressSearch?q=${encodeURIComponent("厚木市 中町!*'()")}`,
  },
  {
    name: "地名検索 (覚えない)",
    path: `/relay/gsi-search/AddressSearch?q=${encodeURIComponent("厚木市 中町!*'()")}`,
  },
  {
    name: "地名検索 (+ は空白)",
    path: "/relay/gsi-search/AddressSearch?q=a+b%2Bc",
  },
  {
    name: "地名検索 (q が 2 つ)",
    path: "/relay/gsi-search/AddressSearch?q=a&q=b",
  },
  { name: "地名検索 (q が空)", path: "/relay/gsi-search/AddressSearch?q=" },
  {
    name: "火山カメラのページ",
    path: "/relay/volcam/volcam/volcam.php?VC=31501",
  },
  {
    name: "火山カメラの画像",
    path: "/relay/volcam/camera/315_820081B0/20261128121001.jpg",
  },
  {
    name: "火山カメラ (3 桁は断る)",
    path: "/relay/volcam/volcam/volcam.php?VC=315",
  },
  { name: "J-SHIS の図", path: `/relay/jshis/pshm/Y2024?${GETMAP}` },
  { name: "J-SHIS の図 (hit)", path: `/relay/jshis/pshm/Y2024?${GETMAP}` },
  {
    name: "J-SHIS の保守中のページ",
    path: `/relay/jshis/pshm/Y9999?${GETMAP}`,
  },
  {
    name: "J-SHIS の余計な問い合わせ",
    path: `/relay/jshis/pshm/Y2024?${GETMAP}&EXTRA=1`,
  },
  { name: "GIBS", path: "/relay/gibs/5/12/28.jpeg" },
  { name: "GIBS 429", path: "/relay/gibs/6/1/1.jpeg" },
  { name: "GIBS 429 の間は控える", path: "/relay/gibs/5/1/1.jpeg" },
  { name: "GIBS 429 の間も覚えたものは返す", path: "/relay/gibs/5/12/28.jpeg" },
  { name: "中継しない源", path: "/relay/nope/x.png" },
  { name: "源の名前だけ", path: "/relay/gsi" },
  { name: "源の名前と /", path: "/relay/gsi/" },
  { name: "上へ戻る段", path: "/relay/gsi/seamlessphoto/%2E%2E/1/1.jpg" },
  { name: "%2F の段", path: "/relay/gsi/seamlessphoto%2F14/14540/6451.jpg" },
  { name: "%25 の段", path: "/relay/gsi/seamlessphoto/14/14540/6451%25.jpg" },
  {
    name: "末尾の / (308)",
    path: "/relay/gsi/seamlessphoto/14/14540/6451.jpg/",
  },
  {
    name: "問い合わせを付けられない源",
    path: "/relay/gsi/seamlessphoto/14/14540/6451.jpg?x=1",
  },
  {
    name: "中継の POST",
    path: "/relay/gsi/seamlessphoto/14/14540/6451.jpg",
    method: "POST",
  },
  { name: "前の URL: 地震", path: "/quakes/20261219%20a", headers: html },
  { name: "前の URL: 地図", path: "/map?quake=abc", headers: html },
  { name: "前の URL: 出典", path: "/about/", headers: html },
  { name: "前の URL: 津波の 1 件", path: "/tsunami/x~y" },
  {
    name: "知らない名前",
    path: "/health2",
    headers: { host: "evil.example.com" },
  },
  {
    name: "知らない名前 (公開の所は通す)",
    path: "/health",
    headers: { host: "evil.example.com" },
  },
  {
    name: "ほかのサイトからの書き込み",
    path: "/relay/gsi/x",
    method: "POST",
    headers: { "sec-fetch-site": "cross-site" },
  },
  {
    name: "ほかのオリジンからの書き込み",
    path: "/relay/gsi/x",
    method: "DELETE",
    headers: { origin: "https://evil.example" },
  },
  {
    name: "ほかのサイトからの JSON の書き込み",
    path: "/relay/gsi/x",
    method: "POST",
    headers: {
      "content-type": "application/json",
      "sec-fetch-site": "cross-site",
    },
  },
  {
    name: "ほかのオリジンからの JSON の書き込み",
    path: "/relay/gsi/x",
    method: "PUT",
    headers: {
      "content-type": "application/json",
      origin: "https://evil.example",
    },
  },
  {
    name: "知らない道 (画像として読む)",
    path: "/nope.png",
    headers: { "sec-fetch-dest": "image" },
  },
];

/** 移す間はわざと違うもの。理由と一緒に出す */
const KNOWN: Record<string, string> = {};

/** 比べないヘッダー (毎回変わる・接続の持ち方) */
const SKIP = new Set(["date", "connection", "keep-alive", "transfer-encoding"]);

interface Got {
  status: number;
  headers: [string, string][];
  body: string;
}

/** 残りの秒数 (max-age・retry-after) は A と B に送る時刻がずれるので、10 秒までの差は同じとみなす */
function closeEnough(x?: string, y?: string) {
  const mx = x?.match(/^(.*?)(\d+)$/);
  const my = y?.match(/^(.*?)(\d+)$/);
  return (
    !!mx &&
    !!my &&
    mx[1] === my[1] &&
    Math.abs(Number(mx[2]) - Number(my[2])) <= 10
  );
}

async function send(base: string, r: Req): Promise<Got> {
  const headers = new Headers(r.headers);
  // 自分のオリジン (Host はコンテナの名前、PROTOCOL_HEADER が無いので https)
  if (headers.get("origin") === "https://SELF")
    headers.set("origin", `https://${new URL(base).host}`);
  const res = await fetch(base + r.path, {
    method: r.method ?? "GET",
    headers,
    redirect: "manual",
    decompress: false,
  } as RequestInit);
  const buf = new Uint8Array(await res.arrayBuffer());
  const hs = [...res.headers.entries()]
    .filter(([k]) => !SKIP.has(k))
    .map(([k, v]): [string, string] => [
      k,
      k === "x-relay-fetched-at"
        ? Number.isFinite(Date.parse(v))
          ? "<時刻>"
          : v
        : v,
    ])
    .sort(([x], [y]) => (x < y ? -1 : x > y ? 1 : 0));
  return {
    status: res.status,
    headers: hs,
    body: Buffer.from(buf).toString("base64"),
  };
}

async function waitReady(base: string) {
  for (let i = 0; i < 120; i++) {
    try {
      if ((await fetch(`${base}/health`)).ok) return;
    } catch {
      // 起きるまで待つ
    }
    await Bun.sleep(500);
  }
  throw new Error(`${base} が起きません`);
}

/** 配信元のまねが受けられるようになるまで待つ (起きる前に送ると、両方とも取れずに比べる意味が無くなる) */
async function waitProxy(proxy: string) {
  for (let i = 0; i < 120; i++) {
    try {
      if ((await fetch("http://counts.test/", { proxy } as RequestInit)).ok)
        return;
    } catch {
      // 起きるまで待つ
    }
    await Bun.sleep(500);
  }
  throw new Error(`${proxy} が起きません`);
}

await Promise.all([
  waitReady(a),
  waitReady(b),
  waitProxy(proxyA),
  waitProxy(proxyB),
]);
let diffs = 0;
let same = 0;
for (const r of REQS) {
  const [x, y] = [await send(a, r), await send(b, r)];
  const out: string[] = [];
  if (x.status !== y.status) out.push(`  状態: A ${x.status} / B ${y.status}`);
  const hx = new Map(x.headers);
  const hy = new Map(y.headers);
  for (const k of new Set([...hx.keys(), ...hy.keys()]))
    if (hx.get(k) !== hy.get(k) && !closeEnough(hx.get(k), hy.get(k)))
      out.push(
        `  ${k}: A ${JSON.stringify(hx.get(k))} / B ${JSON.stringify(hy.get(k))}`,
      );
  if (x.body !== y.body) {
    const show = (s: string) =>
      Buffer.from(s, "base64").toString("utf8").slice(0, 160);
    out.push(
      `  本文: A ${JSON.stringify(show(x.body))} / B ${JSON.stringify(show(y.body))}`,
    );
  }
  if (out.length === 0) {
    same++;
    continue;
  }
  if (KNOWN[r.name]) {
    console.log(
      `= ${r.name} (わざと違う: ${KNOWN[r.name]})\n${out.join("\n")}`,
    );
    continue;
  }
  diffs++;
  console.log(
    `✗ ${r.name} (${r.method ?? "GET"} ${r.path} → A ${x.status} / B ${y.status})\n${out.join("\n")}`,
  );
}

// 配信元のまねが受けた要求 (J-SHIS のお知らせは裏で取るので並びは問わない。数と中身を比べる)
await Bun.sleep(500);
const counts = async (proxy: string) =>
  (
    (await (
      await fetch("http://counts.test/", { proxy } as RequestInit)
    ).json()) as Record<string, unknown>[]
  )
    .map((c) => JSON.stringify(c))
    .sort();
const [ca, cb] = [await counts(proxyA), await counts(proxyB)];
const only = (p: string[], q: string[]) => p.filter((x) => !q.includes(x));
if (JSON.stringify(ca) === JSON.stringify(cb))
  console.log(`配信元への要求: ${ca.length} 本とも同じ`);
else {
  diffs++;
  console.log(`✗ 配信元への要求: A ${ca.length} 本 / B ${cb.length} 本`);
  for (const x of only(ca, cb)) console.log(`  A だけ: ${x}`);
  for (const x of only(cb, ca)) console.log(`  B だけ: ${x}`);
}
console.log(
  `応答: ${same} 件が同じ、違い ${diffs} 件 (わざと違うもの ${Object.keys(KNOWN).length} 件)`,
);
process.exit(diffs === 0 ? 0 : 1);
