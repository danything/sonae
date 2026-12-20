/**
 * 気象の報 (記録的短時間大雨情報・気象防災速報・竜巻注意情報・指定河川洪水予報・熱中症警戒アラート・台風情報・
 * 気象解説情報・潮位・天候情報・早期天候情報) の詳しい内容 (Svelte 版の `WeatherDetail`)。
 * 見出しと本文は電文の文のまま出す (言い換えない。docs/design.md の 5 章)
 */
import {
  jst,
  jstFull,
  kindText,
  STATUS_LABEL,
  waterLevelText,
  weatherTitle,
} from "#lib/format.ts";
import {
  isExpired,
  NOTE_KINDS,
  WEATHER_INFO_LABEL,
  type WeatherInfo,
} from "#lib/model.ts";
import { BOSAI_NOTE } from "#lib/notice.ts";
import type { Home } from "#lib/push.ts";

import { type Child, h } from "../h.ts";
import { warningLevel } from "../parts/labels.ts";

import { memo, region } from "./region.ts";
import { typhoonSection } from "./typhoon.ts";

export interface WeatherDetailProps {
  w: WeatherInfo;
  now: number;
  /** 住んでいる地域 (`alerter.prefs.home`。台風の暴風域に入る確率に使う) */
  home: Home | null;
}

function header(w: WeatherInfo, expired: boolean): HTMLElement {
  // 事実は控えた字を「・」でつなぐ (バッジにしない)
  const facts = [
    `${jstFull(w.reportedAt)} 発表`,
    w.validUntil ? `${jst(w.validUntil)} まで有効` : "",
    STATUS_LABEL[w.status],
  ].filter(Boolean);
  return h(
    "header",
    null,
    h("h1", { id: "detail-title" }, weatherTitle(w)),
    h(
      "p",
      { class: "small muted" },
      `${WEATHER_INFO_LABEL[w.kind]}・${facts.join("・")}`,
    ),
    (w.cancelled || expired) &&
      h(
        "p",
        { class: "tags" },
        w.cancelled && h("span", { class: "tag error" }, "取消"),
        expired && [" ", h("span", { class: "tag" }, "有効期限切れ")],
      ),
  );
}

/** 種類・見出し・いまの台風 (実況) */
function lead(w: WeatherInfo): Child[] {
  const t = w.typhoon;
  const typhoonFacts = t
    ? [
        t.nameKana,
        [t.areaClass, t.intensityClass].filter(Boolean).join("で") ||
          t.className,
      ].filter(Boolean)
    : [];
  return [
    w.level !== undefined && w.kindName
      ? h(
          "p",
          null,
          warningLevel({ level: w.level, label: kindText(w.kindName) }),
        )
      : w.kindName && (w.kind === "bosai" || NOTE_KINDS.has(w.kind))
        ? h("p", { class: "small bold" }, w.kindName)
        : null,
    w.source === "jma-bosai" && h("p", { class: "small" }, BOSAI_NOTE),
    w.headline && h("p", { class: "small pre-line" }, w.headline),
    t &&
      h(
        "section",
        null,
        h("h2", null, "いまの台風 (実況)"),
        typhoonFacts.length > 0 &&
          h("p", { class: "small" }, typhoonFacts.join("・")),
        h(
          "dl",
          { class: "small facts" },
          t.remark && [h("dt", null, "備考"), h("dd", null, t.remark)],
          t.location && [
            h("dt", null, "中心"),
            h(
              "dd",
              null,
              `${t.location}${t.lat !== undefined && t.lon !== undefined ? ` (北緯 ${t.lat} 度・東経 ${t.lon} 度)` : ""}`,
            ),
          ],
          (t.direction || t.speed) && [
            h("dt", null, "進み方"),
            h("dd", null, [t.direction, t.speed].filter(Boolean).join("・")),
          ],
          t.pressureHpa !== undefined && [
            h("dt", null, "中心気圧"),
            h("dd", null, `${t.pressureHpa} hPa`),
          ],
          t.maxWindMs !== undefined && [
            h("dt", null, "最大風速"),
            h(
              "dd",
              null,
              `${t.maxWindMs} m/s${t.maxGustMs !== undefined ? ` (最大瞬間風速 ${t.maxGustMs} m/s)` : ""}`,
            ),
          ],
        ),
      ),
  ];
}

/** 節・本文・観測所の水位・地域 */
function rest(w: WeatherInfo): Child[] {
  // 地域は府県予報区・一次細分区域等・市町村等が混ざるので、名前の並びだけ出す (洪水予報は河川)
  const areas = [...new Set(w.areas.map((a) => a.name))];
  return [
    (w.sections ?? []).map((s) =>
      h(
        "section",
        null,
        h("h2", null, s.title),
        h("p", { class: "small pre-line" }, s.lines.join("\n")),
      ),
    ),
    w.text &&
      h(
        "section",
        null,
        h("h2", null, "本文"),
        h("p", { class: "small pre-line" }, w.text),
      ),
    // 指定河川洪水予報の観測所ごとの実況と予想の水位 (電文の値のまま。docs/design.md の 2.8)
    w.stations &&
      w.stations.length > 0 &&
      h(
        "section",
        { "data-testid": "flood-stations" },
        h("h2", null, "観測所の水位"),
        h(
          "p",
          { class: "small muted" },
          "水位は観測所ごとの基準からの高さで、観測所どうしでは比べられません。下の基準の水位と比べて読んでください。",
        ),
        w.stations.map((s) => [
          h(
            "h3",
            { class: "small bold station" },
            s.name,
            " ",
            h(
              "span",
              { class: "muted" },
              [s.location, s.base ? "基準観測所" : ""]
                .filter(Boolean)
                .join("・"),
            ),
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
                h("th", null, "時刻"),
                h("th", null, "実況・予想"),
                h("th", { class: "num" }, "水位"),
              ),
            ),
            h(
              "tbody",
              null,
              s.levels.map((l) =>
                h(
                  "tr",
                  null,
                  h("td", null, jst(l.time)),
                  h("td", null, kindText(l.label)),
                  h("td", { class: "num" }, waterLevelText(l.m)),
                ),
              ),
            ),
          ),
          s.criteria.length > 0 &&
            h(
              "p",
              { class: "tiny muted" },
              `基準の水位: ${s.criteria
                .map((c) => `${kindText(c.name)} ${waterLevelText(c.m)}`)
                .join("・")}`,
            ),
        ]),
      ),
    areas.length > 0 &&
      h(
        "section",
        null,
        h("h2", null, w.kind === "flood" ? "河川と府県" : "対象の地域"),
        h("p", { class: "small muted" }, areas.join("、")),
      ),
  ];
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ */
export function weatherDetail(props: () => WeatherDetailProps): HTMLDivElement {
  const w = memo(() => props().w);
  const expired = memo(() => isExpired(props().w, props().now));
  const typhoon = memo(() => Boolean(w.value.typhoon));
  return h(
    "div",
    { class: "detail stack c-weather" },
    region(() => header(w.value, expired.value)),
    region(() => lead(w.value)),
    // 台風の予報と確率は、報が替わっても作り直さない (確率を読み直さない)
    region(() =>
      typhoon.value
        ? typhoonSection(() => ({ w: w.value, home: props().home }))
        : null,
    ),
    region(() => rest(w.value)),
  );
}
