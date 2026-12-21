/**
 * **月のカレンダー** (denpa の `HomeCalendar` と同じ形)。広い形の一覧の列の上のボタンから、メニューで開く。
 * 行のある日は押せてその日の見出しへ送る (行の無い日は控えた字で押せない)。今日は赤い点、選んでいる日は主の色の下線と太字。
 * ‹ › は行のある月と今月だけを行き来する。props は `getters()` の形で受ける
 */
import { monthGrid, monthLabel, stepMonth } from "#lib/calendar.ts";

import { h } from "../h.ts";
import { icon } from "../icon.ts";
import { list } from "../list.ts";
import { show } from "../page/dom.ts";
import { computed, effect, signal, untrack } from "../signal.ts";

export interface CalendarProps {
  /** 日 (`YYYY-MM-DD`) ごとの行の数 */
  marks: Map<string, number>;
  /** 今日 (`YYYY-MM-DD`) */
  today: string;
  /** 選んでいる日 (無ければ null) */
  pinned: string | null;
  onpick: (day: string) => void;
}

const WEEKDAYS = ["日", "月", "火", "水", "木", "金", "土"];

export function calendar(props: CalendarProps): HTMLDivElement {
  const month = signal(
    untrack(() => (props.pinned ?? props.today).slice(0, 7)),
  );
  effect(() => {
    const p = props.pinned;
    if (p !== null) month.value = p.slice(0, 7);
  });
  const months = computed(() =>
    [...new Set([...props.marks.keys(), props.today].map((d) => d.slice(0, 7)))]
      .filter(Boolean)
      .sort(),
  );
  const prev = computed(() => stepMonth(months.value, month.value, -1));
  const next = computed(() => stepMonth(months.value, month.value, 1));
  const weeks = computed(() => monthGrid(month.value));
  const enabled = (day: string) => props.marks.has(day);
  function describe(day: string): string {
    const [, m, d] = day.split("-").map(Number);
    const n = props.marks.get(day);
    return `${m} 月 ${d} 日${day === props.today ? " (今日)" : ""}${n ? `・${n} 件` : "・なし"}`;
  }

  const tbody = h("tbody");
  list(
    tbody,
    () => weeks.value,
    (_, w) => String(w),
    (week) => {
      const tr = h("tr");
      list(
        tr,
        () => week.value,
        (_, d) => String(d),
        (day) => {
          const td = h("td");
          show(
            td,
            () => day.value !== null,
            () => {
              const at = () => day.value ?? "";
              const cls = () =>
                [
                  "cal-day num",
                  at() === props.today ? "today" : "",
                  at() === props.pinned ? "pinned" : "",
                ]
                  .filter(Boolean)
                  .join(" ");
              return h(
                "button",
                {
                  type: "button",
                  class: cls,
                  "aria-label": () => describe(at()),
                  "aria-current": () =>
                    at() === props.today ? "date" : undefined,
                  "aria-disabled": () => String(!enabled(at())),
                  onclick: () => {
                    if (enabled(at())) props.onpick(at());
                  },
                },
                () => Number(at().slice(8)),
              );
            },
          );
          return td;
        },
      );
      return tr;
    },
  );

  return h(
    "div",
    { class: "cal c-cal" },
    h(
      "div",
      { class: "cal-head" },
      h("h2", { class: "side-label", id: "calendar-month" }, () =>
        monthLabel(month.value),
      ),
      h(
        "button",
        {
          type: "button",
          class: "cal-step",
          "aria-label": "前の月",
          disabled: () => prev.value === null,
          onclick: () => {
            const p = prev.peek();
            if (p !== null) month.value = p;
          },
        },
        icon("chevron-left", 1),
      ),
      h(
        "button",
        {
          type: "button",
          class: "cal-step",
          "aria-label": "次の月",
          disabled: () => next.value === null,
          onclick: () => {
            const n = next.peek();
            if (n !== null) month.value = n;
          },
        },
        icon("chevron-right", 1),
      ),
    ),
    h(
      "table",
      { class: "cal-grid", "aria-labelledby": "calendar-month" },
      h(
        "thead",
        null,
        h(
          "tr",
          null,
          WEEKDAYS.map((name) =>
            h("th", { scope: "col", abbr: `${name}曜日` }, name),
          ),
        ),
      ),
      tbody,
    ),
  );
}
