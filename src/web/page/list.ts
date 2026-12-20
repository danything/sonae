/**
 * 一覧の列 (広い形は右の 1 本、スマホの形は地図の下を窓ごと巻く)。上に種類のチップとカレンダー、その下に一覧か、
 * 選んだときは詳しい内容 (`detail-host.ts`)。いちばん下に注意文と短い出典
 */
import {
  eewMaxIntLine,
  jst,
  jstClock,
  kindText,
  outlookDay,
  placeName,
} from "#lib/format.ts";
import { isUrgentAdvisory, type Tsunami } from "#lib/model.ts";
import { NOTICE, SHORT_CREDIT } from "#lib/notice.ts";
import { OFFICE_PREFIX } from "#lib/view.ts";

import { h } from "../h.ts";
import { icon } from "../icon.ts";
import { list } from "../list.ts";
import { calendar } from "../parts/calendar.ts";
import { warningLevel } from "../parts/labels.ts";
import { searchField } from "../parts/search-field.ts";
import { tsunamiSummary } from "../parts/tsunami-summary.ts";
import { signal, untrack } from "../signal.ts";
import { kindChips, menu } from "./bits.ts";
import { mountDetail } from "./detail-host.ts";
import { getters, mark, show } from "./dom.ts";
import type { Page } from "./state.ts";
import { createTimeline, renderTimeline } from "./timeline.ts";

/** `col` は一覧の列の枠 (`[data-slot="list"]`)。一覧の箱 (`#list`) を返す */
export function mountList(col: HTMLElement, p: Page): HTMLElement {
  // サーバー (Slices/List.cshtml) が描いた中身は、bind で埋める形 (TS の配線) に移るまで、ここで描き直す (二重に描かない)
  col.replaceChildren();
  const timeline = createTimeline(p);

  // ---- カレンダー ----
  const marks = () =>
    new Map(timeline.value.map((g) => [g.day, g.rows.length] as const));
  const calMenu = signal(false);
  async function pickDay(day: string): Promise<void> {
    p.picked.value = day;
    calMenu.value = false;
    if (p.v.peek().selected) await p.goBack();
    await Promise.resolve();
    document.getElementById(`day-${day}`)?.scrollIntoView({ block: "start" });
  }

  // 広い形: 種類で絞るチップと、日付で移るカレンダー (スマホの形では dock のチップ)
  col.append(
    h(
      "div",
      { class: "list-bar", role: "toolbar", "aria-label": "出す種類と日付" },
      kindChips(p, "bar"),
      menu(
        h(
          "button",
          {
            type: "button",
            class: "ghost icon small",
            "aria-label": "日付で移る",
            title: "日付で移る",
            "data-testid": "calendar-open",
          },
          icon("calendar-days"),
        ),
        { open: calMenu, align: "end", nav: true, class: "cal-menu" },
        calendar(
          getters({
            marks,
            today: () => p.today.value,
            pinned: () => p.pinned.value,
            onpick: () => (day: string) => void pickDay(day),
          }),
        ),
      ),
    ),
  );

  const pane = h("section", {
    id: "list",
    class: "list-pane",
    "aria-label": () => (p.v.value.selected ? "詳しい内容" : "一覧"),
    inert: () => (p.phone.value && p.tab.value === "map" ? true : undefined),
    tabindex: "-1",
  });
  col.append(pane);
  pane.append(
    h(
      "div",
      { class: "phone-search" },
      searchField({ value: p.query, onplace: (place) => p.pickPlace(place) }),
    ),
  );
  const foot = h(
    "footer",
    { class: "foot tiny muted" },
    h("p", null, NOTICE),
    h(
      "p",
      null,
      `${SHORT_CREDIT}。全文は`,
      h(
        "a",
        { href: () => p.aboutHref.value, "data-testid": "foot-credits" },
        "「出典と注意」",
      ),
      "にあります。",
    ),
  );
  pane.append(foot);

  // 詳しい内容か一覧
  show(
    pane,
    () => p.v.value.selected !== null,
    () => mountDetail(p),
    foot,
  );
  show(
    pane,
    () => p.v.value.selected === null,
    () => {
      const frag = document.createDocumentFragment();
      const end = mark();
      frag.append(end);
      show(
        frag,
        () => p.hasPinned.value,
        () => pinnedNotices(p),
        end,
      );
      show(
        frag,
        () => p.receiveGap.value !== undefined,
        () => receiveGap(p),
        end,
      );
      show(
        frag,
        () => p.homeOutlook.value !== null && p.shownKind("weather"),
        () => homeOutlook(p),
        end,
      );
      frag.insertBefore(h("h1", { class: "visually-hidden" }, "一覧"), end);
      renderTimeline(frag, timeline, () => emptyState(p), end);
      return frag;
    },
    foot,
  );
  return pane;
}

/**
 * 一覧の先頭に出すもの。いま出ている緊急地震速報・大津波警報・津波警報・特別警報はチップにかかわらず出し、
 * ほかの津波・噴火・お知らせはその種類を出しているときだけ
 */
function pinnedNotices(p: Page): HTMLElement {
  const box = h("div", {
    class: "alerts-in-list stack",
    "data-testid": "pinned",
  });
  const at = () => {
    const m = mark();
    box.append(m);
    return m;
  };
  list(
    box,
    () => p.pinnedEews.value,
    (e) => e.eventId,
    (e) =>
      // 出ている緊急地震速報。自動で開く詳しい内容から離れても、一覧から移れるように置く
      h(
        "a",
        {
          class: "notice warning notice-link",
          href: () => p.hrefOf("eew", e.value.eventId),
          "data-testid": "pinned-eew",
        },
        icon("triangle-alert"),
        h(
          "div",
          null,
          h("p", { class: "bold" }, () =>
            e.value.kind === "warning"
              ? "緊急地震速報 (警報)"
              : "緊急地震速報 (予報)",
          ),
          h(
            "p",
            { class: "small muted" },
            () => `${jstClock(e.value.issuedAt)} 発表`,
          ),
          h("p", { class: "small" }, () =>
            [
              placeName(e.value.hypocenter),
              eewMaxIntLine(e.value),
              e.value.kind === "warning" ? e.value.warnAreas.join("、") : "",
            ]
              .filter(Boolean)
              .join("・"),
          ),
        ),
      ),
    at(),
  );
  // 津波の要約は中身が替わったら作り直す (鍵に中身とリンクを入れる)
  const tsunamiKey = (t: Tsunami) =>
    `${t.id}|${p.hrefOf("tsunami", t.id)}|${JSON.stringify(t)}`;
  const summary = (t: Tsunami) =>
    tsunamiSummary({ tsunami: t, href: p.hrefOf("tsunami", t.id) });
  list(
    box,
    () => p.pinnedTsunamis.value,
    tsunamiKey,
    (t) => untrack(() => summary(t.value)),
    at(),
  );
  list(
    box,
    () => p.specialOffices.value,
    (o) => o.office.code,
    (o) => {
      // 気象の特別警報 (レベル 5)
      const kinds = h("p", { class: "special-kinds" });
      list(
        kinds,
        () => o.value.kinds.filter((k) => k.level === 5),
        (k) => `${k.code}|${k.name}`,
        (k) => warningLevel({ level: 5, label: kindText(k.peek().name) }),
      );
      return h(
        "a",
        {
          class: "notice warning notice-link",
          href: () =>
            p.hrefOf("weather", `${OFFICE_PREFIX}${o.value.office.code}`),
          "data-testid": "special-warning",
        },
        icon("triangle-alert"),
        h(
          "div",
          null,
          h("p", { class: "bold" }, () => `${o.value.office.name}に特別警報`),
          h(
            "p",
            { class: "small muted" },
            () => `${jst(o.value.reportedAt)} 更新`,
          ),
          kinds,
          h("p", { class: "small" }, () =>
            o.value.kinds
              .filter((k) => k.level === 5)
              .flatMap((k) => k.areas.map((a) => a.name))
              .filter((n, i, all) => all.indexOf(n) === i)
              .join("、"),
          ),
        ),
      );
    },
    at(),
  );
  list(
    box,
    () => p.otherTsunamis.value,
    tsunamiKey,
    (t) => untrack(() => summary(t.value)),
    at(),
  );
  list(
    box,
    () => p.shownVolcanoAlerts.value,
    (x) => x.id,
    (x) =>
      h(
        "a",
        {
          class: "notice warning notice-link",
          href: () => p.hrefOf("volcano", x.value.id),
        },
        icon("triangle-alert"),
        h(
          "div",
          null,
          h("p", { class: "bold" }, () =>
            x.value.code === "VFVO56"
              ? `噴火速報 ${x.value.volcanoes.map((a) => a.name).join("・")}`
              : x.value.title,
          ),
          h(
            "p",
            { class: "small muted" },
            () => `${jst(x.value.reportedAt)} 発表`,
          ),
          h("p", { class: "small" }, () => x.value.headline),
        ),
      ),
    at(),
  );
  list(
    box,
    () => p.shownAdvisories.value,
    (a) => a.id,
    (a) => {
      const urgent = () => isUrgentAdvisory(a.value);
      const link = h(
        "a",
        {
          class: () => `notice notice-link ${urgent() ? "warning" : "info"}`,
          href: () => p.hrefOf("info", a.value.id),
        },
        h(
          "div",
          null,
          h("p", { class: "bold" }, () => a.value.title),
          h(
            "p",
            { class: "small muted" },
            () => `${jst(a.value.reportedAt)} 発表`,
          ),
          h("p", { class: "small" }, () => a.value.headline),
        ),
      );
      show(link, urgent, () => icon("triangle-alert"), link.firstChild);
      show(
        link,
        () => !urgent(),
        () => icon("info"),
        link.firstChild,
      );
      return link;
    },
    at(),
  );
  return box;
}

/**
 * 受けられていない情報源があるとき。一覧の情報がいつまでのものかを取り違えないよう、源といつから受けられていないかを書く。
 * 押すと「出典と注意」の受信の状態
 */
function receiveGap(p: Page): HTMLElement {
  return h(
    "a",
    {
      class: "outlook-line small receive-gap",
      href: () => p.aboutHref.value,
      "data-testid": "receive-gap",
    },
    h(
      "span",
      { class: "bold" },
      h("span", { class: "gap-mark" }, icon("triangle-alert")),
      "受けられていない情報源があります",
    ),
    h(
      "span",
      null,
      () =>
        `${p.receiveGap.value}。この源の情報は、そのときまでに受けたものです。`,
    ),
  );
}

/** 住んでいる地域の警報級の可能性。備えの情報なので、塗らず控えた字の 1 行だけ */
function homeOutlook(p: Page): HTMLElement {
  const o = () => p.homeOutlook.value;
  return h(
    "a",
    {
      class: "outlook-line small",
      href: () => p.hrefOf("weather", `${OFFICE_PREFIX}${o()?.office ?? ""}`),
      "data-testid": "home-outlook",
    },
    h("span", { class: "muted" }, "住んでいる地域の警報級の可能性"),
    () =>
      ` ${(o()?.days ?? [])
        .map(
          (d) =>
            `${outlookDay(d.date, p.live.now)} ${d.kinds.map((k) => `${k.name} ${k.rank}`).join("・")}`,
        )
        .join("、")}`,
  );
}

function emptyState(p: Page): HTMLElement {
  const box = h("div", { class: "empty-state" });
  show(
    box,
    () => p.query.value.trim() !== "" || p.only.value !== null,
    () => h("p", { class: "bold" }, "当てはまるものはありません"),
  );
  show(
    box,
    () => !(p.query.value.trim() !== "" || p.only.value !== null),
    () => [
      h("p", { class: "bold" }, "まだ情報を受けていません"),
      h(
        "p",
        { class: "small muted" },
        "受けると、ここに新しい順で並びます。受信に問題があるときは、ヘッダー (スマホの形は下の操作の 1 行) に注意の印が出ます。",
      ),
    ],
  );
  return box;
}
