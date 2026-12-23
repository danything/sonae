/**
 * 端末に覚えるもの (出す種類・検索の言葉・住んでいる地域)。画面の URL には入れず、`/api/page?…&view=1` を読むときだけ
 * `only`・`find`・`home`・`place` で渡す (サーバーの Views.cs の ClientPrefs。絞った一覧・数・チップ・空のときの文・住んでいる地域の
 * 警報級の可能性・早期注意情報の並び・台風の確率をサーバーが作る)。端末の時計も `now` で渡す (「いま出ている」と有効期限は端末の時計で決める)。
 * 公開モードは、サーバーが覚えた 1 つの答えを大勢で使い回すので、端末ごとに違う `now` を送らない。代わりに最後に受けた
 * 番号を `seq`、管理画面の切り替えの番号を `site` で渡し、新しいものが来た後に、来る前の答えを受けないようにする。
 * 地域はコードだけを渡す。付けた名前 (「実家」など) は端末の外に出さず、`nameOutlooks` が画面で当てる
 */
import { readPref } from "#lib/prefs.ts";
import { type Home, placeName } from "#lib/push.ts";
import { type Kind, readOnly } from "#lib/view.ts";

import type { Values } from "../bind.ts";
import { isPublic } from "../public.ts";
import { signal } from "../signal.ts";
import { alerter } from "../state/alerter.ts";
import { live } from "../state/live.ts";

/** 出す種類 (null はすべて。端末に覚える) */
export const only = signal<Kind | null>(readOnly(readPref("list.only")));
/** 検索の欄の字 (広い形とスマホの形の 2 つの欄が同じものを持つ) */
export const query = signal("");

/** `url` の query に、端末に覚えるものと端末の時計を足した `/api/page` の query (先頭の ? 無し) */
function clientSearch(url: URL, now = Date.now()): string {
  const q = new URLSearchParams(url.search);
  if (isPublic()) {
    q.set("seq", String(live.seq));
    if (live.site?.rev) q.set("site", String(live.site.rev));
  } else q.set("now", String(now));
  const o = only.value;
  if (o) q.set("only", o);
  const f = query.value.trim();
  if (f) q.set("find", f);
  // 住んでいる地域は home、ほかの地域とお出かけ先は place (地域の数だけ)
  const { home, places = [] } = alerter.conditions;
  const text = (h: Home) => [h.code, h.office ?? "", h.ichiji ?? ""].join(",");
  if (home) q.set("home", text(home));
  for (const x of places) q.append("place", text(x));
  return q.toString();
}

/** ほかの地域の警報級の可能性の行に、地域の名前を入れる (行の `key` は「府県予報区,一次細分区域」) */
export function nameOutlooks(
  lines: Values[] | undefined,
): Values[] | undefined {
  const { home, places = [] } = alerter.conditions;
  const at = (h: Home) => `${h.office ?? ""},${h.ichiji ?? ""}`;
  return lines?.map((o) => {
    const place = places.find((p) => at(p) === o.key);
    return place && !(home && at(home) === o.key)
      ? { ...o, label: `${placeName(place)}の警報級の可能性` }
      : o;
  });
}

/** `url` に端末に覚えるものを足した URL (`fetchPage` に渡す) */
export function clientUrl(url: URL): URL {
  const u = new URL(url);
  u.search = clientSearch(url);
  return u;
}
