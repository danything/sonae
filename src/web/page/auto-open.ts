/**
 * 自動で開く (読み上げ始めた報と、出た緊急地震速報。docs/ui.md の「自動で開く」。+page.svelte の同じ節を写したもの)
 */
import {
  followsEew,
  isGrave,
  openHref,
  planOpen,
  targetOf,
} from "#lib/auto-open.ts";
import type { View } from "#lib/view.ts";

import { closeDialogs, dialogOpen } from "../dialogs/state.ts";
import { computed, effect, signal, untrack } from "../signal.ts";
import type { Page } from "./state.ts";

type Target = NonNullable<View["selected"]>;

export function mountAutoOpen(p: Page): void {
  const { router, alerter } = p;
  /**
   * 自動で開いたもの。`href` は開いたリンク、`back` と `pushed` は自動で開く前にいた所と履歴を積んだか、
   * `eew` は緊急地震速報を開いたときの識別番号
   */
  const auto = signal<{
    href: string;
    back: string;
    pushed: boolean;
    eew?: string;
  } | null>(null);
  const here = computed(() => {
    const u = router.url.value;
    return `${u.pathname}${u.search}`;
  });
  const autoShown = computed(
    () => auto.value !== null && auto.value.href === here.value,
  );
  /** いま移っている最中の自動で開くリンク (同じ報を続けて開いても履歴を 2 つ積まない) */
  let opening: string | null = null;

  function autoOpen(target: Target, grave: boolean): void {
    const v = p.v.peek();
    const a = auto.peek();
    const own = autoShown.peek() || (a !== null && opening === a.href);
    const selEew = p.selEew.peek();
    const plan = planOpen(target, grave, {
      selected: v.selected,
      auto: own,
      holdingEew:
        selEew !== null &&
        p.pinnedEews.peek().some((e) => e.eventId === selEew.eventId),
      followsHeldEew:
        selEew !== null &&
        target.kind === "quake" &&
        p.snap
          .peek()
          .quakes.some((q) => q.id === target.id && followsEew(q, selEew)),
      dialog: dialogOpen.peek(),
    });
    if (!plan) return;
    if (plan.closeDialog) closeDialogs();
    const href = openHref(p.params.peek(), target, plan.closeDialog);
    if (opening === href) return;
    const same =
      v.selected?.kind === target.kind && v.selected.id === target.id;
    const now = here.peek();
    if (!same) {
      const prev = own ? a : null;
      auto.value = {
        href,
        back: prev?.back ?? now,
        pushed: prev?.pushed ?? !plan.replace,
        ...(target.kind === "eew" ? { eew: target.id } : {}),
      };
    } else if (a?.href === now) {
      // もう開いているものの上の窓を閉じただけ。自動で開いたものなら、URL が替わるので控えも合わせる
      auto.value = { ...a, href };
    }
    // 地図は選んだものが替わったので、いつもの決まりでその報へ寄る (スマホの形でもタブは替えない)
    opening = href;
    void router
      .goto(href, { reset: false, replace: plan.replace })
      .catch(() => {})
      .finally(() => {
        if (opening === href) opening = null;
      });
  }

  // 読み上げ始めた報 (読み上げがオンのときだけ呼ばれる)
  effect(() => {
    alerter.onread = (n) => {
      const target = targetOf(n.url);
      if (target) autoOpen(target, isGrave(n));
    };
    return () => {
      alerter.onread = undefined;
    };
  });

  /** 開いた緊急地震速報 (識別番号と警報か予報か。予報から警報に上がったら、もう一度開く) */
  const openedEews = new Set<string>();
  // 出た緊急地震速報は、読み上げがオフでも開く (命に関わるので、人がほかのものを見ていても切り替える)
  effect(() => {
    const fresh = p.pinnedEews.value.filter(
      (e) => !openedEews.has(`${e.eventId}:${e.kind}`),
    );
    if (fresh.length === 0) return;
    for (const e of fresh) openedEews.add(`${e.eventId}:${e.kind}`);
    // 幾つか同時に出たら、警報を先に開く (ほかは一覧の先頭に貼ってある)
    const first = fresh.find((e) => e.kind === "warning") ?? fresh[0];
    if (first)
      untrack(() => autoOpen({ kind: "eew", id: first.eventId }, true));
  });

  // 自動で開いた緊急地震速報が出ている間を過ぎたら、人が動かしていなければ元の所へ戻る
  effect(() => {
    const a = auto.value;
    if (!a?.eew || !autoShown.value) return;
    const id = a.eew;
    if (p.liveEews.value.some((e) => e.eventId === id)) return;
    untrack(() => {
      auto.value = null;
      if (a.pushed) history.back();
      else void router.goto(a.back, { reset: false, replace: true });
    });
  });
}
