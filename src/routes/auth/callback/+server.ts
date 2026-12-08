import { redirect } from "@sveltejs/kit";

import {
  complete,
  enabled,
  readPending,
  redirectUri,
  safeReturn,
} from "#lib/server/oidc.ts";
import { plain } from "#lib/server/request.ts";
import {
  cookieOptions,
  create,
  pendingCookie,
  SESSION_TTL,
  sessionCookie,
} from "#lib/server/session.ts";
import { siteOrigin } from "#lib/server/site.ts";

import type { RequestHandler } from "./$types";

// 人が見る画面。何が起きたか読めないと、設定のどこが悪いのか追えない
const failed = (message: string) =>
  plain(403, `ログインできませんでした: ${message}`);

/** IdP から戻ってくるところ。state が合うことが「自分が始めたログイン」の証拠。 */
export const GET: RequestHandler = async ({ url, cookies }) => {
  if (!enabled()) return plain(404, "OIDC が設定されていません");
  const pending = readPending(cookies.get(pendingCookie(url)));
  cookies.delete(pendingCookie(url), { path: "/" });

  const error = url.searchParams.get("error");
  if (error !== null) {
    return failed(
      `${error} ${url.searchParams.get("error_description") ?? ""}`.trim(),
    );
  }
  if (!pending)
    return failed("ログインの途中の控えがありません。もう一度お試しください");
  if (url.searchParams.get("state") !== pending.state)
    return failed("state が合いません");
  const code = url.searchParams.get("code");
  if (!code) return failed("code がありません");

  let who: Awaited<ReturnType<typeof complete>>;
  try {
    who = await complete(code, redirectUri(siteOrigin(url)), pending);
  } catch (cause) {
    console.warn(`[auth] ログインを断りました: ${cause}`);
    return failed(cause instanceof Error ? cause.message : String(cause));
  }
  const session = create(who.subject, who.name);
  console.log(`[auth] ログイン: ${who.name || who.subject}`);
  cookies.set(sessionCookie(url), session.id, cookieOptions(url, SESSION_TTL));
  redirect(303, safeReturn(pending.to));
};
