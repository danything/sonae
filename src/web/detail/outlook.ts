/**
 * 1 つの府県予報区の早期注意情報 (警報級の可能性。Svelte 版の `OutlookSection`)。一次細分区域ごとに、今日から先の日ごとの
 * 「高」「中」の現象を電文の名前のまま並べる。色は付けない (警報・注意報の段の色と取り違えないため。docs/design.md の 2.8)。
 *
 * `outlookDetail` は、警報・注意報の出ていない府県予報区に早期注意情報だけを出す詳しい内容 (+page.svelte の分岐の 1 つ)
 */
import { jstDate, jstFull, outlookDay } from "#lib/format.ts";
import {
  type LiftedOffice,
  outlookFor,
  type WarningOutlook,
} from "#lib/model.ts";

import { h } from "../h.ts";

import { memo, region } from "./region.ts";

export interface OutlookSectionProps {
  /** その府県予報区の早期注意情報 (明後日まで・明々後日以降) */
  outlooks: WarningOutlook[];
  now: number;
  /** 住んでいる地域の一次細分区域 (先に出す) */
  home?: string | null;
}

function section(
  outlooks: WarningOutlook[],
  today: string,
  home: string | null,
): HTMLElement {
  // outlookDay は now の日付しか見ないので、今日の 0 時で数える (毎分は描き直さない)
  const now = Date.parse(`${today}T00:00:00+09:00`);
  const office = outlooks[0]?.office.code ?? null;
  // 一次細分区域ごと。電文の並びのまま (住んでいる地域を先に)
  const seen = new Map<string, string>();
  for (const o of outlooks)
    for (const a of o.areas) if (!seen.has(a.code)) seen.set(a.code, a.name);
  const areas = [...seen]
    .map(([code, name]) => ({
      code,
      name,
      days: outlookFor(outlooks, { office, ichiji: code }).filter(
        (d) => d.date >= today,
      ),
    }))
    .sort((a, b) => Number(b.code === home) - Number(a.code === home));
  const latest = outlooks.reduce(
    (t, o) => (Date.parse(o.reportedAt) > Date.parse(t) ? o.reportedAt : t),
    outlooks[0]?.reportedAt ?? "",
  );
  return h(
    "section",
    { class: "c-outlook" },
    h("h2", null, "警報級の可能性 (早期注意情報)"),
    h(
      "p",
      { class: "small muted" },
      `${latest ? `${jstFull(latest)} 発表・` : ""}警報を出す可能性が「高」「中」の日だけを並べます`,
    ),
    areas.every((a) => a.days.length === 0)
      ? h(
          "p",
          { class: "small" },
          "この先、警報級の可能性が「高」「中」の日はありません。",
        )
      : h(
          "dl",
          { class: "small facts" },
          areas
            .filter((a) => a.days.length > 0)
            .map((a) => [
              h("dt", null, a.name),
              h(
                "dd",
                null,
                a.days.map((d) =>
                  h(
                    "span",
                    { class: "day" },
                    `${outlookDay(d.date, now)} ${d.kinds.map((k) => `${k.name} ${k.rank}`).join("・")}`,
                  ),
                ),
              ),
            ]),
        ),
  );
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ */
export function outlookSection(
  props: () => OutlookSectionProps,
): DocumentFragment {
  const outlooks = memo(() => props().outlooks);
  const today = memo(() => jstDate(props().now));
  const home = memo(() => props().home ?? null);
  return region(() => section(outlooks.value, today.value, home.value));
}

export interface OutlookDetailProps extends OutlookSectionProps {
  /** 警報・注意報が解除された府県予報区なら、その解除 */
  lifted?: LiftedOffice | null;
}

/** 警報・注意報の出ていない府県予報区の、早期注意情報だけの詳しい内容 (住んでいる地域の 1 行から開く) */
export function outlookDetail(props: () => OutlookDetailProps): HTMLDivElement {
  const name = memo(() => props().outlooks[0]?.office.name);
  const lifted = memo(() => props().lifted ?? null);
  return h(
    "div",
    { class: "detail stack" },
    h(
      "header",
      null,
      h(
        "h1",
        { id: "detail-title" },
        () => `${name.value ?? ""}の警報級の可能性`,
      ),
      h("p", { class: "small muted" }, () => {
        const l = lifted.value;
        return l
          ? `警報・注意報は ${jstFull(l.reportedAt)} に解除されました`
          : "いま出ている警報・注意報はありません";
      }),
    ),
    outlookSection(props),
  );
}
