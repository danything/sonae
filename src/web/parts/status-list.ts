/**
 * **受信の状態** (`StatusList.svelte` を写したもの。説明はそちら)。画面への配信 (SSE) と、情報源ごとの受信と、中継の源。
 * 「出典と注意」の窓と、受信に問題があるときの注意の印のメニューに出す。props は `getters()` の形で受ける
 */
import {
  SOURCE_LABEL,
  sourceInTrouble,
  sourceStateText,
  transportText,
} from "#lib/format.ts";
import type { SourceStatus } from "#lib/model.ts";
import {
  RELAY_LABEL,
  RELAY_VIA,
  relayInTrouble,
  relayStateText,
} from "#lib/relay-view.ts";
import type { RelayStatus } from "#lib/relay.ts";

import { h } from "../h.ts";
import { list } from "../list.ts";
import { show } from "../page/dom.ts";

export interface StatusListProps {
  connected: boolean;
  statuses: SourceStatus[];
  relay: RelayStatus[];
}

const cls = (base: string, bad: boolean) => (bad ? `${base} bad` : base);

export function statusList(props: StatusListProps): HTMLDListElement {
  const dl = h(
    "dl",
    { class: "side-list status c-status", "data-testid": "status" },
    h(
      "div",
      { class: "side-item static" },
      h("dt", null, "画面への配信 ", h("span", { class: "via" }, "SSE")),
      h(
        "dd",
        { class: () => cls("side-sub", !props.connected) },
        () => (props.connected ? "受信中" : "再接続しています"),
      ),
    ),
  );
  const end = document.createTextNode("");
  dl.append(end);
  list(
    dl,
    () => props.statuses,
    (s) => s.id,
    (s) => {
      const via = () =>
        s.value.state === "off" ? "" : transportText(s.value.transport);
      const dt = h("dt", null, () => `${SOURCE_LABEL[s.value.id] ?? s.value.id} `);
      show(dt, () => via() !== "", () => h("span", { class: "via" }, via));
      return h(
        "div",
        {
          class: "side-item static",
          title: () => s.value.lastError || undefined,
        },
        dt,
        h(
          "dd",
          { class: () => cls("side-sub num", sourceInTrouble(s.value)) },
          () => sourceStateText(s.value),
        ),
      );
    },
    end,
  );
  show(
    dl,
    () => props.statuses.length === 0,
    () =>
      h(
        "div",
        { class: "side-item static" },
        h("dt", { class: "muted" }, "受信を開始していません"),
      ),
    end,
  );
  list(
    dl,
    () => props.relay.filter((r) => r.state !== "idle"),
    (r) => r.id,
    (r) =>
      h(
        "div",
        { class: "side-item static", "data-testid": "relay-status" },
        h(
          "dt",
          null,
          () => `${RELAY_LABEL[r.value.id] ?? r.value.id} `,
          h("span", { class: "via" }, RELAY_VIA),
        ),
        h(
          "dd",
          { class: () => cls("side-sub num", relayInTrouble(r.value)) },
          () => relayStateText(r.value),
        ),
      ),
  );
  return dl;
}
