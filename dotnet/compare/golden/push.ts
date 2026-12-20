// Web Push の暗号と VAPID と、購読・鍵・Webhook の URL の読み方の golden (src/lib/server/push.ts・webhook.ts)。
// 暗号は毎回違う (使い捨ての鍵・salt・ECDSA の署名) ので、試しの鍵 (ここで作る使い捨てのもの) と、Bun 版が送った本文と頭を書く。
// 作り直すたびに golden が変わらないよう、前の golden の送った本文と、いま Bun 版で送った本文を受け手の鍵で復号して比べ、
// 同じ形 (同じ頭の欄と値・同じ長さ・同じ中身) なら前のものを残す (CI は golden の食い違いを見る)。
// .NET の試験 (PushGoldenTests.cs) は、受け手 (ブラウザ) の鍵で Bun 版の本文を復号し、署名を確かめ、
// C# で送った本文も同じ形で復号できるか・頭が同じかを見る
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";

import { DEFAULT_PREFS } from "../../../src/lib/push.ts";
import { openDb } from "../../../src/lib/server/db.ts";
import {
  parseSubscription,
  Pusher,
  vapidFromEnv,
} from "../../../src/lib/server/push.ts";
import {
  discord,
  hostOf,
  slack,
  webhookUrl,
} from "../../../src/lib/server/webhook.ts";
import { writeGolden } from "./write.ts";

const b64url = (b: ArrayBuffer | Uint8Array) =>
  Buffer.from(b instanceof Uint8Array ? b : new Uint8Array(b)).toString(
    "base64url",
  );
const bytes = (s: string) => new Uint8Array(Buffer.from(s, "base64url"));

const NOW = Date.parse("2026-11-14T00:10:00Z");
const PATH = join(
  import.meta.dir,
  "..",
  "..",
  "tests",
  "Sonae.Tests",
  "Golden",
  "push.json",
);

interface Ua {
  d: string;
  x: string;
  y: string;
  public: string;
  auth: string;
}
interface SendCase {
  env: Record<string, string>;
  publicKey: string;
  ua: Ua;
  payloadJson: string;
  sent: { headers: Record<string, string>; body: string };
  [k: string]: unknown;
}

/** RFC 8291 で受け手 (ブラウザ) がする復号 (tests/push.test.ts の decrypt と同じ) */
async function decrypt(body: Uint8Array, ua: Ua): Promise<string> {
  const salt = body.slice(0, 16);
  const idlen = body[20] ?? 0;
  const asPublic = body.slice(21, 21 + idlen);
  const key = await crypto.subtle.importKey(
    "jwk",
    { kty: "EC", crv: "P-256", d: ua.d, x: ua.x, y: ua.y },
    { name: "ECDH", namedCurve: "P-256" },
    false,
    ["deriveBits"],
  );
  const asKey = await crypto.subtle.importKey(
    "raw",
    asPublic,
    { name: "ECDH", namedCurve: "P-256" },
    false,
    [],
  );
  const secret = await crypto.subtle.deriveBits(
    { name: "ECDH", public: asKey },
    key,
    256,
  );
  const hkdf = async (
    s: Uint8Array,
    ikm: ArrayBuffer,
    info: Uint8Array,
    n: number,
  ) =>
    crypto.subtle.deriveBits(
      { name: "HKDF", hash: "SHA-256", salt: s, info },
      await crypto.subtle.importKey("raw", ikm, "HKDF", false, ["deriveBits"]),
      n * 8,
    );
  const enc = new TextEncoder();
  const ikm = await hkdf(
    bytes(ua.auth),
    secret,
    new Uint8Array([
      ...enc.encode("WebPush: info\0"),
      ...bytes(ua.public),
      ...asPublic,
    ]),
    32,
  );
  const cek = await hkdf(
    salt,
    ikm,
    enc.encode("Content-Encoding: aes128gcm\0"),
    16,
  );
  const nonce = await hkdf(
    salt,
    ikm,
    enc.encode("Content-Encoding: nonce\0"),
    12,
  );
  const plain = new Uint8Array(
    await crypto.subtle.decrypt(
      { name: "AES-GCM", iv: nonce },
      await crypto.subtle.importKey("raw", cek, "AES-GCM", false, ["decrypt"]),
      body.slice(21 + idlen),
    ),
  );
  let end = plain.length - 1;
  while (end >= 0 && plain[end] === 0) end--;
  if (plain[end] !== 2) throw new Error("区切りが 0x02 でない");
  return `${new TextDecoder().decode(plain.slice(0, end))}#${plain.length}`;
}

/** 送った本文の形 (authorization の外の頭・本文の長さ・復号した中身) */
async function shape(c: SendCase) {
  const { authorization: _a, ...headers } = c.sent.headers;
  const body = bytes(c.sent.body);
  return JSON.stringify({
    headers,
    length: body.length,
    plain: await decrypt(body, c.ua),
  });
}

const old = existsSync(PATH)
  ? ((JSON.parse(readFileSync(PATH, "utf8")) as { send?: SendCase }).send ??
    null)
  : null;

// 試しの鍵 (使い捨て。前の golden があればその鍵)
const vapidJwk =
  old?.env.VAPID_PRIVATE_JWK ??
  JSON.stringify(
    await crypto.subtle.exportKey(
      "jwk",
      (
        await crypto.subtle.generateKey(
          { name: "ECDSA", namedCurve: "P-256" },
          true,
          ["sign", "verify"],
        )
      ).privateKey,
    ),
  );
let uaKeys: Ua;
if (old) uaKeys = old.ua;
else {
  const pair = await crypto.subtle.generateKey(
    { name: "ECDH", namedCurve: "P-256" },
    true,
    ["deriveBits"],
  );
  const j = await crypto.subtle.exportKey("jwk", pair.privateKey);
  uaKeys = {
    d: j.d ?? "",
    x: j.x ?? "",
    y: j.y ?? "",
    public: b64url(await crypto.subtle.exportKey("raw", pair.publicKey)),
    auth: b64url(crypto.getRandomValues(new Uint8Array(16))),
  };
}
const uaPublic = uaKeys.public;
const auth = uaKeys.auth;

const env = {
  VAPID_PRIVATE_JWK: vapidJwk,
  VAPID_SUBJECT: "mailto:a@example.com",
};
const { vapid } = vapidFromEnv(env);
if (!vapid) throw new Error("鍵が読めない");
const endpoint = "https://fcm.googleapis.com/fcm/send/abc";

// Bun 版の送り手で 1 つ送り、頭と本文を控える
let sent: { headers: Record<string, string>; body: string } | undefined;
const fakeFetch = (async (_url: string, init?: RequestInit) => {
  sent = {
    headers: Object.fromEntries(new Headers(init?.headers).entries()),
    body: b64url(init?.body as Uint8Array),
  };
  return new Response(null, { status: 201 });
}) as unknown as typeof fetch;
const pusher = new Pusher(openDb(":memory:"), vapid, {
  fetch: fakeFetch,
  now: () => NOW,
});
const payload = {
  title: "緊急地震速報 (警報) 強い揺れに警戒",
  body: '茨城県南部で地震。強い揺れに警戒してください。\n茨城県南部・千葉県北西部 "引用" <&>',
  tag: "eew:1",
  url: "/?e=1",
  renotify: true,
  sticky: true,
  timestamp: NOW,
};
const result = await pusher.send(
  { endpoint, p256dh: uaPublic, auth },
  payload,
  { ttl: 120, urgency: "high", topic: "0123456789abcdef0123456789abcdef" },
);
if (!sent) throw new Error("送っていない");

const fresh: SendCase = {
  env,
  now: NOW,
  publicKey: vapid.publicKey,
  ua: uaKeys,
  endpoint,
  payload,
  payloadJson: JSON.stringify(payload),
  result,
  sent,
};
const keep =
  old &&
  JSON.stringify({ ...old, sent: null }) ===
    JSON.stringify({ ...fresh, sent: null }) &&
  (await shape(old)) === (await shape(fresh));
const cases: Record<string, unknown> = { send: keep ? old : fresh };

// 鍵の読み方 (tests/push.test.ts の「VAPID の鍵」)
const jwk = JSON.parse(vapidJwk) as Record<string, string>;
const envs: Record<string, string>[] = [
  {},
  { VAPID_PRIVATE_JWK: "  " },
  { VAPID_PRIVATE_JWK: "{", PUBLIC_URL: "https://s.example" },
  { VAPID_PRIVATE_JWK: '{"kty":"RSA"}', PUBLIC_URL: "https://s.example" },
  { VAPID_PRIVATE_JWK: "1", PUBLIC_URL: "https://s.example" },
  {
    VAPID_PRIVATE_JWK: JSON.stringify({ ...jwk, d: `${jwk.d}A` }),
    PUBLIC_URL: "https://s.example",
  },
  {
    VAPID_PRIVATE_JWK: JSON.stringify({ ...jwk, x: "a+b" }),
    PUBLIC_URL: "https://s.example",
  },
  { VAPID_PRIVATE_JWK: vapidJwk },
  { VAPID_PRIVATE_JWK: vapidJwk, PUBLIC_URL: "http://s.example" },
  { VAPID_PRIVATE_JWK: vapidJwk, PUBLIC_URL: "https://s.example///" },
  {
    VAPID_PRIVATE_JWK: ` ${vapidJwk} `,
    VAPID_SUBJECT: " ",
    PUBLIC_URL: " https://s.example/x/ ",
  },
  {
    VAPID_PRIVATE_JWK: vapidJwk,
    VAPID_SUBJECT: "mailto:a@example.com",
    PUBLIC_URL: "https://s.example",
  },
];
cases.vapid = envs.map((e) => {
  const r = vapidFromEnv(e);
  return {
    env: e,
    vapid: r.vapid
      ? { publicKey: r.vapid.publicKey, subject: r.vapid.subject }
      : null,
    problem: r.problem ?? null,
  };
});

// 購読の読み方 (tests/push.test.ts の「購読の受け付け」・push-support.test.ts)
const sub = { endpoint, keys: { p256dh: uaPublic, auth } };
const subs: unknown[] = [
  sub,
  { ...sub, endpoint: "https://web.push.apple.com/x" },
  { ...sub, endpoint: "https://updates.push.services.mozilla.com/wpush/v2/x" },
  { ...sub, endpoint: "https://wns2-par02p.notify.windows.com/w/?t=1" },
  { ...sub, endpoint: "https://fcm.googleapis.com:443/x" },
  { ...sub, endpoint: "https://fcm.googleapis.com:8443/x" },
  { ...sub, endpoint: "http://fcm.googleapis.com/x" },
  { ...sub, endpoint: "https://evil.example/x" },
  { ...sub, endpoint: "https://fcm.googleapis.com.evil.example/x" },
  { ...sub, endpoint: "https://evil-fcm.googleapis.com.example/x" },
  { ...sub, endpoint: "https://10.0.0.1/x" },
  { ...sub, endpoint: "https://permanently-removed.invalid/fcm/send/abc" },
  { ...sub, endpoint: "not a url" },
  { ...sub, endpoint: `https://fcm.googleapis.com/${"a".repeat(1100)}` },
  { ...sub, keys: { ...sub.keys, auth: "AAAA" } },
  { ...sub, keys: { ...sub.keys, auth: `${auth}=` } },
  { ...sub, keys: { ...sub.keys, p256dh: uaPublic.slice(1) } },
  { ...sub, keys: { p256dh: uaPublic } },
  { endpoint },
  null,
  [],
  "x",
];
cases.subscriptions = subs.map((input) => ({
  input,
  output: parseSubscription(input),
}));

// Webhook の URL の読み方 (tests/webhook.test.ts の「送り先の URL」)
const urls = [
  "https://discord.com/api/webhooks/123/secret-token",
  "https://discordapp.com/api/v10/webhooks/1/t",
  "https://ptb.discord.com/api/webhooks/1/t",
  "https://canary.discord.com/api/webhooks/1/t/",
  "https://discord.com/api/webhooks/1/t/slack",
  "https://discord.com.evil.example/api/webhooks/1/t",
  "https://hooks.slack.com/services/T000/B000/secret",
  "http://homeassistant.local:8123/api/webhook/secret-id",
  "https://user:pass@example.com:8443/hook?key=s",
  "https://EXAMPLE.com:443/x",
  "http://[::1]:8080/x",
  "http://192.168.1.10/x",
  "ftp://example.com/x",
  "javascript:alert(1)",
  "not a url",
  "::",
  `https://example.com/${"a".repeat(2100)}`,
];
cases.urls = urls.map((url) => ({
  url,
  webhookUrl: webhookUrl(url),
  host: hostOf(url),
  discord: discord(url),
  slack: slack(url),
}));
cases.defaultPrefs = DEFAULT_PREFS;

writeGolden("push", cases);
