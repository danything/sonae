/**
 * 窓の組 (`data-mount="dialogs"`)。「出典と注意」・「強震モニタ」・「通知」(ログインしているときだけ) の 3 つ。
 * サーバー (Razor) が閉じた形で描く。「出典と注意」はそのまま使い (中の値は page の組が bind で入れる)、強震モニタと通知は
 * 中で動くものが多いので TS が描き直す (同じ並びで)。開け閉めは `state.ts`。
 *
 * - 「出典と注意」は URL の `about=1` で開く。閉じたら `about` を外した URL に置き換える (履歴を足さず、位置もそのまま)
 * - HTML だけで書いたボタンは `data-dialog-open="push|kmoni"` を付ければ、押したときに開く (ヘッダー・メニュー・下のタブなど)
 * - 強震モニタの窓を閉じてフォーカスが body に落ちたら、地図へ移す
 */
import { viewHref } from "#lib/view.ts";

import type { App } from "../app.ts";
import { mount as mountKmoni } from "../kmoni/dialog.ts";
import { isPublic } from "../public.ts";
import { mount as mountPush } from "../settings/push.ts";
import { effect, onCleanup, root, untrack } from "../signal.ts";
import { adopt } from "./modal.ts";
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
    const { router, alerter } = app;
    effect(() => {
      aboutOpen.value = router.url.value.searchParams.has("about");
    });
    const about = el.querySelector<HTMLDialogElement>(
      ":scope > dialog.c-about",
    );
    if (about)
      adopt(about, {
        open: () => aboutOpen.value,
        // URL から about を外して閉じたときは、移り直さない
        onclose: () => {
          if (aboutOpen.peek())
            void router.goto(
              viewHref(router.url.peek().searchParams, { about: null }),
              { reset: false, replace: true },
            );
        },
      }).sync();
    // 強震モニタと通知は TS が描き直す (サーバーの閉じた形は JS 無しのときのため)
    el.querySelector(":scope > dialog.c-kmoni")?.remove();
    el.querySelector(":scope > dialog.c-push")?.remove();
    onCleanup(
      mountKmoni(el, {
        open: () => kmoniOpen.value,
        onclose: () => (kmoniOpen.value = false),
        feed: kmoniFeed(),
        mini: () => kmoniMiniPref.value,
        setMini: setKmoniMini,
      }),
    );
    // 公開モードは、ログインなしで通知の窓を出す
    if (isPublic() || untrack(() => app.data.value.user))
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
