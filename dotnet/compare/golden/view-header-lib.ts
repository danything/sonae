// 画面の値のうち、ヘッダー・dock・下のタブ・「出典と注意」の受信の状態の分 (Views.Header.cs と同じ形)。
// +page.svelte の trouble・receiveGap・aboutHref・dockPin と、StatusList.svelte の行を TS の lib 関数で作る。
// 受信の状態は Store の golden に無いので、場合 (ViewCase) の statuses・relay で渡す (SAMPLE_STATUSES など)
import { activeEews } from "../../../src/lib/eew.ts";
import {
  receiveGapText,
  SOURCE_LABEL,
  sourceInTrouble,
  sourceStateText,
  transportText,
} from "../../../src/lib/format.ts";
import {
  type Eew,
  isTsunamiActive,
  isTsunamiWarning,
  type OfficeWarnings,
  type SourceStatus,
  type Tsunami,
} from "../../../src/lib/model.ts";
import {
  RELAY_LABEL,
  relayInTrouble,
  relayStateText,
} from "../../../src/lib/relay-view.ts";
import type { RelayStatus } from "../../../src/lib/relay.ts";
import {
  pinFirst,
  readView,
  selectHref,
  viewHref,
} from "../../../src/lib/view.ts";

/** 受信の状態の見本 (受信中・オフ・待機中・再接続中・通行止めの自動の発見・AXIS・取得の間隔) */
export const SAMPLE_STATUSES: SourceStatus[] = [
  {
    id: "jma",
    state: "connected",
    lastSeenAt: "2026-11-12T23:58:01.000Z",
    since: "2026-11-12T20:00:00.000Z",
    transport: { kind: "poll", everyMs: 60_000 },
  },
  {
    id: "wolfx",
    state: "retrying",
    lastSeenAt: "2026-11-12T23:40:00.000Z",
    lastError: "WebSocket が閉じました",
    since: "2026-11-12T23:41:00.000Z",
    transport: { kind: "websocket" },
  },
  {
    id: "p2p",
    state: "connecting",
    since: "2026-11-12T23:50:00.000Z",
    transport: { kind: "websocket" },
  },
  {
    id: "axis",
    state: "connected",
    since: "2026-11-12T20:00:00.000Z",
    transport: { kind: "sse" },
  },
  {
    id: "cwa",
    state: "off",
    reason: "授権碼がありません",
    since: "2026-11-12T20:00:00.000Z",
  },
  {
    id: "jma-bosai-eqvol",
    state: "standby",
    reason: "気象庁 防災情報 XML が取れている間は取得しません",
    since: "2026-11-12T20:00:00.000Z",
    transport: { kind: "poll", everyMs: 30_000 },
  },
  {
    id: "roads",
    state: "connected",
    since: "2026-11-12T20:00:00.000Z",
    lastSeenAt: "2026-11-12T23:30:00.000Z",
    roads: {
      discover: true,
      disasters: ["令和8年熊本地震"],
      manual: 1,
      checkedAt: "2026-11-12T23:30:00.000Z",
    },
    transport: { kind: "poll", everyMs: 1_800_000 },
  },
];

export const SAMPLE_RELAY: RelayStatus[] = [
  { id: "jmatile", state: "ok", lastOkAt: "2026-11-12T23:59:00.000Z" },
  { id: "gsi", state: "idle" },
  {
    id: "gsi-vector",
    state: "failing",
    since: "2026-11-12T23:30:00.000Z",
    lastOkAt: "2026-11-12T23:00:00.000Z",
    staleAt: "2026-11-12T23:31:00.000Z",
  },
  {
    id: "jshis",
    state: "blocked",
    since: "2026-11-12T23:50:00.000Z",
    retryAt: "2026-11-13T00:05:00.000Z",
  },
];

export interface StatusRowView {
  key: string;
  tpl?: string;
  label?: string;
  via?: string;
  text?: string;
  class?: string;
  title?: string;
}

/** 受信の状態の行 (Views.cs の StatusRows) */
export function statusRows(
  statuses: SourceStatus[],
  relay: RelayStatus[],
): StatusRowView[] {
  const sources: StatusRowView[] =
    statuses.length === 0
      ? [{ key: "none", tpl: "none" }]
      : statuses.map((s) => {
          const via = s.state === "off" ? "" : transportText(s.transport);
          return {
            key: s.id,
            label: SOURCE_LABEL[s.id] ?? s.id,
            via: via || undefined,
            text: sourceStateText(s),
            class: sourceInTrouble(s) ? "side-sub num bad" : "side-sub num",
            title: s.lastError || undefined,
          };
        });
  return [
    ...sources,
    ...relay
      .filter((r) => r.state !== "idle")
      .map((r) => ({
        key: `relay:${r.id}`,
        tpl: "relay",
        label: RELAY_LABEL[r.id] ?? r.id,
        text: relayStateText(r),
        class: relayInTrouble(r) ? "side-sub num bad" : "side-sub num",
      })),
  ];
}

/** ヘッダー・dock・about の値 (Views.Header.cs の WithHeader と同じ並び) */
export function headerView(
  m: {
    params: URLSearchParams;
    now: number;
    eews: Eew[];
    tsunamis: Tsunami[];
    offices: OfficeWarnings[];
  },
  statuses: SourceStatus[],
  relay: RelayStatus[],
) {
  const selected = readView(m.params).selected;
  const pin = pinFirst(
    activeEews(m.eews, m.now).filter((e) => !e.cancelled),
    m.tsunamis
      .filter((t) => isTsunamiActive(t, m.now))
      .filter(isTsunamiWarning),
    m.offices.filter((o) => o.top === 5).map((o) => o.office),
  );
  const trouble = statuses.some(sourceInTrouble) || relay.some(relayInTrouble);
  return {
    tab: selected ? "list" : "map",
    aboutHref: viewHref(m.params, { about: "1" }),
    trouble: trouble || undefined,
    receiveGap: receiveGapText(statuses, m.now),
    dockPin: pin
      ? {
          href: selectHref(m.params, pin.kind, pin.id),
          label: pin.label,
          class: `dock-quake dock-selected ${pin.red ? "eew-warning" : "eew-forecast"}`,
        }
      : undefined,
    statusRows: statusRows(statuses, relay),
    axisOn:
      statuses.some((s) => s.id === "axis" && s.state !== "off") || undefined,
  };
}
