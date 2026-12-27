/**
 * 一覧の行を押したとき、読み終えるまで出しておく詳しい内容 (先出し)。行にいま出ている字とラベルだけを、
 * サーバーが描いた型 (Slices/List.cshtml の `data-peek`) に写す。読み終えたら、届いた HTML が替わりに入る
 */
import { UNSELECT, viewHref } from "#lib/view.ts";

import type { Page } from "./state.ts";

/** `to` へ移る行が一覧に出ていれば、先に出す HTML。無ければ空 (いまの画面のまま待つ) */
export function peekOf(shell: HTMLElement, p: Page, to: URL): string {
  const row = [
    ...shell.querySelectorAll<HTMLAnchorElement>('a[data-testid="row"]'),
  ].find((a) => a.href === to.href);
  const type = shell.querySelector<HTMLTemplateElement>("template[data-peek]");
  if (!row || !type) return "";
  // いま出ている緊急地震速報と、訓練・試験の報は、本物の箱や訓練の印の前に別の形を見せない
  const eew = to.searchParams.get("e");
  if (
    eew &&
    (p.liveEews.peek().some((e) => e.eventId === eew) ||
      !row.closest<HTMLElement>("[data-key]")?.dataset.key?.endsWith("-normal"))
  )
    return "";
  const box = document.createElement("div");
  box.append(type.content.cloneNode(true));
  const at = (sel: string) => box.querySelector(sel) as HTMLElement;
  const text = (sel: string) => row.querySelector(sel)?.textContent ?? "";
  at('[data-testid="back"]').setAttribute(
    "href",
    viewHref(to.searchParams, { ...UNSELECT }),
  );
  at("h1").textContent = text(".row-name");
  at("header .muted").textContent = [text(".t-time"), text(".row-meta")]
    .filter(Boolean)
    .join("・");
  const copy = (from: string, into: Element, place: "append" | "prepend") => {
    const nodes = [...row.querySelectorAll(from)].map((e) => e.cloneNode(true));
    into[place](...nodes);
    return nodes.length > 0;
  };
  // 震度のラベルは題の左、ほかの段のラベルは題の下 (届く内容と同じ所)
  if (copy(".lead > .int", at("header"), "prepend"))
    at("header > .int").classList.replace("md", "lg");
  for (const [from, sel] of [
    [".tags > .tag", ".tags"],
    [".lead > .level-label", ".level"],
  ] as const)
    if (!copy(from, at(sel), "append")) at(sel).remove();
  return box.innerHTML;
}
