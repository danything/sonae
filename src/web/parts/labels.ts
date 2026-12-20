/**
 * 段のラベル (Svelte 版の `Grade`・`Intensity`・`LgClass`・`VolcanoLevel`・`WarningLevel`)。色だけに頼らず、字でも書く
 * (docs/design.md の 6 章)。どれも props を受けて要素を返す (中は替わらない。替えるときは描き直す)
 */
import {
  INTENSITY_COLORS,
  LG_COLORS,
  TSUNAMI_COLORS,
  VOLCANO_COLORS,
  WARNING_COLORS,
} from "#lib/format.ts";
import {
  intensityLabel,
  type LgClass,
  lgWords,
  type ObservedIntensity,
  type TsunamiGrade,
  tsunamiGradeLabel,
  type WarningLevel,
  warningLevelLabel,
} from "#lib/model.ts";

import { h } from "../h.ts";

/** Svelte の `style:background={bg} style:color={fg}` が書く字 (無い値は書かない) */
function paint(bg: string | undefined, fg: string | undefined) {
  const parts = [
    bg === undefined ? "" : `background: ${bg};`,
    fg === undefined ? "" : `color: ${fg};`,
  ].filter(Boolean);
  return parts.length > 0 ? parts.join(" ") : undefined;
}

/** 津波の区分のラベル (気象庁の「津波の色」で塗る) */
export function grade(props: {
  grade: TsunamiGrade;
  label?: string;
}): HTMLSpanElement {
  const c = TSUNAMI_COLORS[props.grade];
  return h(
    "span",
    { class: "level-label", style: paint(c?.bg, c?.fg) },
    props.label ?? tsunamiGradeLabel(props.grade),
  );
}

/** 震度のラベル。色だけに頼らず「5弱」と字でも出す */
export function intensity(props: {
  int: ObservedIntensity | undefined;
  size?: "sm" | "md" | "lg";
}): HTMLSpanElement {
  const size = props.size ?? "md";
  const c = props.int ? INTENSITY_COLORS[props.int] : undefined;
  if (props.int && c)
    return h(
      "span",
      {
        class: `int ${size} c-intensity`,
        style: paint(c.bg, c.fg),
        title: `震度${intensityLabel(props.int)}`,
      },
      h("span", { class: "visually-hidden" }, "震度"),
      intensityLabel(props.int),
    );
  return h(
    "span",
    { class: `int none ${size} c-intensity`, title: "震度の情報なし" },
    "—",
  );
}

/** 長周期地震動階級のラベル (震度のラベルと同じ形) */
export function lgClass(props: { lg: LgClass }): HTMLSpanElement {
  const { lg } = props;
  const c = LG_COLORS[lg];
  if (c)
    return h(
      "span",
      {
        class: "lg c-lg",
        style: paint(c.bg, c.fg),
        title: `長周期地震動階級${lg} (${lgWords(lg)})`,
      },
      h("span", { class: "visually-hidden" }, "長周期地震動"),
      `階級${lg}`,
    );
  return h("span", { class: "lg none c-lg", title: lgWords(lg) }, "階級1未満");
}

/**
 * 火山の警戒の段のラベル (配色の指針の表 1-2 の色)。段の無いもの (噴火速報の種類の名前など) は灰色の地
 */
export function volcanoLevel(props: {
  level: number | undefined;
  label: string;
}): HTMLSpanElement {
  const c = props.level ? VOLCANO_COLORS[props.level] : undefined;
  return h(
    "span",
    {
      class: "level-label",
      style: paint(c?.bg ?? "rgb(200 200 203)", c?.fg ?? "#000"),
    },
    props.label,
  );
}

/** 気象警報・注意報の段のラベル (配色の指針の表 1-1 の色) */
export function warningLevel(props: {
  level: WarningLevel;
  label?: string;
}): HTMLSpanElement {
  const c = WARNING_COLORS[props.level];
  return h(
    "span",
    { class: "level-label", style: paint(c?.bg, c?.fg) },
    props.label ?? warningLevelLabel(props.level),
  );
}
