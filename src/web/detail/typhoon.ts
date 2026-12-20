/**
 * 台風の詳しい内容の、予報 (予報円・暴風警戒域・強さ) と、住んでいる地域が暴風域に入る確率 (Svelte 版の `TyphoonSection`)。
 * どちらも気象庁の発表の値のまま出す (docs/design.md の 2.8 と 5 章)。確率は通知には使わない
 */
import { jst } from "#lib/format.ts";
import { circleOf } from "#lib/map/typhoon.ts";
import type { TyphoonProbability, WeatherInfo } from "#lib/model.ts";
import type { Home } from "#lib/push.ts";
import {
  homeProbability,
  TYPHOON_PROBABILITY_REFRESH_MS,
  TYPHOON_PROBABILITY_URL,
} from "#lib/typhoon-prob.ts";

import { type Child, h } from "../h.ts";
import { effect, signal } from "../signal.ts";
import { loadCities } from "../state/push-client.ts";

import { memo, region } from "./region.ts";

export interface TyphoonSectionProps {
  w: WeatherInfo;
  /** 住んでいる地域 (`alerter.prefs.home`) */
  home: Home | null;
}

/** 半径 (km)。片寄った円は気象庁の図と同じく、向かい合う 2 つの半径の平均 */
const km = (axes: { km: number; direction?: string }[]) =>
  Math.round(circleOf({ lat: 0, lon: 0 }, axes).km);
/** 「10/1 15:00〜18:00」(終わりは時刻だけ) */
const span = (from: string, to: string) => `${jst(from)}〜${jst(to).slice(-5)}`;

const unit = (name: string, u: string) =>
  h("th", { class: "num" }, name, h("br"), h("span", { class: "muted" }, u));

function forecasts(w: WeatherInfo): Child {
  const fcs = w.typhoonForecasts ?? [];
  if (fcs.length === 0) return null;
  return h(
    "section",
    { class: "c-typhoon", "data-testid": "typhoon-forecasts" },
    h("h2", null, "予報"),
    h(
      "table",
      { class: "small" },
      // 列の幅に収まるよう、単位は見出しの 2 行目に置き、値は数だけにする
      h(
        "thead",
        null,
        h(
          "tr",
          null,
          h("th", null, "時刻"),
          unit("中心気圧", "hPa"),
          unit("最大風速", "m/s"),
          unit("予報円", "km"),
          unit("暴風警戒域", "km"),
        ),
      ),
      h(
        "tbody",
        null,
        fcs.map((f) =>
          h(
            "tr",
            null,
            h("td", { class: "nowrap" }, jst(f.time)),
            h("td", { class: "num" }, f.pressureHpa ?? "—"),
            h("td", { class: "num" }, f.maxWindMs ?? "—"),
            h("td", { class: "num" }, km(f.circle.axes)),
            h(
              "td",
              { class: "num" },
              f.stormWarning ? km(f.stormWarning) : "なし",
            ),
          ),
        ),
      ),
    ),
    h(
      "p",
      { class: "tiny muted" },
      "予報円と暴風警戒域は半径です。予報円は、台風の中心が 70% の確率で入る範囲です。暴風警戒域は、台風の中心が予報円の中に進んだときに暴風域 (風速 25 m/s 以上) に入るおそれのある範囲です。値は気象庁の発表のままです。",
    ),
  );
}

/** `props` は読むたびにいまの値を返す関数。いまの持ち主 (root・effect) の中で呼ぶ。節を 2 つ (無ければ空) 返す */
export function typhoonSection(
  props: () => TyphoonSectionProps,
): DocumentFragment {
  const w = memo(() => props().w);
  const home = memo(() => props().home);
  const homeCode = memo(() => home.value?.code);
  const series = memo(() => w.value.series);
  const normal = memo(() => w.value.status === "normal");

  // 住んでいる地域 (市町村等) が入る、市町村等をまとめた地域 (確率の電文の地域)
  const area = signal<string | null>(null);
  effect(() => {
    const code = homeCode.value;
    area.value = null;
    if (!code) return;
    let gone = false;
    loadCities()
      .then(({ cities }) => {
        if (!gone) area.value = cities[code]?.[4] ?? null;
      })
      .catch(() => {});
    return () => {
      gone = true;
    };
  });

  // その台風のいちばん新しい確率。開いている間は 10 分ごとに読み直す (新しい報が後から届くため)
  const prob = signal<TyphoonProbability | null>(null);
  const loaded = signal(false);
  const failed = signal(false);
  effect(() => {
    const s = series.value;
    const isNormal = normal.value;
    prob.value = null;
    loaded.value = false;
    failed.value = false;
    if (!isNormal) return;
    let gone = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const load = async () => {
      try {
        const r = await fetch(
          `${TYPHOON_PROBABILITY_URL}?series=${encodeURIComponent(s)}`,
        );
        if (!r.ok) throw new Error(String(r.status));
        const body = (await r.json()) as {
          probability: TyphoonProbability | null;
        };
        if (gone) return;
        prob.value = body.probability;
        failed.value = false;
      } catch {
        if (gone) return;
        failed.value = true;
      }
      loaded.value = true;
      timer = setTimeout(load, TYPHOON_PROBABILITY_REFRESH_MS);
    };
    void load();
    return () => {
      gone = true;
      clearTimeout(timer);
    };
  });

  const probability = (): Child => {
    const x = w.value;
    if (
      x.status !== "normal" ||
      x.cancelled ||
      (x.typhoonForecasts ?? []).length === 0
    )
      return null;
    const me = home.value;
    const p = prob.value;
    const a = area.value;
    const mine = p && a && me ? homeProbability(p, a, me.name) : null;
    const note = (text: string) => h("p", { class: "small muted" }, text);
    let inner: Child;
    if (!me)
      inner = note(
        "「通知」で住んでいる地域を選ぶと、その地域が暴風域に入る確率を出します。",
      );
    else if (failed.value && !p)
      inner = note(
        "暴風域に入る確率を読み込めませんでした。10 分後に再試行します。",
      );
    else if (loaded.value && !p)
      inner = note("この台風の暴風域に入る確率は、まだ受けていません。");
    else if (p && mine)
      inner = [
        h(
          "p",
          { class: "small" },
          mine.name,
          " ",
          h("span", { class: "muted" }, `(${jst(p.reportedAt)} 発表)`),
        ),
        mine.zero
          ? h("p", { class: "small" }, "120 時間先まで、どの時間帯も 0% です。")
          : [
              h(
                "table",
                { class: "small" },
                h(
                  "thead",
                  null,
                  h(
                    "tr",
                    null,
                    h("th", null, "期間"),
                    h("th", { class: "num" }, "確率"),
                  ),
                ),
                h(
                  "tbody",
                  null,
                  mine.days.map((d) =>
                    h(
                      "tr",
                      null,
                      h(
                        "td",
                        null,
                        `${d.hours} 時間先まで `,
                        h("span", { class: "muted" }, `(${jst(d.until)})`),
                      ),
                      h("td", { class: "num" }, `${d.p}%`),
                    ),
                  ),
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
                    h("th", null, "3 時間ごと"),
                    h("th", { class: "num" }, "確率"),
                  ),
                ),
                h(
                  "tbody",
                  null,
                  mine.steps.map((s) =>
                    h(
                      "tr",
                      null,
                      h("td", null, span(s.from, s.to)),
                      h("td", { class: "num" }, `${s.p}%`),
                    ),
                  ),
                ),
              ),
              h("p", { class: "tiny muted" }, "ここに無い時間帯は 0% です。"),
            ],
        h(
          "p",
          { class: "tiny muted" },
          "出典：気象庁 (台風の暴風域に入る確率)。この確率では通知しません。暴風の警報は、気象警報・注意報で通知します。",
        ),
      ];
    return h(
      "section",
      { class: "c-typhoon", "data-testid": "typhoon-probability" },
      h("h2", null, "住んでいる地域が暴風域に入る確率"),
      inner,
    );
  };

  const out = document.createDocumentFragment();
  out.append(
    region(() => forecasts(w.value)),
    region(probability),
  );
  return out;
}
