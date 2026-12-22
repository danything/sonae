/**
 * 右下の「重ねる」の選択。重ねる図は 1 つだけ (色がぶつかるため)。
 * 雨雲・雨雲 (いま→予測)・今後の雨・今後の雪・雷・竜巻・キキクル・ハザードマップ・地震の備えの図を同じ選択に並べ、
 * 選んだものは端末に覚える。マウスを乗せただけで開く ((hover: hover) の端末だけ)。外れたら少し待って閉じる。
 * 引き金と選択肢はサーバー (Razor の Slices/Map) が描いたものを拾う (data-testid で探す。作り直さない)
 */
import { NOWC_KINDS } from "#lib/map/nowc.ts";
import { RISKS } from "#lib/map/risk.ts";
import { SNOW_KINDS } from "#lib/map/snow.ts";
import {
  COLOR_DEPTHS,
  type ColorDepth,
  depthApplies,
  HAZARD_CHOICES,
  hazardChoice,
  type HazardId,
} from "#lib/map/style.ts";
import { writePref } from "#lib/prefs.ts";
import type { SnowFallHours } from "#lib/map/snow.ts";

import { take } from "../h.ts";
import { mount as mountMenu } from "../menu.ts";
import { onCleanup, signal } from "../signal.ts";
import type { MapCtx } from "./context.ts";
import { gate, part } from "./dom.ts";
import type { Weather } from "./layers-weather.ts";

/** 外れてから閉じるまで (ミリ秒)。選択肢へ指を動かす間に閉じないように */
const HAZARD_CLOSE_MS = 300;
const canHover = () =>
  typeof matchMedia === "function" && matchMedia("(hover: hover)").matches;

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

function pickDepth(ctx: MapCtx, d: ColorDepth): void {
  ctx.colorDepth.value = d;
  writePref("map.colorDepth", d);
}

export function pickSnowHours(ctx: MapCtx, hours: SnowFallHours): void {
  ctx.snowHours.value = hours;
  writePref("map.snowHours", String(hours));
}

/** `box` はサーバーが描いた `.hazard` (引き金と選択肢) */
export function setupHazardMenu(
  ctx: MapCtx,
  w: Weather,
  box: HTMLElement,
): { attach: () => void } {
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

  const menu = box.querySelector<HTMLElement>("[role=menu]") as HTMLElement;
  const at = (testid: string) =>
    box.querySelector<HTMLElement>(`[data-testid="${testid}"]`);
  take(
    at("hazard") as HTMLElement,
    {
      "data-on": () => (hazard.value !== "none" ? "" : undefined),
      disabled: () => !ctx.map.value,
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

  /** 選択肢 1 つに受け手を付ける (testid の要素は Razor が描いたもの、または写した色の濃さ) */
  const item = (
    el: HTMLElement | null,
    checked: () => boolean,
    onpick: () => void,
  ) => {
    if (el)
      take(el, { "aria-checked": () => String(checked()), onclick: onpick });
  };
  const hazardItem = (x: { id: HazardId }) =>
    item(
      at(`hazard-${x.id}`),
      () => hazard.value === x.id,
      () => pick(x.id),
    );

  item(
    at("hazard-none"),
    () => hazard.value === "none",
    () => pick("none"),
  );
  for (const x of [
    { id: "rain" as const },
    { id: "rain-loop" as const },
    { id: "rain-forecast" as const },
    ...NOWC_KINDS,
    ...SNOW_KINDS,
    ...RISKS,
  ])
    hazardItem(x);
  // 覚えていた図がこのサーバーに無ければ (公開モードの J-SHIS)、重ねない
  if (hazard.peek() !== "none" && !at(`hazard-${hazardChoice(hazard.peek())}`))
    hazard.value = "none";
  // 洪水の浸水が続く時間と家屋倒壊等は、選択肢に並べずに洪水の凡例の上で切り替える (docs/map.md)
  for (const x of HAZARD_CHOICES)
    item(
      at(`hazard-${x.id}`),
      () => hazardChoice(hazard.value) === x.id,
      () => pick(x.id),
    );
  // 気象庁が今後の雪を配信していない時期 (冬でない間) は出さない (docs/map.md の「今後の雪」)
  const snowHead = menu.querySelector<HTMLElement>('[data-part="snow"]');
  if (snowHead)
    gate(
      [
        snowHead,
        ...SNOW_KINDS.map((x) => at(`hazard-${x.id}`)).filter(
          (e): e is HTMLElement => e !== null,
        ),
      ],
      () => w.snowSeason.value !== false,
    );
  // 気象庁の図の色の濃さ (気象庁の画面と同じ 3 つ。写真に透かす濃さだけを替え、色は変えない)
  const depth = menu.querySelector<HTMLTemplateElement>(
    'template[data-part="depth"]',
  );
  if (depth)
    part(
      depth,
      () => depthApplies(hazard.value),
      (f) => {
        for (const d of COLOR_DEPTHS)
          item(
            f.querySelector(`[data-testid="depth-${d.id}"]`),
            () => ctx.colorDepth.value === d.id,
            () => pickDepth(ctx, d.id),
          );
      },
    );
  take(box, {
    onpointerenter: onenter as EventListener,
    onpointerleave: onleave as EventListener,
  });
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
  return { attach };
}
