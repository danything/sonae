/**
 * 地図のメニュー (右クリック・スマホは長押し。docs/map.md の「地図のメニュー」)。
 * 押した所に目に見えない引き金を置き、ほかのメニューと同じ Menu で開く (外を押すと閉じる・Esc で閉じる・↑↓で動く)
 */
import type { Map as MapLibreMap } from "maplibre-gl";

import { failureText } from "#lib/failure.ts";
import { coordLabel, coordText, longPressOk } from "#lib/map/press.ts";

import { h, take } from "../h.ts";
import { mount as mountMenu } from "../menu.ts";
import { onCleanup, signal } from "../signal.ts";
import { homeAt, saveHome } from "../state/push-client.ts";
import { closePopups, type MapCtx } from "./context.ts";
import { part, styleOf } from "./dom.ts";
import { when } from "../when.ts";

interface PlaceMenu {
  /** 押した所に置く点 (メニューの引き金と枠) */
  anchor: HTMLElement;
  /** 操作の結果の知らせ */
  note: Node;
  /** 地図ができたときに、長押しと動いたときの受け手を付ける */
  bind(map: MapLibreMap): void;
  /** 地図の箱に右クリック・Esc・指を置いたときの受け手を付ける */
  bindBox(el: HTMLElement): void;
  /** 文書に置いてからメニューを動かす */
  attach(): void;
}

/** `anchor` はサーバー (Razor の Slices/Map) が描いた `.place-anchor` (目に見えない引き金とメニュー) */
export function setupPlaceMenu(ctx: MapCtx, anchor: HTMLElement): PlaceMenu {
  /** メニューを出した所 (地図の箱の中の px) と、その緯度・経度 */
  const place = signal<
    { x: number; y: number; lat: number; lon: number } | undefined
  >(undefined);
  /** メニューの操作の結果の知らせ (地図の上の真ん中に少しの間だけ出す) */
  const placeNote = signal("");
  let noteTimer: ReturnType<typeof setTimeout> | undefined;

  function open(x: number, y: number, lat: number, lon: number): void {
    place.value = { x, y, lat, lon };
    // 開いている吹き出しは閉じる (重なって読みにくい)
    closePopups(ctx);
    ctx.placeMenu.value = true;
  }

  function showNote(text: string): void {
    placeNote.value = text;
    clearTimeout(noteTimer);
    noteTimer = setTimeout(() => {
      placeNote.value = "";
    }, 8000);
  }
  onCleanup(() => clearTimeout(noteTimer));

  /** 住んでいる地域を探して覚えている途中か (続けて押したときに、知らせの文が前後しないよう 1 つずつ) */
  let homeBusy = false;
  /** 押した所が入る市町村等を、住んでいる地域にする (通知の窓の「現在地から選ぶ」と同じ探し方と覚え方) */
  async function setHomeHere(): Promise<void> {
    const at = place.peek();
    if (!at || homeBusy) return;
    homeBusy = true;
    showNote("市町村を探しています…");
    try {
      const home = await homeAt(at.lat, at.lon);
      if (!home) {
        showNote(
          "ここが入る市町村が見つかりませんでした (海の上や日本の外です)。住んでいる地域は変えていません",
        );
        return;
      }
      showNote(await saveHome(home));
    } catch (err) {
      showNote(failureText("住んでいる地域を決められませんでした", err));
    } finally {
      homeBusy = false;
    }
  }

  async function copyCoords(): Promise<void> {
    const at = place.peek();
    if (!at) return;
    const text = coordText(at.lat, at.lon);
    try {
      await navigator.clipboard.writeText(text);
      showNote(`緯度・経度を写しました (${text})`);
    } catch {
      showNote(`写せませんでした。緯度・経度は ${text} です`);
    }
  }

  // 長押しの間に地図が動いていないかを、念のため自分でも見る (MapLibre の長押しは指の動きだけを見る)。
  // 指を置いた所と、置いてから地図が動いたか (慣性で流れている間など)
  let pressAt: { x: number; y: number } | undefined;
  let pressMoved = false;
  const pressStill = (x: number, y: number) =>
    pressAt !== undefined &&
    longPressOk({
      dx: x - pressAt.x,
      dy: y - pressAt.y,
      touches: 1,
      mapMoved: pressMoved,
    });

  const menu = anchor.querySelector<HTMLElement>("[role=menu]") as HTMLElement;
  const head = menu.querySelector<HTMLTemplateElement>(
    'template[data-part="head"]',
  );
  if (head)
    part(
      head,
      () => place.value,
      (f) =>
        take(f.firstElementChild as HTMLElement, null, () => {
          const at = place.value;
          return at ? coordLabel(at.lat, at.lon) : "";
        }),
    );
  take(menu.querySelector('[data-testid="place-home"]') as HTMLElement, {
    onclick: () => void setHomeHere(),
  });
  take(menu.querySelector('[data-testid="place-copy"]') as HTMLElement, {
    onclick: () => void copyCoords(),
  });
  styleOf(anchor, "left", () => `${place.value?.x ?? 0}px`);
  styleOf(anchor, "top", () => `${place.value?.y ?? 0}px`);
  // 部品の中のメニューは部品が動かす (main.ts の mountMenus は data-menu の付いたものだけ)。
  // 引き金を popovertarget で探すので、文書に置いてから動かす
  const attach = () =>
    onCleanup(
      mountMenu(menu, {
        open: ctx.placeMenu,
        align: "start",
        // メニューを閉じたら、地図にフォーカスを戻す (目に見えない引き金に残さない)
        onclosed: () => {
          if (ctx.container?.contains(document.activeElement) === false)
            ctx.map.peek()?.getCanvas().focus({ preventScroll: true });
        },
      }),
    );

  const note = when(
    () => placeNote.value,
    () =>
      h(
        "p",
        {
          class: "place-note small",
          role: "status",
          "data-testid": "place-note",
        },
        () => placeNote.value,
      ),
  );

  function bind(map: MapLibreMap): void {
    // 指の長押しで、その場所のメニュー。長押しは MapLibre が数え (指 1 本で、クリックの許す幅より動かず
    // 500 ミリ秒。2 本指や動かしたら取りやめ。iPhone の Safari のように contextmenu を出さない端末でも)、
    // 作った contextmenu を送ってくる (isTrusted でない)。マウスの右クリックは下の DOM の contextmenu で受ける
    map.on("contextmenu", (e) => {
      if (e.originalEvent.isTrusted) return;
      if (!pressStill(e.point.x, e.point.y)) return;
      open(e.point.x, e.point.y, e.lngLat.lat, e.lngLat.lng);
    });
    // 地図が動いたらメニューを閉じる (押した所から離れるため)
    map.on("movestart", (e) => {
      pressMoved = true;
      ctx.placeMenu.value = false;
      // 人が動かした (引く・つまむ・ホイール・ダブルクリック・キー) ときだけ `originalEvent` が付く。寄せる動き (camera.ts の easeTo・flyTo・jumpTo) と大きさの
      // 測り直しには付かない。控えている間 (詳しい内容・緊急地震速報) に人が動かしたら、元の位置へ戻さない
      if ((e as { originalEvent?: unknown }).originalEvent) ctx.keeper.moved();
    });
    // 小刻みなホイール (トラックパッドなど) の movestart には付かないので、ホイールはここで見る
    map.on("wheel", () => ctx.keeper.moved());
  }

  function bindBox(el: HTMLElement): void {
    const onstart = (e: TouchEvent) => {
      const t = e.touches[0];
      const r = el.getBoundingClientRect();
      pressAt =
        e.touches.length === 1 && t
          ? { x: t.clientX - r.left, y: t.clientY - r.top }
          : undefined;
      pressMoved = false;
    };
    // マウスの右クリック。指の長押しの contextmenu (Android) は MapLibre が止めて自分で送るので、ここでは見ない
    const oncontext = (e: MouseEvent) => {
      const map = ctx.map.peek();
      if ((e as PointerEvent).pointerType === "touch" || !map) return;
      e.preventDefault();
      const r = el.getBoundingClientRect();
      const x = e.clientX - r.left;
      const y = e.clientY - r.top;
      const at = map.unproject([x, y]);
      open(x, y, at.lat, at.lng);
    };
    // 地図にフォーカスがあるときの Esc で、開いている吹き出しを閉じる。閉じたら Esc を使ったことにして
    // (`preventDefault`)、読み上げは止めない (メニューと同じく、Esc はこちらが先)
    const onkey = (e: KeyboardEvent) => {
      if (e.key !== "Escape" || e.defaultPrevented) return;
      if (!Object.values(ctx.popups).some((p) => p?.isOpen())) return;
      closePopups(ctx);
      // 吹き出しのリンクにあったフォーカスは、消えると body に落ちるので地図へ戻す
      if (!el.contains(document.activeElement))
        ctx.map.peek()?.getCanvas().focus({ preventScroll: true });
      e.preventDefault();
    };
    el.addEventListener("touchstart", onstart, { passive: true });
    el.addEventListener("contextmenu", oncontext);
    el.addEventListener("keydown", onkey);
    onCleanup(() => {
      el.removeEventListener("touchstart", onstart);
      el.removeEventListener("contextmenu", oncontext);
      el.removeEventListener("keydown", onkey);
    });
  }

  return { anchor, note, bind, bindBox, attach };
}
