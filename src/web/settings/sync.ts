/**
 * 「通知」の窓の、端末どうしで設定をそろえるところ (`state/sync.ts`)。
 * 初めてそろえるときに違えばどちらを使うかを選ぶ所と、サーバーに覚えた設定を消すボタン
 */
import { differences } from "#lib/sync.ts";

import { h } from "../h.ts";
import { effect, signal } from "../signal.ts";
import type { Alerter } from "../state/alerter.ts";
import { only } from "../page/client.ts";
import { sync } from "../state/sync.ts";
import { when } from "../when.ts";

const button = (text: string, onclick: () => void, testid: string) =>
  h(
    "button",
    { type: "button", class: "secondary", onclick, "data-testid": testid },
    text,
  );

/** どちらの設定を使うかを選ぶ所 (違うときだけ) */
export function syncChoice(alerter: Alerter): Node {
  return when(
    () => sync.state === "ask" && sync.server,
    () => {
      const rows = h("tbody", null);
      effect(() => {
        const server = sync.server;
        if (!server) return;
        const here = { prefs: alerter.prefs, only: only.value };
        rows.replaceChildren(
          ...differences(here, server).map((r) =>
            h(
              "tr",
              null,
              h("th", { scope: "row" }, r[0]),
              h("td", null, r[1]),
              h("td", null, r[2]),
            ),
          ),
        );
      });
      return h(
        "section",
        {
          class: "sync-choice stack",
          "aria-labelledby": "sync-choice",
          "data-testid": "sync-choice",
        },
        h(
          "p",
          { class: "bold", id: "sync-choice" },
          "設定がほかの端末と違います。どちらを使いますか。",
        ),
        h(
          "table",
          { class: "small" },
          h(
            "thead",
            null,
            h(
              "tr",
              null,
              h("td", null),
              h("th", { scope: "col" }, "この端末"),
              h("th", { scope: "col" }, "ほかの端末"),
            ),
          ),
          rows,
        ),
        h(
          "div",
          { class: "cluster" },
          button(
            "この端末の設定にそろえる",
            () => sync.choose("here"),
            "sync-here",
          ),
          button(
            "ほかの端末の設定を使う",
            () => sync.choose("others"),
            "sync-others",
          ),
        ),
      );
    },
  );
}

/** サーバーに覚えた設定を消すボタンと、消した後にもう一度そろえるボタン */
export function syncFoot(): Node {
  const message = signal("");
  const frag = document.createDocumentFragment();
  frag.append(
    when(
      () => sync.state === "synced",
      () =>
        h(
          "div",
          { class: "cluster" },
          button(
            "サーバーに覚えた設定を消す",
            () => void sync.forget().then((r) => (message.value = r)),
            "sync-forget",
          ),
        ),
    ),
    when(
      () => sync.state === "off",
      () =>
        h(
          "div",
          { class: "cluster" },
          button(
            "ほかの端末とそろえる",
            () => {
              message.value = "";
              sync.resume();
            },
            "sync-resume",
          ),
        ),
    ),
    when(
      () => message.value,
      () =>
        h(
          "p",
          { class: "small", role: "status", "data-testid": "sync-status" },
          () => message.value,
        ),
    ),
  );
  return frag;
}
