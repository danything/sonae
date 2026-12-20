/**
 * **受信の状態** (押せない並び。`StatusList.svelte` を写したもの)。画面への配信 (SSE) と、情報源ごとの受信。「出典と注意」の窓の
 * 「受信の状態」にいつも出し、受信に問題があるときだけ出る注意の印のメニューにも出す。
 * ふつうの状態 (受信中) と設定で切ってあるもの (オフ) は控えた字、つながっていないものだけ注意の色の字にする
 * (状態の色は状態だけ)。名前の下に、つなぎ方を小さく添える。その後に、地図のタイルなどの中継の源を、まだ誰も読んでいない
 * ものを除いて並べる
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
import { computed } from "../signal.ts";
import { when } from "./when.ts";

export interface StatusListProps {
  connected: () => boolean;
  statuses: () => SourceStatus[];
  relay: () => RelayStatus[];
}

const sub =
  (bad: () => boolean, extra = "") =>
  () =>
    `side-sub${extra}${bad() ? " bad" : ""}`;

export function statusList(p: StatusListProps): HTMLDListElement {
  const dl = h(
    "dl",
    { class: "side-list status c-status", "data-testid": "status" },
    h(
      "div",
      { class: "side-item static" },
      h("dt", null, "画面への配信 ", h("span", { class: "via" }, "SSE")),
      h("dd", { class: sub(() => !p.connected()) }, () =>
        p.connected() ? "受信中" : "再接続しています",
      ),
    ),
  );
  const empty = when(
    () => p.statuses().length === 0,
    () =>
      h(
        "div",
        { class: "side-item static" },
        h("dt", { class: "muted" }, "受信を開始していません"),
      ),
  );
  // 情報源の行は「受信を開始していません」の目印の前に足す (どちらか一方だけが出る)
  const mark = empty.lastChild;
  dl.append(empty);
  list(
    dl,
    p.statuses,
    (s) => s.id,
    (s) => {
      const via = computed(() =>
        s.value.state === "off" ? "" : transportText(s.value.transport),
      );
      return h(
        "div",
        { class: "side-item static", title: () => s.value.lastError || null },
        h(
          "dt",
          null,
          () => `${SOURCE_LABEL[s.value.id] ?? s.value.id} `,
          when(
            () => via.value,
            () => h("span", { class: "via" }, () => via.value),
          ),
        ),
        h("dd", { class: sub(() => sourceInTrouble(s.value), " num") }, () =>
          sourceStateText(s.value),
        ),
      );
    },
    mark,
  );
  list(
    dl,
    () => p.relay().filter((r) => r.state !== "idle"),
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
        h("dd", { class: sub(() => relayInTrouble(r.value), " num") }, () =>
          relayStateText(r.value),
        ),
      ),
  );
  return dl;
}
