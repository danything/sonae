/**
 * 窓の組 (`data-mount="dialogs"`)。「出典と注意」・「強震モニタ」・「通知」(ログインしているときだけ) の 3 つを、
 * +page.svelte と同じ並びで描く。開け閉めは `state.ts`。
 *
 * - 「出典と注意」は URL の `about=1` で開く。閉じたら `about` を外した URL に置き換える (履歴を足さず、位置もそのまま)
 * - HTML だけで書いたボタンは `data-dialog-open="push|kmoni"` を付ければ、押したときに開く (ヘッダー・メニュー・下のタブなど)
 * - 強震モニタの窓を閉じてフォーカスが body に落ちたら、地図へ移す
 */
import { viewHref } from "#lib/view.ts";

import type { App } from "../app.ts";
import { mount as mountKmoni } from "../kmoni/dialog.ts";
import { mount as mountPush } from "../settings/push.ts";
import { effect, onCleanup, root, untrack } from "../signal.ts";
import { mount as mountAbout } from "./about.ts";
import {
  aboutOpen,
  type DialogName,
  focusMapIfLost,
  kmoniFeed,
  kmoniMiniPref,
  kmoniOpen,
  openDialog,
  pushOpen,
  setKmoniMini,
} from "./state.ts";

export function mount(el: HTMLElement, app: App): () => void {
  return root((dispose) => {
    const { router, live, alerter } = app;
    effect(() => {
      aboutOpen.value = router.url.value.searchParams.has("about");
    });
    // サーバー (About.cshtml) が閉じた形の「出典と注意」を描いている。TS が描き直すので外す (配線の組が bind に移すまで)
    el.querySelector(":scope > dialog.c-about")?.remove();
    // 部品はそれぞれの root を持つので、止めるのはここで束ねる
    onCleanup(
      mountAbout(el, {
        open: () => aboutOpen.value,
        onclose: () =>
          void router.goto(
            viewHref(router.url.peek().searchParams, { about: null }),
            { reset: false, replace: true },
          ),
        connected: () => live.connected,
        statuses: () =>
          live.seeded ? live.statuses : app.data.value.snapshot.statuses,
        relay: () => (live.seeded ? live.relay : app.data.value.snapshot.relay),
        voiceCredits: () => alerter.credits,
      }),
    );
    onCleanup(
      mountKmoni(el, {
        open: () => kmoniOpen.value,
        onclose: () => (kmoniOpen.value = false),
        feed: kmoniFeed(),
        mini: () => kmoniMiniPref.value,
        setMini: setKmoniMini,
      }),
    );
    if (untrack(() => app.data.value.user))
      onCleanup(
        mountPush(el, {
          open: () => pushOpen.value,
          onclose: () => (pushOpen.value = false),
          alerter,
        }),
      );

    let wasOpen = false;
    effect(() => {
      const open = kmoniOpen.value;
      if (wasOpen && !open) focusMapIfLost();
      wasOpen = open;
    });

    const onclick = (e: MouseEvent) => {
      const b = (e.target as Element | null)?.closest<HTMLElement>(
        "[data-dialog-open]",
      );
      const name = b?.dataset.dialogOpen;
      if (name === "push" || name === "kmoni") openDialog(name as DialogName);
    };
    document.addEventListener("click", onclick);
    onCleanup(() => document.removeEventListener("click", onclick));
    return dispose;
  });
}
