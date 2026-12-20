// 鍵と設定を入れた A と B (VAPID・OIDC・VOICEVOX・海しるのキー。信頼するネットワークは無し) で、
// ログイン (まねの IdP) から Web Push・Webhook・読み上げ・ログアウトまでを同じ順に進め、応答を突き合わせる。
// 毎回変わる値 (state・nonce・PKCE・セッションの id) は、それぞれの側で読んで名前に置き換えてから比べる。
// 最後に、配信元のまねが受けた要求 (IdP・VOICEVOX・配信サービスで復号した中身・Webhook の本文) も突き合わせる。
//
//   bun keys.ts <A の URL> <B の URL> <A のまねの URL> <B のまねの URL>
import {
  counts,
  diffOf,
  type Got,
  type Req,
  send,
  subscription,
  subscriptionKeys,
  waitProxy,
  waitReady,
} from "./lib.ts";

const [a, b, proxyA, proxyB] = process.argv.slice(2);
if (!a || !b || !proxyA || !proxyB) {
  console.error("usage: bun keys.ts <A> <B> <proxyA> <proxyB>");
  process.exit(2);
}

interface Side {
  base: string;
  /** 受けた Cookie (名前 → 値) */
  jar: Map<string, string>;
  /** 毎回変わる値と、置き換える名前 */
  secrets: [string, string][];
  /** ログインの途中の Cookie (name=value) */
  pending: string;
  nonce: string;
  challenge: string;
}
const side = (base: string): Side => ({
  base,
  jar: new Map(),
  secrets: [],
  pending: "",
  nonce: "",
  challenge: "",
});
const A = side(a);
const B = side(b);

function keep(s: Side, got: Got) {
  const raw = got.headers.find(([k]) => k === "set-cookie")?.[1];
  if (!raw) return;
  for (const line of raw.split("\n")) {
    const [pair = ""] = line.split(";");
    const i = pair.indexOf("=");
    const name = pair.slice(0, i);
    const value = pair.slice(i + 1);
    if (/max-age=0/i.test(line) || value === "") s.jar.delete(name);
    else s.jar.set(name, value);
  }
}

function mask(s: Side, got: Got): Got {
  const swap = (t: string) => {
    for (const [v, label] of s.secrets)
      if (v)
        t = t.replaceAll(v, label).replaceAll(encodeURIComponent(v), label);
    return t;
  };
  const type = got.headers.find(([k]) => k === "content-type")?.[1] ?? "";
  return {
    status: got.status,
    headers: got.headers.map(([k, v]) => [k, swap(v)]),
    body: type.startsWith("audio/")
      ? got.body
      : Buffer.from(
          swap(Buffer.from(got.body, "base64").toString("utf8")),
        ).toString("base64"),
  };
}

type Make = Req | ((s: Side) => Req);

let diffs = 0;
let same = 0;
const steps: string[] = [];

/** A と B に同じ要求を送って比べる。Cookie は jar から付ける (Req に cookie があればそれ)。after で値を読む */
async function step(make: Make, after?: (s: Side, got: Got) => void) {
  const got: Got[] = [];
  let name = "";
  for (const s of [A, B]) {
    const r = typeof make === "function" ? make(s) : make;
    name = r.name;
    const headers = { ...r.headers };
    if (!("cookie" in headers) && s.jar.size > 0)
      headers.cookie = [...s.jar].map(([k, v]) => `${k}=${v}`).join("; ");
    const g = await send(s.base, { ...r, headers });
    after?.(s, g);
    keep(s, g);
    got.push(mask(s, g));
  }
  const [x, y] = got as [Got, Got];
  const out = diffOf(x, y);
  steps.push(name);
  if (out.length === 0) {
    same++;
    return x;
  }
  diffs++;
  console.log(`✗ ${name} (A ${x.status} / B ${y.status})\n${out.join("\n")}`);
  return x;
}

const j = { "content-type": "application/json" };
const aj = { accept: "application/json" };
const html = { accept: "text/html" };
const json = (
  name: string,
  path: string,
  method: string,
  body: unknown,
  headers: Record<string, string> = {},
): Req => ({
  name,
  path,
  method,
  headers: { ...j, ...headers },
  body: typeof body === "string" ? body : JSON.stringify(body),
});

await Promise.all([
  waitReady(a),
  waitReady(b),
  waitProxy(proxyA),
  waitProxy(proxyB),
]);

// ログインの前: API は 401、画面はログインへ
for (const [path, method, headers] of [
  ["/api/push", "GET", aj],
  ["/api/push", "GET", html],
  ["/api/push?x=1", "GET", { accept: "text/html,application/xhtml+xml" }],
  ["/api/push", "HEAD", html],
  ["/api/push", "PUT", j],
  ["/api/webhooks", "POST", j],
  ["/api/speech", "GET", {}],
  ["/api/tide?station=0001", "GET", html],
] as const)
  await step({
    name: `ログインの前 ${method} ${path} ${JSON.stringify(headers)}`,
    path,
    method,
    headers,
  });
await step({
  name: "知らないセッションの Cookie",
  path: "/api/push",
  headers: { cookie: "__Host-sonae_session=nope; sonae_session=nope" },
});

// ログインを始める。戻り先・state・nonce・PKCE を読む
const readLogin = (s: Side, g: Got) => {
  const loc = g.headers.find(([k]) => k === "location")?.[1] ?? "";
  if (!loc.startsWith("https://idp.test/")) return;
  const q = new URL(loc).searchParams;
  s.nonce = q.get("nonce") ?? "";
  s.challenge = q.get("code_challenge") ?? "";
  const cookie =
    g.headers
      .find(([k]) => k === "set-cookie")?.[1]
      ?.split("\n")
      .find((c) => c.includes("sonae_login=")) ?? "";
  s.pending = cookie.split(";")[0] ?? "";
  let verifier = "";
  try {
    verifier = JSON.parse(
      decodeURIComponent(s.pending.slice(s.pending.indexOf("=") + 1)),
    ).verifier;
  } catch {
    // 読めなければ比べたときに違いが出る
  }
  s.secrets.push(
    [q.get("state") ?? "", "<state>"],
    [s.nonce, "<nonce>"],
    [s.challenge, "<challenge>"],
    [verifier, "<verifier>"],
  );
};
await step(
  { name: "ログイン HEAD", path: "/auth/login", method: "HEAD" },
  readLogin,
);
await step(
  {
    name: "ログイン (外への戻り先は捨てる)",
    path: "/auth/login?to=//evil.example",
  },
  readLogin,
);
await step(
  { name: "ログイン (戻り先)", path: "/auth/login?to=%2F%3Fquake%3Dabc%23x" },
  readLogin,
);
for (const m of ["POST", "PUT", "DELETE"])
  await step({
    name: `ログイン ${m} (405)`,
    path: "/auth/login",
    method: m,
    headers: aj,
  });
// ログインの途中の Cookie は jar から外し、callback ごとに付ける
for (const s of [A, B])
  for (const k of [...s.jar.keys()])
    if (k.includes("sonae_login")) s.jar.delete(k);

const state = (s: Side) =>
  s.secrets.findLast(([, l]) => l === "<state>")?.[0] ?? "";
const code = (s: Side, c: string, nonce = s.nonce) =>
  `${c}.${nonce}.${s.challenge}`;
const callback =
  (name: string, q: (s: Side) => string, withCookie = true) =>
  (s: Side): Req => ({
    name: `callback: ${name}`,
    path: `/auth/callback?${q(s)}`,
    headers: { cookie: withCookie ? s.pending : "", ...html },
  });
await step(callback("控えが無い", (s) => `state=${state(s)}&code=x`, false));
await step(
  callback(
    "IdP のエラー",
    () =>
      "error=access_denied&error_description=%E6%96%AD%E3%82%8A%E3%81%BE%E3%81%97%E3%81%9F",
  ),
);
await step(callback("IdP のエラー (説明なし)", () => "error=login_required"));
await step(callback("state が違う", () => "state=nope&code=x"));
await step(callback("code が無い", (s) => `state=${state(s)}`));
await step(callback("code が空", (s) => `state=${state(s)}&code=`));
await step((s) => ({
  ...callback("読めない控え", (t) => `state=${state(t)}&code=x`)(s),
  headers: { cookie: `${s.pending.split("=")[0]}=%7Bx` },
}));
for (const c of [
  "tokenerr",
  "notjson",
  "norole",
  "overflow",
  "otherrole",
  "badsig",
  "aud",
  "iss",
  "expired",
  "nbf",
  "nonce",
  "kid",
  "alg",
  "nosub",
  "emptysub",
])
  await step(
    callback(
      c,
      (s) => `state=${state(s)}&code=${encodeURIComponent(code(s, c))}`,
    ),
  );
await step({
  name: "callback HEAD (控えが無い)",
  path: "/auth/callback?state=x&code=y",
  method: "HEAD",
});
await step({
  name: "callback POST (405)",
  path: "/auth/callback",
  method: "POST",
});
// グループで通る人 (名前は preferred_username)
await step(
  callback(
    "グループで通る",
    (s) => `state=${state(s)}&code=${encodeURIComponent(code(s, "groups"))}`,
  ),
  (s, g) => {
    const c = g.headers
      .find(([k]) => k === "set-cookie")?.[1]
      ?.match(/sonae_session=([^;]+)/)?.[1];
    if (c) s.secrets.push([c, "<session-groups>"]);
  },
);
await step(
  callback(
    "通る",
    (s) => `state=${state(s)}&code=${encodeURIComponent(code(s, "ok"))}`,
  ),
  (s, g) => {
    const c = g.headers
      .find(([k]) => k === "set-cookie")?.[1]
      ?.match(/sonae_session=([^;]+)/)?.[1];
    if (c) s.secrets.push([c, "<session>"]);
  },
);

// Web Push (鍵あり)
const keys = await subscriptionKeys(proxyA);
const sub = (path: string) => subscription(keys, path);
await step({ name: "push の一覧 (まだ無い)", path: "/api/push" });
await step({ name: "push の HEAD", path: "/api/push", method: "HEAD" });
await step(json("push の PUT (本文が無い)", "/api/push", "PUT", "", aj));
await step(
  json("push の PUT (本文が無い、画面)", "/api/push", "PUT", "", html),
);
await step(
  json(
    "push の PUT (配信サービスでない)",
    "/api/push",
    "PUT",
    { subscription: { ...sub("x"), endpoint: "https://evil.example/x" } },
    aj,
  ),
);
await step(
  json("push の PUT (鍵が短い)", "/api/push", "PUT", {
    subscription: { ...sub("x"), keys: { p256dh: "AAAA", auth: keys.auth } },
  }),
);
await step(
  json("push の PUT", "/api/push", "PUT", {
    subscription: sub("compare-1"),
    prefs: { quake: "everywhere", quakeMin: "3", eew: "off" },
    label: "Chrome (試し)",
  }),
);
await step(
  json("push の PUT (切れた購読)", "/api/push", "PUT", {
    subscription: sub("compare-gone"),
    label: 5,
  }),
);
await step(
  json("push の PUT (断る配信サービス)", "/api/push", "PUT", {
    subscription: sub("compare-fail"),
    label: "x".repeat(100),
  }),
);
await step(
  json("push の PUT (同じものを替える)", "/api/push", "PUT", {
    subscription: sub("compare-1"),
    prefs: { quake: "nearby", home: { pref: "14", name: "神奈川県" } },
    label: "Chrome",
  }),
);
await step({ name: "push の一覧", path: "/api/push" });
await step(
  json(
    "push/test (無い購読)",
    "/api/push/test",
    "POST",
    { endpoint: "https://fcm.googleapis.com/fcm/send/nope" },
    aj,
  ),
);
await step(json("push/test (読めない本文)", "/api/push/test", "POST", "nope"));
await step(
  json("push/test", "/api/push/test", "POST", {
    endpoint: sub("compare-1").endpoint,
  }),
);
await step(
  json("push/test (断られる)", "/api/push/test", "POST", {
    endpoint: sub("compare-fail").endpoint,
  }),
);
await step(
  json("push/test (切れた購読)", "/api/push/test", "POST", {
    endpoint: sub("compare-gone").endpoint,
  }),
);
await step({ name: "push の一覧 (切れた購読が消えた)", path: "/api/push" });
await step(
  json("push/test 4 回目", "/api/push/test", "POST", {
    endpoint: sub("compare-1").endpoint,
  }),
);
await step(
  json("push/test 5 回目", "/api/push/test", "POST", {
    endpoint: sub("compare-1").endpoint,
  }),
);
await step(
  json(
    "push/test 6 回目 (429)",
    "/api/push/test",
    "POST",
    { endpoint: sub("compare-1").endpoint },
    aj,
  ),
);
await step(
  json(
    "push/test 7 回目 (429、画面)",
    "/api/push/test",
    "POST",
    { endpoint: sub("compare-1").endpoint },
    html,
  ),
);
await step(
  json("push の DELETE (endpoint が無い)", "/api/push", "DELETE", {}, aj),
);
await step(
  json("push の DELETE", "/api/push", "DELETE", {
    endpoint: sub("compare-fail").endpoint,
  }),
);
await step(
  json("push の DELETE (もう無い)", "/api/push", "DELETE", {
    endpoint: sub("compare-fail").endpoint,
  }),
);

// Webhook
for (const url of [
  "https://hook.test/ok",
  "https://hook.test/redirect",
  "https://hook.test/fail",
  "https://discord.com/api/v10/webhooks/1/abc",
  "https://hooks.slack.com/services/T/B/x",
])
  await step(
    json(`webhooks の POST ${url}`, "/api/webhooks", "POST", {
      url,
      prefs: { quake: "everywhere" },
    }),
  );
await step({ name: "webhooks の一覧", path: "/api/webhooks" });
for (const id of [1, 2, 3, 4, 5])
  await step(json(`webhooks/test ${id}`, "/api/webhooks/test", "POST", { id }));
await step(
  json(
    "webhooks/test 6 回目 (429)",
    "/api/webhooks/test",
    "POST",
    { id: 1 },
    aj,
  ),
);
await step(
  json(
    "webhooks/test (無い id)",
    "/api/webhooks/test",
    "POST",
    { id: "1" },
    aj,
  ),
);
await step({ name: "webhooks の一覧 (送った後)", path: "/api/webhooks" });
await step(
  json("webhooks の PUT (本文が無い)", "/api/webhooks", "PUT", "", aj),
);
await step(
  json("webhooks の PUT", "/api/webhooks", "PUT", { prefs: { eew: "nearby" } }),
);
await step(json("webhooks の DELETE", "/api/webhooks", "DELETE", { id: 3 }));

// 読み上げ (VOICEVOX のまね)。つながって声の一覧を読み終えるまで待つ
for (let i = 0; i < 60; i++) {
  const ok = await Promise.all(
    [A, B].map(async (s) => {
      const r = await fetch(`${s.base}/api/speech`, {
        headers: { cookie: [...s.jar].map(([k, v]) => `${k}=${v}`).join("; ") },
      });
      return ((await r.json()) as { available?: boolean }).available === true;
    }),
  );
  if (ok.every(Boolean)) break;
  await Bun.sleep(1000);
}
const SAMPLE =
  "そなえの読み上げです。この声で地震や津波の情報をお知らせします。";
await step({ name: "speech の GET", path: "/api/speech" });
await step({ name: "speech の HEAD", path: "/api/speech", method: "HEAD" });
await step(
  json("speech の POST (決まった文)", "/api/speech", "POST", { text: SAMPLE }),
);
await step(
  json("speech の POST (読まない文)", "/api/speech", "POST", {
    text: "ほかの文",
  }),
);
await step(
  json(
    "speech の POST (長すぎる)",
    "/api/speech",
    "POST",
    { text: "あ".repeat(501) },
    aj,
  ),
);
await step(
  json("speech の POST (text が無い)", "/api/speech", "POST", {}, html),
);
await step({
  name: "speech の PUT (JSON でない)",
  path: "/api/speech",
  method: "PUT",
  body: '{"voice":3}',
});
await step(json("speech の PUT (読めない JSON)", "/api/speech", "PUT", "{"));
await step(
  json("speech の PUT (voice が数でない)", "/api/speech", "PUT", {
    voice: "3",
  }),
);
await step(
  json("speech の PUT (選べない声)", "/api/speech", "PUT", { voice: 99 }),
);
await step(
  json("speech の PUT (歌の声)", "/api/speech", "PUT", { voice: 3001 }),
);
await step(json("speech の PUT", "/api/speech", "PUT", { voice: 3 }));
await step({ name: "speech の GET (替えた後)", path: "/api/speech" });
await step(
  json("speech の POST (替えた声)", "/api/speech", "POST", { text: SAMPLE }),
);

// 残りの /api (海しるのキーあり・受信なし)
for (const p of [
  "/api/livecams",
  "/api/marine",
  "/api/roads",
  "/api/tide?station=0001",
  "/api/tide?station=..%2F",
  "/api/volcano-ash?id=VFVO53-x",
  "/api/typhoon-probability?series=typhoon-TC2601",
  "/api/typhoon-track?series=typhoon-TC2601",
])
  await step({ name: p, path: p });

// ログアウト
const jarOf = (s: Side) => [...s.jar].map(([k, v]) => `${k}=${v}`).join("; ");
const before = new Map([A, B].map((s) => [s, jarOf(s)]));
await step({ name: "logout の GET (405)", path: "/auth/logout" });
// Origin の無い POST は、SvelteKit の CSRF の検査が断る (ブラウザは自分のオリジンを付ける。PUBLIC_URL ではなく要求の Host で比べる)
await step({
  name: "logout (Origin なし)",
  path: "/auth/logout",
  method: "POST",
});
const out = await step({
  name: "logout",
  path: "/auth/logout",
  method: "POST",
  headers: { origin: "https://SELF" },
});
const after = await step((s) => ({
  name: "ログアウトの後 (消したセッション)",
  path: "/api/push",
  headers: { cookie: before.get(s) ?? "" },
}));
// A と B が同じでも、ログアウトが効いていなければ知らせる
if (after.status !== 401)
  console.log(
    `注意: ログアウトの後も ${after.status} (送った Cookie: ${[...before.values()].join(" | ").replace(/=[^;|]+/g, "=…")}、ログアウトの答え: ${out.status} ${JSON.stringify(out.headers)})`,
  );

// 配信元のまねが受けた要求。VOICEVOX は確かめ直しの回数が時刻で揺れるので、同じものは 1 つにまとめる
await Bun.sleep(1000);
const norm = (list: string[]) => {
  const voice = new Set(list.filter((c) => c.includes("voicevox.test")));
  return [...list.filter((c) => !c.includes("voicevox.test")), ...voice].sort();
};
const [ca, cb] = [norm(await counts(proxyA)), norm(await counts(proxyB))];
const onlyIn = (p: string[], q: string[]) => {
  const rest = [...q];
  return p.filter((x) => {
    const i = rest.indexOf(x);
    if (i < 0) return true;
    rest.splice(i, 1);
    return false;
  });
};
for (const [who, list] of [
  ["A", onlyIn(ca, cb)],
  ["B", onlyIn(cb, ca)],
] as const)
  for (const c of list) {
    diffs++;
    console.log(`✗ 要求 ${who} だけ: ${c.slice(0, 1500)}`);
  }
console.log(`配信元への要求: A ${ca.length} 本 / B ${cb.length} 本`);
console.log(`鍵あり: ${same} 件が同じ、違い ${diffs} 件`);
process.exit(diffs === 0 ? 0 : 1);
