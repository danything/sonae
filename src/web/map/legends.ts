/**
 * 右下の操作の上に積む凡例と一言 (QuakeMap.svelte のテンプレートの同じ所を写したもの)。並びは下から、
 * 操作の 1 行・凡例・知らせ (column-reverse)。古いものをいまのものと取り違えないよう、気象庁の図は時刻をいつも出す
 */
import { jst } from "#lib/format.ts";
import {
  ashExpired,
  ashExplain,
  ashLegend,
  ashWindowTitle,
} from "#lib/map/ash.ts";
import {
  hoursAhead,
  NOWC_PAGE,
  RASRF_LEGEND,
  RASRF_PAGE,
  stampIso,
} from "#lib/map/nowc.ts";
import { LOOP_SLOTS, slotName } from "#lib/map/rain-loop.ts";
import { RAIN_CREDIT, RAIN_LEGEND, RAIN_PAGE, rainIso } from "#lib/map/rain.ts";
import {
  RISK_CREDIT,
  RISK_LEGEND,
  RISK_PAGE,
  riskIso,
  RIVER_CALM_COLOR,
} from "#lib/map/risk.ts";
import { SNOW_FALL_HOURS, SNOW_PAGE } from "#lib/map/snow.ts";
import { ROAD_SPEED_MAXZOOM } from "#lib/map/style.ts";
import { relayInTrouble, relayNote } from "#lib/relay-view.ts";

import { type Child, h } from "../h.ts";
import { list } from "../list.ts";
import { icon } from "../icon.ts";
import { computed, type ReadSignal, type Signal } from "../signal.ts";
import { type MapCtx, sig } from "./context.ts";
import { each, swap, when } from "./dom.ts";
import { pickHazard, pickSnowHours } from "./hazard-menu.ts";
import type { Weather } from "./layers-weather.ts";

/** 低い地図 (スマホの形の一覧のタブで上に残す地図) では、隠していることの一言が震央や丸を覆うので出さない */
const NOTE_MIN_HEIGHT = 420;

/** 古い・読めないときの印。字は本文の色のまま、アイコンだけ注意の色 (denpa の 6 章「通知」) */
const warnMark = () =>
  h("span", { class: "warn-mark" }, icon("triangle-alert"));

/** 新しいタブで開くリンク */
const link = (href: string, text: string) =>
  h("a", { href, target: "_blank", rel: "noopener" }, text);

/** 色の見本と名前の並び */
const swatch = (color: string) => {
  const el = h("span", { class: "rain-swatch" });
  el.style.background = color;
  return el;
};

/** 時刻などの 1 行 (中身の形が替わったら描き直す) */
interface Line {
  cls: string;
  warn?: boolean;
  text: string;
}
function line(testid: string | undefined, read: () => Line): Node {
  return swap(
    () => sig(read()),
    (key) => {
      const l = JSON.parse(key)[0] as Line;
      return h(
        "p",
        { class: l.cls, "data-testid": testid },
        l.warn ? [warnMark(), ` ${l.text}`] : l.text,
      );
    },
  );
}

/** 何時何分か (読み込みの間の 1 行は共通) */
const loading = (): Line => ({ cls: "small muted", text: "読み込んでいます…" });

/** ‹ › で動かす 1 行 */
function stepper(
  prev: { label: string; testid: string },
  next: { label: string; testid: string },
  step: Signal<number>,
  count: () => number,
  middle: () => string,
): HTMLElement {
  return h(
    "div",
    { class: "forecast-step" },
    h(
      "button",
      {
        type: "button",
        class: "ghost small step",
        "aria-label": prev.label,
        disabled: () => step.value <= 0,
        onclick: () => {
          step.value = Math.max(0, step.peek() - 1);
        },
        "data-testid": prev.testid,
      },
      "‹",
    ),
    h("span", { class: "small" }, middle),
    h(
      "button",
      {
        type: "button",
        class: "ghost small step",
        "aria-label": next.label,
        disabled: () => step.value >= count() - 1,
        onclick: () => {
          step.value = Math.min(count() - 1, step.peek() + 1);
        },
        "data-testid": next.testid,
      },
      "›",
    ),
  );
}

export function legends(
  ctx: MapCtx,
  w: Weather,
  locateNote: ReadSignal<string>,
): Child[] {
  const { p, hazard } = ctx;
  /** 通れた道 (目安) の線が、いまのズームで地図に描かれているか */
  const roadSpeedDrawn = computed(
    () => ctx.roadSpeedShown.value && ctx.zoom.value < ROAD_SPEED_MAXZOOM,
  );
  /** 隠していることの一言の「何を選んでいる間か」とわけ */
  const focusWhat = computed(() =>
    ctx.quakeShown.value ? "地震" : "降灰予報",
  );
  const focusWhy = computed(() =>
    ctx.quakeShown.value
      ? "震度の色と重なるため"
      : "降灰の範囲の色と重なるため",
  );
  const tall = () => ctx.boxHeight.value >= NOTE_MIN_HEIGHT;
  /** 見えている層の源のうち、配信元から取れていないものの注 (1 つ 1 文) */
  const relayNotes = computed(() =>
    p.relay.value
      .filter((s) => ctx.relayUsed.value.has(s.id) && relayInTrouble(s))
      .map((s) => ({ id: s.id, text: relayNote(s) ?? "" })),
  );
  /** 気象庁のタイルと時刻の表が取れていないか (時刻の凡例の「◯分ごとに更新」を出さない) */
  const jmaTrouble = computed(() =>
    p.relay.value.some((s) => s.id === "jmatile" && relayInTrouble(s)),
  );
  const every = (minutes: string) =>
    jmaTrouble.value ? "新しいものを取れていません" : minutes;

  /** 気象庁の図の凡例の下に書く、隠している層と戻し方 */
  const overlayHides = () =>
    h(
      "p",
      { class: "tiny muted", "data-testid": "hazard-hidden" },
      () =>
        `色がぶつからないよう、警報・注意報の塗り${roadSpeedDrawn.value ? "・通れた道 (目安) の線" : ""}を隠しています (特別警報・緊急地震速報は縁取りで出します)。「なし」に戻すと元に戻ります。`,
    );
  /** 地震か降灰予報の範囲を見ている間に、選んだ気象庁の図 (`what`) を隠していることと戻し方 */
  const focusHides = (what: string, testid: string) =>
    h(
      "p",
      { class: "map-note tiny muted", "data-testid": testid },
      () =>
        `${focusWhat.value}を選んでいる間は、${what}${ctx.warningsPainted.value ? "と気象警報・注意報の塗り" : ""}を隠しています (${focusWhy.value})${ctx.specialPainted.value ? "。特別警報は縁取りで出します" : ""}。一覧へ戻ると元に戻ります。`,
    );
  /** 凡例か、隠していることの一言か、何も出さないか */
  const legendOr = (
    chosen: () => unknown,
    on: () => boolean,
    legend: () => Child,
    hides: () => Child,
  ) =>
    swap(
      () => (chosen() ? (on() ? "on" : tall() ? "note" : false) : false),
      (k) => (k === "on" ? legend() : hides()),
    );

  // ---- 取れていない源の注 ----
  // 見えている層の配信元から、新しいものを取れていないとき。サーバーが覚えていた古いものを出していることと、
  // いつまでに取ったものかを書く (古いものをいまのものと取り違えないため。docs/design.md の 5 章)。低い地図でも出す
  const relayBox = when(
    () => relayNotes.value.length > 0,
    () =>
      h(
        "div",
        { class: "map-note tiny relay-note", "data-testid": "relay-note" },
        each(
          () => relayNotes.value,
          (n) => h("p", null, warnMark(), ` ${n.text}`),
        ),
      ),
  );

  // ---- 公式の凡例 (ハザードマップポータルサイトと J-SHIS の画像)。活断層は凡例の代わりに国土地理院の説明へのリンク ----
  const hazardLegend = when(
    () => w.chosenHazard.value,
    () => {
      const chosen = () => w.chosenHazard.value;
      // 洪水の図の切り替え (浸水の深さ・浸水が続く時間・家屋倒壊等)。1 つだけ選ぶ並び。選び替えても押したボタンを残す
      const variants = h("div", {
        class: "chips variants",
        role: "group",
        "aria-label": "洪水の図",
      });
      list(
        variants,
        () => w.family.value,
        (v) => v.id,
        (v) =>
          h(
            "button",
            {
              type: "button",
              class: "chip",
              "aria-pressed": () => String(hazard.value === v.value.id),
              onclick: () => pickHazard(ctx, v.peek().id),
              "data-testid": `hazard-variant-${v.peek().id}`,
            },
            () => v.value.variant ?? "",
          ),
      );
      return h(
        "figure",
        { class: "legend", "data-testid": "hazard-legend" },
        h("figcaption", { class: "small bold" }, () => chosen()?.title ?? ""),
        when(
          () => w.family.value.length > 0,
          () => variants,
        ),
        swap(chosen, (c) => [
          c.legends.map((l) => [
            l.name ? h("p", { class: "tiny" }, l.name) : null,
            h("img", { src: l.src, alt: l.alt, loading: "lazy" }),
          ]),
          c.about
            ? h(
                "p",
                { class: "tiny" },
                c.about.map((part) =>
                  typeof part === "string" ? part : link(part.href, part.text),
                ),
              )
            : null,
          c.source
            ? h(
                "p",
                { class: "tiny muted" },
                "出典: ",
                link(c.source.href, c.source.text),
                `。${c.caveat ?? ""}`,
              )
            : null,
        ]),
        // 隠している層があることと、戻し方。図が重ならないズーム (活断層の 11 未満) では隠さない
        h("p", { class: "tiny muted", "data-testid": "hazard-hidden" }, () => {
          const line = roadSpeedDrawn.value ? "・通れた道 (目安) の線" : "";
          if (!w.covered.value)
            return `寄せて図が重なると、色がぶつからないよう、警報・注意報と震度の塗り${line}を隠します。`;
          const what = ctx.ashShown.value ? "降灰の範囲" : "震度";
          return `色がぶつからないよう、警報・注意報と${what}の塗り${line}を隠しています (特別警報・緊急地震速報は縁取りで出します)。${
            ctx.focusShown.value
              ? `「なし」に戻すと、${what}の塗りは元に戻ります。警報・注意報の塗りは、一覧へ戻ると元に戻ります。`
              : "「なし」に戻すと元に戻ります。"
          }`;
        }),
      );
    },
  );

  // ---- 雨雲の凡例と、いつの観測か ----
  const rainLegend = legendOr(
    () => hazard.value === "rain",
    () => w.rainOn.value,
    () =>
      h(
        "figure",
        { class: "legend rain-legend", "data-testid": "rain-legend" },
        h("figcaption", { class: "small bold" }, "雨雲 (降水強度 mm/h)"),
        line("rain-time", () => {
          const f = w.rainFrame.value;
          if (f)
            return w.rainOld.value
              ? {
                  cls: "small rain-time",
                  warn: true,
                  text: `${jst(rainIso(f))} の観測です。新しい雨雲を読めていないため、いまの雨ではありません`,
                }
              : {
                  cls: "small rain-time",
                  text: `${jst(rainIso(f))} の観測 (${every("5 分ごとに更新")})`,
                };
          if (w.rainFailed.value)
            return {
              cls: "small rain-time",
              warn: true,
              text: "雨雲を読み込めませんでした。1 分後に再試行します",
            };
          return loading();
        }),
        h(
          "ul",
          { class: "rain-scale" },
          RAIN_LEGEND.map((l) =>
            h(
              "li",
              null,
              swatch(l.color),
              h("span", { class: "tiny" }, l.label),
            ),
          ),
        ),
        h(
          "p",
          { class: "tiny muted" },
          "出典: ",
          link(RAIN_PAGE, RAIN_CREDIT),
          "。先の雨は「雨雲 (いま→予測)」か「今後の雨 (予測)」で見られます。",
        ),
        overlayHides(),
      ),
    () => focusHides("雨雲", "quake-hides-rain"),
  );

  // ---- キキクルの凡例と、いつの判定か ----
  const riskLegend = swap(
    () => {
      const r = w.chosenRisk.value;
      return r ? (w.riskOn.value ? r : tall() ? "note" : false) : false;
    },
    (k) =>
      k === "note"
        ? focusHides("キキクル", "quake-hides-risk")
        : h(
            "figure",
            { class: "legend rain-legend", "data-testid": "risk-legend" },
            h("figcaption", { class: "small bold" }, k.title),
            line("risk-time", () => {
              const f = w.riskFrame.value;
              if (f && w.riskReady.value)
                return w.riskOld.value
                  ? {
                      cls: "small rain-time",
                      warn: true,
                      text: `${jst(riskIso(f))} の危険度です。新しいキキクルを読めていないため、いまの危険度ではありません`,
                    }
                  : {
                      cls: "small rain-time",
                      text: `${jst(riskIso(f))} の危険度 (${every("10 分ごとに更新")})`,
                    };
              if (w.riskFailed.value)
                return {
                  cls: "small rain-time",
                  warn: true,
                  text: "キキクルを読み込めませんでした。1 分後に再試行します",
                };
              return loading();
            }),
            h(
              "ul",
              { class: k.draw === "river" ? "risk-scale river" : "risk-scale" },
              RISK_LEGEND.map((l) =>
                h(
                  "li",
                  null,
                  swatch(l.color),
                  h(
                    "span",
                    { class: "tiny" },
                    `${l.label} `,
                    h("span", { class: "muted" }, `(${l.level})`),
                  ),
                ),
              ),
              k.draw === "river"
                ? h(
                    "li",
                    null,
                    swatch(RIVER_CALM_COLOR),
                    h("span", { class: "tiny" }, "今後の情報等に留意"),
                  )
                : null,
            ),
            k.draw === "river"
              ? [
                  h("p", { class: "tiny muted" }, k.about),
                  h(
                    "p",
                    { class: "tiny muted" },
                    "洪水予報の中身は、一覧の「気象」で読めます。",
                  ),
                ]
              : h(
                  "p",
                  { class: "tiny muted" },
                  `${k.about}色が無い所は「今後の情報等に留意」です。`,
                ),
            h(
              "p",
              { class: "tiny muted" },
              "出典: ",
              link(RISK_PAGE, RISK_CREDIT),
            ),
            overlayHides(),
          ),
  );

  // ---- 雷・竜巻の凡例と、いつの解析か ----
  const nowcLegend = swap(
    () => {
      const n = w.chosenNowc.value;
      return n
        ? w.nowcOn.value
          ? n
          : tall()
            ? `note:${n.label}`
            : false
        : false;
    },
    (k) =>
      typeof k === "string"
        ? focusHides(k.slice(5).replace(/ \(.*\)$/, ""), "quake-hides-nowc")
        : h(
            "figure",
            { class: "legend rain-legend", "data-testid": "nowc-legend" },
            h("figcaption", { class: "small bold" }, k.title),
            line("nowc-time", () => {
              const f = w.nowcFrame.value;
              if (f && w.nowcReady.value)
                return w.nowcOld.value
                  ? {
                      cls: "small rain-time",
                      warn: true,
                      text: `${jst(stampIso(f.validtime))} の解析です。新しい解析を読めていないため、いまのものではありません`,
                    }
                  : {
                      cls: "small rain-time",
                      text: `${jst(stampIso(f.validtime))} の解析 (${every("10 分ごとに更新")})`,
                    };
              if (w.nowcFailed.value)
                return {
                  cls: "small rain-time",
                  warn: true,
                  text: `${k.label.replace(/ \(.*\)$/, "")}の解析を読み込めませんでした。1 分後に再試行します`,
                };
              return loading();
            }),
            h(
              "ul",
              { class: "risk-scale" },
              k.legend.map((l) =>
                h(
                  "li",
                  null,
                  swatch(l.color),
                  h(
                    "span",
                    { class: "tiny" },
                    `${l.label} `,
                    h("span", { class: "muted" }, `(${l.note})`),
                  ),
                ),
              ),
            ),
            h("p", { class: "tiny muted" }, k.about),
            h(
              "p",
              { class: "tiny muted" },
              "出典: ",
              link(NOWC_PAGE, k.credit),
            ),
            overlayHides(),
          ),
  );

  // ---- 雨雲 (いま→予測) の凡例 ----
  // いまの観測と、1〜3 時間先の予測を順に見せる。いまと予測を取り違えないよう、見せている枚 (「いま」「+1 時間」) と
  // 時刻を大きく出す。並びのボタンで枚を選ぶと、自動で替えるのは止まる (docs/map.md の「雨雲 (いま→予測)」)。
  // 枚が替わるたびに読み上げると止まらないので、aria-live は付けない
  const slotLabel = (s: number) =>
    slotName(s, s === 0 ? null : (w.loopFrames.value[s - 1] ?? null));
  const loopBody = () =>
    swap(
      () =>
        w.loopSlots.value.some(Boolean)
          ? "slots"
          : w.rainFailed.value || w.forecastFailed.value
            ? "failed"
            : "wait",
      (k) =>
        k === "failed"
          ? h(
              "p",
              { class: "small rain-time", "data-testid": "loop-time" },
              warnMark(),
              " 雨雲を読み込めませんでした。1 分後に再試行します",
            )
          : k === "wait"
            ? h(
                "p",
                { class: "small muted", "data-testid": "loop-time" },
                "読み込んでいます…",
              )
            : [
                h(
                  "div",
                  { class: "loop-head" },
                  h(
                    "p",
                    {
                      class: "loop-time",
                      "data-testid": "loop-time",
                      "data-forecast": () =>
                        w.loopStep.value > 0 ? "" : undefined,
                    },
                    h("span", { class: "loop-kind tiny bold" }, () =>
                      w.loopStep.value === 0 ? "観測" : "予測",
                    ),
                    h("span", { class: "loop-when bold" }, () =>
                      slotName(w.loopStep.value, w.loopFrame.value),
                    ),
                  ),
                  h(
                    "button",
                    {
                      type: "button",
                      class: "ghost small loop-play",
                      "aria-label": () =>
                        w.loopPlaying.value
                          ? "自動で替えるのを止める"
                          : "自動で替える",
                      onclick: () => {
                        w.loopPlaying.value = !w.loopPlaying.peek();
                      },
                      "data-testid": "loop-play",
                    },
                    swap(
                      () => (w.loopPlaying.value ? "pause" : "play"),
                      (name) => icon(name),
                    ),
                  ),
                ),
                h("p", { class: "small", "data-testid": "loop-clock" }, () => {
                  const rain = w.rainFrame.value;
                  const f = w.loopFrame.value;
                  if (w.loopStep.value === 0 && rain)
                    return `${jst(rainIso(rain))} の観測`;
                  if (f) return `${jst(stampIso(f.validtime))} までの 1 時間`;
                  return "";
                }),
                // 狭い凡例 (スマホの形は 12rem) にも 4 つ並ぶよう、チップは「+1」のように短く書き、読み上げは「+1 時間」
                h(
                  "div",
                  {
                    class: "chips loop-steps",
                    role: "group",
                    "aria-label": "見せる時刻",
                  },
                  LOOP_SLOTS.map((s) =>
                    h(
                      "button",
                      {
                        type: "button",
                        class: "chip",
                        "aria-pressed": () => String(w.loopStep.value === s),
                        "aria-label": () => slotLabel(s),
                        disabled: () => !w.loopSlots.value[s],
                        onclick: () => {
                          w.loopPlaying.value = false;
                          w.loopStep.value = s;
                        },
                        "data-testid": `loop-slot-${s}`,
                      },
                      () => slotLabel(s).replace(" 時間", ""),
                    ),
                  ),
                ),
                when(
                  () => ctx.loopStill.value && !w.loopPlaying.value,
                  () =>
                    h(
                      "p",
                      { class: "tiny muted", "data-testid": "loop-still" },
                      "この端末では自動で替えません。▶ を押すか、時刻を選んでください。",
                    ),
                ),
                swap(
                  () => {
                    const rain = w.rainFrame.value;
                    const frames = w.loopFrames.value;
                    if (!(
                      w.rainOld.value ||
                      w.forecastOld.value ||
                      !rain ||
                      frames.length === 0
                    ))
                      return false;
                    return `${
                      !rain
                        ? "いまの雨雲を読めていません。"
                        : w.rainOld.value
                          ? `${jst(rainIso(rain))} の観測です。新しい雨雲を読めていないため、いまの雨ではありません。`
                          : ""
                    }${
                      frames.length === 0
                        ? "予測を読めていません。"
                        : w.forecastOld.value
                          ? "新しい予測を読めていません。"
                          : ""
                    }`;
                  },
                  (text) =>
                    h(
                      "p",
                      { class: "tiny rain-time", "data-testid": "loop-warn" },
                      warnMark(),
                      ` ${text}`,
                    ),
                ),
              ],
    );
  const loopLegend = legendOr(
    () => w.loopChosen.value,
    () => w.loopOn.value,
    () =>
      h(
        "figure",
        {
          class: "legend rain-legend loop-legend",
          "data-testid": "loop-legend",
        },
        h("figcaption", { class: "small bold" }, "雨雲 (いま→予測)"),
        loopBody(),
        h(
          "p",
          { class: "tiny" },
          "観測は降水強度 (mm/h)、予測は 1 時間の雨量 (mm)",
        ),
        h(
          "ul",
          { class: "rain-scale" },
          RAIN_LEGEND.map((l) =>
            h(
              "li",
              null,
              swatch(l.color),
              h("span", { class: "tiny" }, l.label),
            ),
          ),
        ),
        h(
          "p",
          { class: "tiny muted" },
          () => {
            const first = w.loopFrames.value[0];
            return `いまは気象庁の観測 (${every("5 分ごとに更新")})、+1 時間からは気象庁の予測${
              first ? ` (${jst(stampIso(first.basetime))} の解析)` : ""
            }です。出典: `;
          },
          link(RAIN_PAGE, RAIN_CREDIT),
          "・",
          link(RASRF_PAGE, "気象庁 (今後の雨)"),
        ),
        overlayHides(),
      ),
    () => focusHides("雨雲", "quake-hides-loop"),
  );

  // ---- 今後の雨の凡例 ----
  // いまの雨と取り違えないよう、何時までの予測かを大きく出し、‹ › で先の時刻へ動かす (自動では動かさない)
  const forecastLegend = legendOr(
    () => w.forecastChosen.value,
    () => w.nowcOn.value,
    () =>
      h(
        "figure",
        { class: "legend rain-legend", "data-testid": "forecast-legend" },
        h("figcaption", { class: "small bold" }, "今後の雨 (1 時間の雨量 mm)"),
        swap(
          () =>
            w.forecastFrame.value
              ? "frame"
              : w.forecastFailed.value
                ? "failed"
                : "wait",
          (k) =>
            k === "failed"
              ? h(
                  "p",
                  { class: "small rain-time" },
                  warnMark(),
                  " 今後の雨を読み込めませんでした。1 分後に再試行します",
                )
              : k === "wait"
                ? h("p", { class: "small muted" }, "読み込んでいます…")
                : [
                    h(
                      "p",
                      {
                        class: "forecast-time bold",
                        "data-testid": "forecast-time",
                      },
                      () => {
                        const f = w.forecastFrame.value;
                        return f
                          ? `${jst(stampIso(f.validtime))} までの予測`
                          : "";
                      },
                    ),
                    stepper(
                      { label: "1 つ前の予測", testid: "forecast-prev" },
                      { label: "1 つ先の予測", testid: "forecast-next" },
                      w.forecastStep,
                      () => w.forecast.value.length,
                      () => {
                        const f = w.forecastFrame.value;
                        return f ? `${hoursAhead(f)} 時間先` : "";
                      },
                    ),
                    h(
                      "p",
                      { class: "tiny muted" },
                      when(() => w.forecastOld.value, warnMark),
                      () => {
                        const f = w.forecastFrame.value;
                        if (!f) return "";
                        return ` ${jst(stampIso(f.basetime))} の解析にもとづく気象庁の予測です${
                          w.forecastOld.value
                            ? "。新しい予測を読めていません"
                            : ""
                        }。いまの雨ではありません。`;
                      },
                    ),
                  ],
        ),
        h(
          "ul",
          { class: "rain-scale" },
          RASRF_LEGEND.map((l) =>
            h(
              "li",
              null,
              swatch(l.color),
              h("span", { class: "tiny" }, l.label),
            ),
          ),
        ),
        h(
          "p",
          { class: "tiny muted" },
          "出典: ",
          link(RASRF_PAGE, "気象庁 (今後の雨)"),
        ),
        overlayHides(),
      ),
    () => focusHides("今後の雨", "quake-hides-forecast"),
  );

  // ---- 今後の雪の凡例 ----
  // いまの解析か、何時までの予測かを大きく出し、‹ › で先の時刻へ動かす (自動では動かさない)。
  // 予測はいまの雪と取り違えないよう、そう書く (docs/map.md の「今後の雪」)
  const snowLegend = swap(
    () => {
      const s = w.chosenSnow.value;
      return s ? (w.snowOn.value ? s.id : tall() ? "note" : false) : false;
    },
    (k) =>
      k === "note"
        ? focusHides("今後の雪", "quake-hides-snow")
        : h(
            "figure",
            { class: "legend rain-legend", "data-testid": "snow-legend" },
            h(
              "figcaption",
              { class: "small bold" },
              () => w.chosenSnow.value?.title ?? "",
            ),
            // 降雪量の時間 (気象庁の画面と同じ 3・6・12・24・48・72 時間)。1 つだけ選ぶ並び
            k === "snow-fall"
              ? h(
                  "div",
                  {
                    class: "chips variants",
                    role: "group",
                    "aria-label": "降雪量の時間",
                  },
                  SNOW_FALL_HOURS.map((hours) =>
                    h(
                      "button",
                      {
                        type: "button",
                        class: "chip",
                        "aria-pressed": () =>
                          String(ctx.snowHours.value === hours),
                        onclick: () => pickSnowHours(ctx, hours),
                        "data-testid": `snow-hours-${hours}`,
                      },
                      `${hours} 時間`,
                    ),
                  ),
                )
              : null,
            swap(
              () =>
                w.snowFrame.value
                  ? "frame"
                  : w.snowFailed.value
                    ? "failed"
                    : w.snowNone.value
                      ? "none"
                      : "wait",
              (s) =>
                s === "failed"
                  ? h(
                      "p",
                      { class: "small rain-time", "data-testid": "snow-time" },
                      warnMark(),
                      " 今後の雪を読み込めませんでした。1 分後に再試行します",
                    )
                  : s === "none"
                    ? h(
                        "p",
                        { class: "small muted", "data-testid": "snow-time" },
                        "いまは今後の雪の配信がありません (気象庁は冬の間だけ配信します)",
                      )
                    : s === "wait"
                      ? h(
                          "p",
                          { class: "small muted", "data-testid": "snow-time" },
                          "読み込んでいます…",
                        )
                      : [
                          h(
                            "p",
                            {
                              class: "forecast-time bold",
                              "data-testid": "snow-time",
                            },
                            () => {
                              const f = w.snowFrame.value;
                              return f
                                ? `${jst(stampIso(f.validtime))} ${f.forecast ? "までの予測" : "の解析"}`
                                : "";
                            },
                          ),
                          stepper(
                            { label: "1 つ前の時刻", testid: "snow-prev" },
                            { label: "1 つ先の時刻", testid: "snow-next" },
                            w.snowStep,
                            () => w.snow.value.length,
                            () => {
                              const f = w.snowFrame.value;
                              return f?.forecast
                                ? `${hoursAhead(f)} 時間先`
                                : "いま";
                            },
                          ),
                          h(
                            "p",
                            { class: "tiny muted", "data-testid": "snow-note" },
                            when(() => w.snowOld.value, warnMark),
                            () => {
                              const f = w.snowFrame.value;
                              if (!f) return "";
                              const old = w.snowOld.value;
                              return f.forecast
                                ? ` ${jst(stampIso(f.basetime))} の解析にもとづく気象庁の予測です${
                                    old ? "。新しい解析を読めていません" : ""
                                  }。いまの雪ではありません。`
                                : ` 気象庁の解析です (${
                                    old
                                      ? "新しい解析を読めていないため、いまのものではありません"
                                      : every("1 時間ごとに更新")
                                  })。› で 6 時間先までの予測を見られます。`;
                            },
                          ),
                        ],
            ),
            h(
              "ul",
              { class: "rain-scale" },
              each(
                () => w.chosenSnow.value?.legend ?? [],
                (l) =>
                  h(
                    "li",
                    null,
                    swatch(l.color),
                    h("span", { class: "tiny" }, l.label),
                  ),
              ),
            ),
            h(
              "p",
              { class: "tiny muted" },
              () => w.chosenSnow.value?.about ?? "",
            ),
            h(
              "p",
              { class: "tiny muted" },
              "出典: ",
              link(SNOW_PAGE, "気象庁 (今後の雪)"),
            ),
            overlayHides(),
          ),
  );

  // ---- 選んだ降灰予報の範囲の凡例 ----
  // いつの予想かを大きく出し、区切りが幾つかあれば ‹ › で動かす (自動では動かさない)。
  // 定時は噴火していなくても出るので、いま降っている所ではないことをいつも書く (docs/map.md の「降灰予報の範囲」)
  const ashWindow = computed(() =>
    ctx.ashShown.value
      ? ctx.ashMap.value?.windows[ctx.ashIndex.value]
      : undefined,
  );
  const ashLegendBox = swap(
    () => {
      const a = ctx.ashMap.value;
      const v = p.volcano.value;
      if (ctx.ashShown.value && a && v) return { a, v };
      return ctx.ashNote.value && tall() ? "note" : false;
    },
    (k) =>
      k === "note"
        ? h(
            "p",
            { class: "map-note tiny muted", "data-testid": "ash-note" },
            () => ctx.ashNote.value,
          )
        : h(
            "figure",
            { class: "legend rain-legend", "data-testid": "ash-legend" },
            h(
              "figcaption",
              { class: "small bold" },
              k.v.title.normalize("NFKC"),
            ),
            h(
              "p",
              { class: "forecast-time bold", "data-testid": "ash-time" },
              () => ashWindowTitle(k.a.code, ashWindow.value),
            ),
            k.a.windows.length > 1
              ? stepper(
                  { label: "1 つ前の区切り", testid: "ash-prev" },
                  { label: "1 つ先の区切り", testid: "ash-next" },
                  ctx.ashIndex,
                  () => k.a.windows.length,
                  () => (ashWindow.value?.label ?? "").normalize("NFKC"),
                )
              : null,
            h(
              "ul",
              { class: "ash-scale" },
              each(
                () => ashLegend(ashWindow.value),
                (l) => {
                  const s = h("span", {
                    class: "ash-swatch",
                    "data-stripe": l.style.stripe ? "" : undefined,
                  });
                  s.style.setProperty("--ash-fill", l.style.fill);
                  s.style.setProperty("--ash-line", l.style.line);
                  s.style.setProperty("--ash-opacity", String(l.style.opacity));
                  return h("li", null, s, h("span", { class: "tiny" }, l.name));
                },
              ),
            ),
            h(
              "p",
              { class: "tiny muted" },
              ashExpired(k.v, Date.now())
                ? [
                    warnMark(),
                    ` 有効期限 (${jst(k.v.validUntil ?? "")}) を過ぎた予報です。`,
                  ]
                : null,
              ` ${ashExplain(k.a.code, k.v.eventTime)}`,
            ),
            h("p", { class: "tiny muted" }, "出典: 気象庁 (降灰予報)"),
            when(
              () => ctx.warningsPainted.value && !w.covered.value,
              () =>
                h(
                  "p",
                  { class: "tiny muted", "data-testid": "ash-hides-warnings" },
                  () =>
                    `色がぶつからないよう、警報・注意報の塗りを隠しています${
                      ctx.specialPainted.value
                        ? " (特別警報は縁取りで出します)"
                        : ""
                    }。一覧へ戻ると元に戻ります。`,
                ),
            ),
          ),
  );

  // 線状降水帯の雨域を描いている間だけ、赤い線が何かを書く (いつも描く層なので、凡例の代わり)
  const slmcsNote = when(
    () => w.slmcsAt.value && tall(),
    () =>
      h(
        "p",
        { class: "map-note tiny", "data-testid": "slmcs-note" },
        h("span", { class: "slmcs-mark" }),
        () =>
          `赤い線: 線状降水帯の雨域 (${jst(w.slmcsAt.value ?? "")} の解析・気象庁)`,
      ),
  );

  // 地震を選んでいる間に、気象警報・注意報の塗りを隠していることと戻し方 (重ねる図の凡例が書くときは出さない)
  const quakeHides = when(
    () =>
      ctx.quakeShown.value &&
      ctx.warningsPainted.value &&
      !w.covered.value &&
      hazard.value !== "rain" &&
      !w.loopChosen.value &&
      !w.chosenRisk.value &&
      !w.chosenNowc.value &&
      !w.forecastChosen.value &&
      !w.chosenSnow.value &&
      tall(),
    () =>
      h(
        "p",
        { class: "map-note tiny muted", "data-testid": "quake-hides-warnings" },
        () =>
          `地震を選んでいる間は、気象警報・注意報の塗りを隠しています${
            ctx.specialPainted.value ? " (特別警報は縁取りで出します)" : ""
          }。一覧へ戻ると元に戻ります。`,
      ),
  );

  const locate = when(
    () => locateNote.value,
    () =>
      h(
        "p",
        { class: "locate-note small", role: "status" },
        () => locateNote.value,
      ),
  );

  return [
    relayBox,
    hazardLegend,
    rainLegend,
    riskLegend,
    nowcLegend,
    loopLegend,
    forecastLegend,
    snowLegend,
    ashLegendBox,
    slmcsNote,
    quakeHides,
    locate,
  ];
}
