/**
 * 右下の「重ねる」の選択 (QuakeMap.svelte の同じ所を写したもの)。重ねる図は 1 つだけ (色がぶつかるため)。
 * 雨雲・雨雲 (いま→予測)・今後の雨・今後の雪・雷・竜巻・キキクル・ハザードマップ・地震の備えの図を同じ選択に並べ、
 * 選んだものは端末に覚える。マウスを乗せただけで開く ((hover: hover) の端末だけ)。外れたら少し待って閉じる
 */
import { NOWC_KINDS } from "#lib/map/nowc.ts";
import { RISKS } from "#lib/map/risk.ts";
import { SNOW_KINDS } from "#lib/map/snow.ts";
import {
  COLOR_DEPTHS,
  type ColorDepth,
  depthApplies,
  HAZARD_CHOICES,
  HAZARD_GROUPS,
  hazardChoice,
  type HazardId,
} from "#lib/map/style.ts";
import { writePref } from "#lib/prefs.ts";
import type { SnowFallHours } from "#lib/map/snow.ts";

import { h } from "../h.ts";
import { mount as mountMenu } from "../menu.ts";
import { onCleanup, signal } from "../signal.ts";
import type { MapCtx } from "./context.ts";
import { when } from "./dom.ts";
import type { Weather } from "./layers-weather.ts";

/** 外れてから閉じるまで (ミリ秒)。選択肢へ指を動かす間に閉じないように */
const HAZARD_CLOSE_MS = 300;
const canHover = () =>
  typeof matchMedia === "function" && matchMedia("(hover: hover)").matches;

let seq = 0;

/** 重ねる図を選ぶ (端末に覚える) */
export function pickHazard(
  ctx: MapCtx,
  id: HazardId,
  menu?: { value: boolean },
): void {
  ctx.hazard.value = id;
  if (menu) menu.value = false;
  writePref("map.hazard", id);
}

export function pickDepth(ctx: MapCtx, d: ColorDepth): void {
  ctx.colorDepth.value = d;
  writePref("map.colorDepth", d);
}

export function pickSnowHours(ctx: MapCtx, hours: SnowFallHours): void {
  ctx.snowHours.value = hours;
  writePref("map.snowHours", String(hours));
}

export function setupHazardMenu(
  ctx: MapCtx,
  w: Weather,
): { el: HTMLElement; attach: () => void } {
  const { hazard } = ctx;
  const open = signal(false);
  /**
   * 選択肢をどう開いたか。マウスを乗せて開いた ("hover") ときは、外れたら少し待って閉じ、フォーカスは動かさない
   * (乗せただけで、打っている欄からフォーカスを取らない)。押して・キーで開いたときは今までどおり
   */
  let by: "" | "hover" | "press" = "";
  let timer: ReturnType<typeof setTimeout> | undefined;
  onCleanup(() => clearTimeout(timer));
  const pick = (id: HazardId) => pickHazard(ctx, id, open);

  const onenter = (event: PointerEvent) => {
    if (event.pointerType !== "mouse" || !canHover() || !ctx.map.peek()) return;
    clearTimeout(timer);
    if (open.peek()) return;
    by = "hover";
    open.value = true;
  };
  const onleave = (event: PointerEvent) => {
    if (event.pointerType !== "mouse" || by !== "hover") return;
    clearTimeout(timer);
    timer = setTimeout(() => {
      if (by === "hover") open.value = false;
    }, HAZARD_CLOSE_MS);
  };
  /** 乗せて開いている間に押したら、閉じずに開いたままにする (外れても閉じない) */
  const onclick = (event: MouseEvent) => {
    clearTimeout(timer);
    // マウスで押したときだけ (Enter・スペースの click は detail が 0。キーボードでは今までどおり開け閉めする)
    if (by === "hover" && open.peek() && event.detail > 0) {
      // popovertarget の開け閉めを止める (押したら閉じてしまうため)
      event.preventDefault();
      by = "press";
      return;
    }
    by = "press";
  };

  const menuId = `menu-map-hazard-${++seq}`;
  const trigger = h(
    "button",
    {
      type: "button",
      class: "map-pill",
      popovertarget: menuId,
      "data-on": () => (hazard.value !== "none" ? "" : undefined),
      disabled: () => !ctx.map.value,
      "data-testid": "hazard",
      onclick: onclick as EventListener,
    },
    () => {
      const chosen = w.chosenHazard.value;
      const risk = w.chosenRisk.value;
      const nowc = w.chosenNowc.value;
      const snow = w.chosenSnow.value;
      const id = hazard.value;
      return chosen
        ? chosen.pill
        : risk
          ? `キキクル: ${risk.label.replace(/ \(.*\)$/, "")}`
          : nowc
            ? nowc.pill
            : snow
              ? snow.pill
              : id === "rain-forecast"
                ? "今後の雨 (予測)"
                : id === "rain"
                  ? "雨雲"
                  : id === "rain-loop"
                    ? "雨雲 (いま→予測)"
                    : "重ねる: なし";
    },
  );

  const item = (
    checked: () => boolean,
    onpick: () => void,
    testid: string,
    label: string,
  ) =>
    h(
      "button",
      {
        type: "button",
        role: "menuitemradio",
        class: "menu-item",
        "aria-checked": () => String(checked()),
        onclick: onpick,
        "data-testid": testid,
      },
      label,
    );
  const head = (text: string) => h("p", { class: "menu-head" }, text);
  const hazardItem = (x: { id: HazardId; label: string }) =>
    item(
      () => hazard.value === x.id,
      () => pick(x.id),
      `hazard-${x.id}`,
      x.label,
    );

  const menu = h(
    "div",
    { id: menuId, class: "menu" },
    item(
      () => hazard.value === "none",
      () => pick("none"),
      "hazard-none",
      "なし",
    ),
    head("雨・雷・竜巻"),
    [
      { id: "rain" as const, label: "雨雲 (いま)" },
      { id: "rain-loop" as const, label: "雨雲 (いま→予測)" },
      { id: "rain-forecast" as const, label: "今後の雨 (予測)" },
      ...NOWC_KINDS,
    ].map(hazardItem),
    // 気象庁が今後の雪を配信していない時期 (冬でない間) は出さない (docs/map.md の「今後の雪」)
    when(
      () => w.snowSeason.value !== false,
      () => [head("今後の雪"), SNOW_KINDS.map(hazardItem)],
    ),
    head("キキクル (危険度分布)"),
    RISKS.map(hazardItem),
    // 洪水の浸水が続く時間と家屋倒壊等は、選択肢に並べずに洪水の凡例の上で切り替える (docs/map.md)
    HAZARD_GROUPS.map((g) => [
      head(g.label),
      HAZARD_CHOICES.filter((x) => x.group === g.id).map((x) =>
        item(
          () => hazardChoice(hazard.value) === x.id,
          () => pick(x.id),
          `hazard-${x.id}`,
          x.label,
        ),
      ),
    ]),
    // 気象庁の図の色の濃さ (気象庁の画面と同じ 3 つ。写真に透かす濃さだけを替え、色は変えない)
    when(
      () => depthApplies(hazard.value),
      () => [
        head("色の濃さ (気象庁の図)"),
        COLOR_DEPTHS.map((d) =>
          item(
            () => ctx.colorDepth.value === d.id,
            () => pickDepth(ctx, d.id),
            `depth-${d.id}`,
            d.label,
          ),
        ),
      ],
    ),
  );

  const box = h(
    "div",
    {
      class: "hazard",
      role: "presentation",
      onpointerenter: onenter as EventListener,
      onpointerleave: onleave as EventListener,
    },
    trigger,
    menu,
  );
  // 引き金を popovertarget で探すので、文書に置いてから動かす
  const attach = () =>
    onCleanup(
      mountMenu(menu, {
        open,
        side: "top",
        align: "end",
        focusOnOpen: () => by !== "hover",
        onclosed: () => {
          by = "";
        },
      }),
    );
  return { el: box, attach };
}
