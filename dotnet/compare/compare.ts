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

import { counts, diffOf, type Req, send, waitProxy, waitReady } from "./lib.ts";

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
  // 3 本目: 鍵も設定も無いとき (信頼するネットワークの人として)
  ...stage3(),
  // 4 本目: 画面のファイルと画面
  ...stage4(),
];

/** 4 本目の道 (画面のファイル・画面・404 の画面) */
function stage4(): Req[] {
  const files = [
    "/areas/cities.json",
    "/areas/intensity-stations-v2.json",
    "/areas/offices.json",
    "/areas/quake-areas.geojson",
    "/areas/quake-points.json",
    "/areas/tsunami-areas.geojson",
    "/areas/volcano-points.json",
    "/areas/warning-areas.geojson",
    "/manifest.webmanifest",
    "/manifest-light.webmanifest",
    "/map/gsi/sprite/std.json",
    "/map/gsi/sprite/std.png",
    "/map/gsi/sprite/std@2x.png",
    "/favicon.svg",
    "/icons/icon-192.png",
    "/service-worker.js",
  ];
  const r: Req[] = files.map((path) => ({ name: `静的 ${path}`, path }));
  r.push(
    { name: "静的 HEAD", path: "/areas/offices.json", method: "HEAD" },
    {
      name: "静的 (ETag が合えば 304)",
      path: "/areas/offices.json",
      headers: { "if-none-match": 'W/"1f6a63b4b8671f6a"' },
    },
    {
      name: "静的 (ETag が合わなければ日付は見ない)",
      path: "/areas/offices.json",
      headers: {
        "if-none-match": '"x"',
        "if-modified-since": "Thu, 01 Jan 2099 00:00:00 GMT",
      },
    },
    {
      name: "静的 (日付が後なら 304)",
      path: "/favicon.svg",
      headers: { "if-modified-since": "Thu, 01 Jan 2099 00:00:00 GMT" },
    },
    { name: "静的 (POST は通さない)", path: "/favicon.svg", method: "POST" },
    { name: "画面", path: "/", headers: html },
    { name: "画面 (選んだもの)", path: "/?q=nope", headers: html },
  );
  return r;
}

/** 3 本目の道 (Web Push・Webhook・読み上げ・ログイン・残りの /api)。鍵・VOICEVOX・OIDC の無いときの答え */
function stage3(): Req[] {
  const j = { "content-type": "application/json" };
  const aj = { accept: "application/json" };
  const r: Req[] = [];
  // GET・HEAD・使えないメソッド (405) を、JSON を受ける要求と画面の要求で
  const each = (path: string, bad = "POST") =>
    r.push(
      { name: `${path}`, path },
      { name: `${path} HEAD`, path, method: "HEAD" },
      { name: `${path} ${bad} (405)`, path, method: bad },
      { name: `${path} ${bad} (405、JSON)`, path, method: bad, headers: aj },
      { name: `${path} OPTIONS`, path, method: "OPTIONS" },
    );
  each("/api/push", "POST");
  r.push(
    {
      name: "push の PUT (鍵が無いので 404)",
      path: "/api/push",
      method: "PUT",
      headers: { ...j, ...aj },
      body: "{}",
    },
    {
      name: "push の PUT (鍵が無いので 404、画面)",
      path: "/api/push",
      method: "PUT",
      headers: { ...j, ...html },
      body: "{}",
    },
    {
      name: "push の DELETE (鍵が無いので 404)",
      path: "/api/push",
      method: "DELETE",
      headers: j,
      body: '{"endpoint":"x"}',
    },
    {
      name: "push の PUT (フォームは CSRF で断る)",
      path: "/api/push",
      method: "PUT",
      headers: { "content-type": "text/plain" },
      body: "{}",
    },
    {
      name: "push/test (鍵が無いので 404)",
      path: "/api/push/test",
      method: "POST",
      headers: { ...j, ...aj },
      body: "{}",
    },
    { name: "push/test の GET (405)", path: "/api/push/test" },
    { name: "push/test の HEAD (405)", path: "/api/push/test", method: "HEAD" },
  );
  each("/api/webhooks", "PATCH");
  r.push(
    {
      name: "webhooks の POST (JSON でないので 415)",
      path: "/api/webhooks",
      method: "POST",
      headers: aj,
      body: "{}",
    },
    {
      name: "webhooks の POST (JSON でないので 415、画面)",
      path: "/api/webhooks",
      method: "POST",
      headers: { ...html, "content-type": "application/xml" },
      body: "{}",
    },
    {
      name: "webhooks の POST (読めない JSON)",
      path: "/api/webhooks",
      method: "POST",
      headers: j,
      body: "{",
    },
    {
      name: "webhooks の POST (配列は断る)",
      path: "/api/webhooks",
      method: "POST",
      headers: j,
      body: "[]",
    },
    {
      name: "webhooks の POST (URL でない)",
      path: "/api/webhooks",
      method: "POST",
      headers: { ...j, ...aj },
      body: '{"url":"ftp://x"}',
    },
    {
      name: "webhooks の POST (足す)",
      path: "/api/webhooks",
      method: "POST",
      headers: j,
      body: '{"url":"  https://hook.test/ok?token=secret  ","prefs":{"quake":"nearby"}}',
    },
    {
      name: "webhooks の POST (Discord)",
      path: "/api/webhooks",
      method: "POST",
      headers: { "content-type": "application/json; charset=utf-8" },
      body: '{"url":"https://discord.com/api/webhooks/1/abc"}',
    },
    { name: "webhooks の一覧", path: "/api/webhooks" },
    {
      name: "webhooks の PUT (条件)",
      path: "/api/webhooks",
      method: "PUT",
      headers: j,
      body: '{"prefs":{"eew":"off"}}',
    },
    {
      name: "webhooks/test (無い id)",
      path: "/api/webhooks/test",
      method: "POST",
      headers: j,
      body: '{"id":99}',
    },
    {
      name: "webhooks/test (送る)",
      path: "/api/webhooks/test",
      method: "POST",
      headers: j,
      body: '{"id":1}',
    },
    {
      name: "webhooks/test (Discord に送る)",
      path: "/api/webhooks/test",
      method: "POST",
      headers: j,
      body: '{"id":2}',
    },
    { name: "webhooks の一覧 (送った後)", path: "/api/webhooks" },
    {
      name: "webhooks の DELETE (id が文字)",
      path: "/api/webhooks",
      method: "DELETE",
      headers: j,
      body: '{"id":"1"}',
    },
    {
      name: "webhooks の DELETE",
      path: "/api/webhooks",
      method: "DELETE",
      headers: j,
      body: '{"id":1}',
    },
    {
      name: "webhooks の DELETE (もう無い)",
      path: "/api/webhooks",
      method: "DELETE",
      headers: j,
      body: '{"id":1}',
    },
    {
      name: "webhooks/test の GET (405)",
      path: "/api/webhooks/test",
      headers: aj,
    },
  );
  each("/api/speech", "DELETE");
  r.push(
    {
      name: "speech の POST (VOICEVOX が無いので 503)",
      path: "/api/speech",
      method: "POST",
      headers: { ...j, ...aj },
      body: '{"text":"a"}',
    },
    {
      name: "speech の PUT (JSON でないので 415)",
      path: "/api/speech",
      method: "PUT",
      body: '{"voice":3}',
    },
    {
      name: "speech の PUT (VOICEVOX が無いので 404)",
      path: "/api/speech",
      method: "PUT",
      headers: j,
      body: '{"voice":3}',
    },
  );
  for (const p of [
    "/api/livecams",
    "/api/marine",
    "/api/roads",
    "/api/tide?station=0001",
    "/api/tide",
  ])
    each(p);
  for (const [p, ok, bad] of [
    ["/api/volcano-ash", "VFVO53-abc", "VFVO52-abc"],
    ["/api/typhoon-probability", "typhoon-TC2601", "typhoon-TC"],
    ["/api/typhoon-track", "typhoon-TC2601", "typhoon-x"],
  ] as const) {
    const q = p === "/api/volcano-ash" ? "id" : "series";
    each(`${p}?${q}=${ok}`);
    r.push(
      { name: `${p} (形が違う)`, path: `${p}?${q}=${bad}`, headers: aj },
      {
        name: `${p} (形が違う、画面)`,
        path: `${p}?${q}=${bad}`,
        headers: html,
      },
      { name: `${p} (無い)`, path: p },
      {
        name: `${p} HEAD (形が違う)`,
        path: `${p}?${q}=${bad}`,
        method: "HEAD",
      },
    );
  }
  // ログイン (OIDC が無いとき)
  each("/auth/login");
  each("/auth/callback?state=x&code=y");
  r.push(
    { name: "logout の GET (405)", path: "/auth/logout" },
    { name: "logout の GET (405、JSON)", path: "/auth/logout", headers: aj },
    { name: "logout の HEAD (405)", path: "/auth/logout", method: "HEAD" },
    { name: "logout", path: "/auth/logout", method: "POST" },
    {
      name: "logout (Cookie つき)",
      path: "/auth/logout",
      method: "POST",
      headers: { cookie: "__Host-sonae_session=abc; sonae_session=def" },
    },
  );
  return r;
}

/** 移す間はわざと違うもの。理由と一緒に出す */
const KNOWN: Record<string, string> = {
  画面: "Svelte の SSR と、外枠だけを描いて部品はブラウザが描く形 (HTML は Playwright で比べる)",
  "画面 (選んだもの)": "画面と同じ",
};

/**
 * 応答の一部だけがわざと違うもの (ヘッダーの名前と、本文なら "本文")。残りは比べる。
 * 画面のファイルの Last-Modified は組んだ時刻 (A と B は別に組む)
 */
const KNOWN_PARTS: Record<string, { parts: string[]; why: string }> = {};
const built = "組んだ時刻 (A と B は別に組む)";
for (const r of REQS.filter((r) => r.name.startsWith("静的 ")))
  KNOWN_PARTS[r.name] = { parts: ["last-modified"], why: built };
for (const m of ["/manifest.webmanifest", "/manifest-light.webmanifest"])
  KNOWN_PARTS[`静的 ${m}`] = {
    parts: ["last-modified", "content-disposition"],
    why: `${built}。content-disposition は Bun の埋め込み (bun build --compile) が付ける名前`,
  };
KNOWN_PARTS["静的 /service-worker.js"] = {
  parts: ["last-modified", "etag", "content-length", "本文"],
  why: `${built}。中身は Vite と Bun.build で束ね方が違う (振る舞いは同じ src/service-worker/index.ts)`,
};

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
  const known = KNOWN_PARTS[r.name];
  const all = diffOf(x, y);
  const out = known
    ? all.filter((l) => !known.parts.some((p) => l.startsWith(`  ${p}: `)))
    : all;
  if (known && out.length < all.length && out.length === 0)
    console.log(`= ${r.name} (一部がわざと違う: ${known.why})`);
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

// 配信元のまねが受けた要求 (J-SHIS のお知らせと Webhook は裏で送るので並びは問わない。数と中身を比べる)
await Bun.sleep(500);
const [ca, cb] = [(await counts(proxyA)).sort(), (await counts(proxyB)).sort()];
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
