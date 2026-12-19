import { redirect } from "@sveltejs/kit";
import type { Handle, ServerInit } from "@sveltejs/kit/hooks";

import { enabled } from "#lib/server/oidc.ts";
import { startReceiving, startVoice } from "#lib/server/receiver.ts";
import { plain } from "#lib/server/request.ts";
import {
  cookieOptions,
  find,
  SESSION_TTL,
  sessionCookie,
} from "#lib/server/session.ts";
import { publicUrlBroken } from "#lib/server/site.ts";
import {
  checkTrusted,
  crossSiteWrite,
  reportForeignHost,
  trustConfig,
  TRUSTED_USER,
  trustEnabled,
  type TrustResult,
  trustWarnings,
} from "#lib/server/trust.ts";
import { legacyRedirect } from "#lib/view.ts";

// `sonae --vapid-key`: Web Push の鍵 (VAPID) を作って出し、終わる (docs/push.md)。
// Docker で入れる install.sh が使う (イメージに bun が無いため)
if (process.argv.includes("--vapid-key")) {
  const k = await crypto.subtle.generateKey(
    { name: "ECDSA", namedCurve: "P-256" },
    true,
    ["sign"],
  );
  console.log(
    JSON.stringify(await crypto.subtle.exportKey("jwk", k.privateKey)),
  );
  process.exit(0);
}

/** 手元の開発でだけ、ログインを飛ばせる (本番の NODE_ENV=production では効かない) */
const authSkipped = () =>
  process.env.AUTH_DISABLED === "1" && process.env.NODE_ENV !== "production";

/**
 * 起動したときに 1 回だけ、受信を起こす。`SONAE_RECEIVE=off` で止められる
 * (情報源につながずに画面だけ触りたいとき)。設定漏れはここで知らせる。
 */
export const init: ServerInit = () => {
  const trust = trustConfig();
  for (const w of trustWarnings(trust)) console.warn(`[auth] ${w}`);
  if (trustEnabled(trust))
    console.warn(
      `[auth] 信頼するネットワーク (${trust.networks.join(", ")}) からは、ログインなしで開けます。その中の誰でも設定を変えられます (docs/install.md の「ログイン」)`,
    );
  if (!enabled() && !trustEnabled(trust)) {
    console.warn(
      authSkipped()
        ? "AUTH_DISABLED=1 なので、ログイン無しで開けます (手元の開発だけ)"
        : "OIDC_ISSUER / OIDC_CLIENT_ID / OIDC_CLIENT_SECRET が揃っていません。画面は開きません (/health など、ログイン無しで開ける所だけ答えます)",
    );
  }
  if (
    process.env.NODE_ENV === "production" &&
    !process.env.PUBLIC_URL?.trim()
  ) {
    console.warn(
      "PUBLIC_URL が空です。ログインの戻り先を要求の Host から組みます (本番では sonae を開く URL (例: https://sonae.example.com) を入れてください)",
    );
  }
  if (publicUrlBroken()) {
    console.warn(
      `PUBLIC_URL (${process.env.PUBLIC_URL}) を URL として読めません。ログインできず、Webhook の本文にも URL を付けません (例: https://sonae.example.com)`,
    );
  }
  startVoice();
  if (process.env.SONAE_RECEIVE === "off") {
    console.warn("SONAE_RECEIVE=off なので、情報源につながりません");
    return;
  }
  startReceiving();
};

/**
 * 通した要求を画面へ渡す。前の画面の URL (`/quakes/[id]`・`/map` など) は、1 つの画面の URL へ 301 で送る
 * (`#lib/view.ts` の `legacyRedirect`。共有したリンクとブックマークを生かす)。ログインの後に送るので、
 * ログインへの戻り先には元の URL が残る
 */
const pass: Handle = ({ event, resolve }) => {
  const to = legacyRedirect(event.url);
  if (to !== null) redirect(301, to);
  return resolve(event);
};

/**
 * ログイン無しで開けるところ (docs/design.md の 2.6)。Service Worker とマニフェストは、ブラウザが
 * Cookie の無い要求で取り直すことがある (中に秘密は無い)
 */
const PUBLIC = new Set([
  "/health",
  "/auth/login",
  "/auth/callback",
  "/service-worker.js",
  "/manifest.webmanifest",
  "/manifest-light.webmanifest",
  // プライバシーポリシー (YouTube API Services の決まりで、誰でも読める所に置く。docs/design.md の 2.13)
  "/privacy",
]);

/**
 * ロールを持ってログインした人と、信頼するネットワークの中から開いてよい名前で来た人だけが開ける
 * (手元の開発の `AUTH_DISABLED=1` も)。IdP とのやり取りは /auth/login と /auth/callback に
 * 閉じてあり、普段の要求で外へ出ることはない。ロールはログインを通った時点で確かめてある。
 */
const guard: Handle = async ({ event, resolve }) => {
  const { pathname, search } = event.url;
  if (PUBLIC.has(pathname)) return resolve(event);

  // 信頼するネットワークの中から、ログインなしで開いてよい名前で来た人は、ログインなしで通す (`#lib/server/trust.ts`)
  const trust = trustConfig();
  let outside: Extract<TrustResult, { ok: false }> | undefined;
  if (trustEnabled(trust)) {
    const r = checkTrusted(
      event.getClientAddress(),
      event.request.headers,
      trust,
    );
    if (r.ok) {
      // ログインなしで通すので、ほかのサイトから送らせた書き込みはここで断る (Cookie の SameSite が効かないため)
      if (crossSiteWrite(event.request, event.url.origin))
        return plain(403, "ほかのサイトからの書き込みは受けません");
      event.locals.user = { ...TRUSTED_USER };
      return pass({ event, resolve });
    }
    if (r.reason === "host") reportForeignHost(r.address, r.host);
    outside = r;
  }

  if (!enabled()) {
    if (authSkipped()) {
      event.locals.user = { subject: "dev", name: "開発" };
      return pass({ event, resolve });
    }
    // 理由を出す (相手のアドレスを相手に返すだけ。本人が何を足せばよいか分かるように)
    if (outside)
      return plain(
        403,
        outside.reason === "host"
          ? `信頼するネットワークの中からでも、この名前ではログインなしで開けません。この名前で開くなら ALLOWED_HOSTS に足してください (docs/install.md)`
          : `信頼するネットワーク (TRUSTED_NETWORKS) の中からでないと開けません (接続元: ${outside.address || "不明"})`,
      );
    return plain(503, "ログインの設定 (OIDC) がまだです");
  }

  const session = find(event.cookies.get(sessionCookie(event.url)));
  if (session) {
    event.locals.user = { subject: session.subject, name: session.name };
    // 使うたびに延ばす (延ばしたときだけ Cookie を書き直す)
    if (session.extended)
      event.cookies.set(
        sessionCookie(event.url),
        session.id,
        cookieOptions(event.url, SESSION_TTL),
      );
    return pass({ event, resolve });
  }

  // 画面の読み込みだけログインへ送る。fetch や SSE は 401 のほうが分かる
  const wantsHtml =
    event.request.headers.get("accept")?.includes("text/html") === true;
  if (event.request.method !== "GET" || !wantsHtml) {
    return new Response("login required", { status: 401 });
  }
  redirect(302, `/auth/login?to=${encodeURIComponent(pathname + search)}`);
};

/**
 * 返す答えはどれも、ほかのサイトの枠 (iframe) の中には出さない (`X-Frame-Options: DENY`。投げて送る 301・302 は本文が無いので付けない)。ログインなしで通す人は
 * Cookie を使わないので、枠に埋めて押させる (クリックジャッキング) と設定を変えさせられるため
 */
export const handle: Handle = async (input) => {
  const res = await guard(input);
  try {
    res.headers.set("x-frame-options", "DENY");
    return res;
  } catch (err) {
    // headers を書き換えられない答え (fetch の答えをそのまま返したものなど) は、写して付ける
    if (!(err instanceof TypeError)) throw err;
    const copy = new Response(res.body, res);
    copy.headers.set("x-frame-options", "DENY");
    return copy;
  }
};
