/**
 * 地図を押したときの吹き出し (避難場所・警報・注意報・観測点・海しるの点・火山の監視カメラ・ライブカメラ・台風・通行止め) と、
 * 押した所に何があるかの見分け (QuakeMap.svelte の同じ所を写したもの。docs/map.md の「押せる所が重なったとき」)。
 * 文は DOM で組み、HTML として読まない
 */
import type { LngLat, Map as MapLibreMap, Popup } from "maplibre-gl";

import {
  INTENSITY_COLORS,
  jst,
  jstFull,
  kindText,
  WARNING_COLORS,
} from "#lib/format.ts";
import {
  CAMERA_EMPTY,
  CAMERA_FAILED,
  CAMERA_MIN_WIDTH,
  CAMERA_REFRESH_MS,
  cameraFoot,
  type CameraFrame,
  cameraHead,
  cameraPageRelay,
  type CameraPoint,
  frameAlt,
  frameCaption,
  latestFrame,
} from "#lib/map/cameras.ts";
import { type Box, edgePadding } from "#lib/map/edges.ts";
import {
  type EpicenterHit,
  epicenterReach,
  FOREIGN_RADIUS,
  HYPO_RADIUS,
  nearestEpicenter,
  radiusAt,
} from "#lib/map/epicenters.ts";
import {
  embedUrl,
  livecamById,
  livecamFoot,
  livecamHead,
  type LivecamResponse,
  LIVECAMS_URL,
  livecamStatusText,
} from "#lib/map/livecams.ts";
import {
  MARINE_LAYERS,
  type MarinePoint,
  marinePopup,
  nearestMarine,
  type PopupLine,
  TIDE_URL,
  type TideDay,
  tideDayLabel,
  type TideError,
  tidePolyline,
  tideTurns,
  tideTurnText,
} from "#lib/map/marine.ts";
import { type RoadLine, roadPopup } from "#lib/map/roads.ts";
import { nearestStation } from "#lib/map/stations.ts";
import { SHELTER_DISASTERS } from "#lib/map/style.ts";
import {
  nearestTyphoonPoint,
  type TyphoonPoint,
  typhoonPopup,
} from "#lib/map/typhoon.ts";
import { cityWarnings } from "#lib/model.ts";
import { relayStale } from "#lib/relay.ts";

import { untrack } from "../signal.ts";
import { moveCamera } from "./camera.ts";
import { closePopups, type MapCtx, now } from "./context.ts";

type Pt = { x: number; y: number };
type Ev = MouseEvent | TouchEvent | undefined;

/** マウスを乗せると指の形にする層 (押すと吹き出しを出すか、地震を選ぶ。警報・注意報の面は塗った所だけなので別) */
const POINTER_LAYERS = [
  "shelters",
  "intensity-stations",
  "livecams",
  "cameras",
  "marine",
  "marine-office",
  "marine-tide",
  "typhoon-center",
  "road-closed",
  "road-speed",
  "hypocenters",
  "foreign",
];

/**
 * 指で押したか (押せる範囲を指の大きさに広げる)。pointerType が無いときは、TouchEvent か、指で押す端末かで決める
 */
function byFinger(ev: Ev): boolean {
  const kind = (ev as PointerEvent | undefined)?.pointerType;
  return (
    kind === "touch" ||
    (typeof TouchEvent !== "undefined" && ev instanceof TouchEvent) ||
    (!kind &&
      typeof matchMedia === "function" &&
      matchMedia("(pointer: coarse)").matches)
  );
}

/** 吹き出しの 1 行。`href` があれば新しいタブで開くリンクにする */
function popupLine(l: PopupLine): HTMLParagraphElement {
  const el = document.createElement("p");
  if (l.cls) el.className = l.cls;
  if (l.href) {
    const a = document.createElement("a");
    a.href = l.href;
    a.target = "_blank";
    a.rel = "noopener";
    a.textContent = l.text;
    el.append(a);
  } else el.textContent = l.text;
  return el;
}

/**
 * 吹き出しの形。隅の出典と右下の操作の側へは開かず、反対の向きに開く。スマホの形の dock と下のタブは
 * 操作のすぐ下にあり、地図の下の端から操作の上の端までをまとめて空けるので、別に測らない (操作はいつもある)
 */
function popupOptions(ctx: MapCtx): {
  maxWidth: string;
  closeButton: boolean;
  padding?: Box;
} {
  const box = ctx.container?.getBoundingClientRect();
  return {
    maxWidth: "18rem",
    closeButton: false,
    padding: box
      ? edgePadding(box, [
          ctx.creditEl?.getBoundingClientRect(),
          ctx.controlsEl?.getBoundingClientRect(),
          untrack(() => ctx.p.corner.value)?.getBoundingClientRect(),
        ])
      : undefined,
  };
}

/** 押した所から `r` px の中にある点の地物と位置。`d2` は押した所から点までの距離 (px) の 2 乗 */
function nearPoints(
  m: MapLibreMap,
  layers: string[],
  pt: Pt,
  r: number,
): {
  f: ReturnType<MapLibreMap["queryRenderedFeatures"]>[number];
  at: [number, number];
  d2: number;
}[] {
  return m
    .queryRenderedFeatures(
      [
        [pt.x - r, pt.y - r],
        [pt.x + r, pt.y + r],
      ],
      { layers },
    )
    .flatMap((f) => {
      if (f.geometry.type !== "Point") return [];
      const at = f.geometry.coordinates as [number, number];
      const p = m.project(at);
      const d2 = (p.x - pt.x) ** 2 + (p.y - pt.y) ** 2;
      return d2 <= r * r ? [{ f, at, d2 }] : [];
    });
}

/** 押した所を見分ける (地図ごと) */
function hits(ctx: MapCtx) {
  const map = () => ctx.map.peek();

  /**
   * 押した所の震源の丸 (国内の地震と海外の地震)。押せる範囲は観測点の丸と同じく指 22px・マウス 10px で、丸がそれより
   * 大きいときは丸の中ならどこでも。範囲に幾つもあるときは押した所にいちばん近いもの (`nearestEpicenter`)
   */
  function epicenter(pt: Pt, ev: Ev): EpicenterHit | undefined {
    const m = map();
    if (!m?.getLayer("hypocenters") || !m.getLayer("foreign")) return undefined;
    const reach = epicenterReach(byFinger(ev));
    const found = m
      .queryRenderedFeatures(
        [
          [pt.x - reach, pt.y - reach],
          [pt.x + reach, pt.y + reach],
        ],
        { layers: ["hypocenters", "foreign"] },
      )
      .flatMap((f): EpicenterHit[] => {
        if (f.geometry.type !== "Point") return [];
        const id = f.properties?.id;
        if (typeof id !== "string") return [];
        const p = m.project(f.geometry.coordinates as [number, number]);
        const foreignOne = f.layer.id === "foreign";
        return [
          {
            kind: foreignOne ? "foreign" : "quake",
            id,
            d2: (p.x - pt.x) ** 2 + (p.y - pt.y) ** 2,
            radius: radiusAt(
              foreignOne ? FOREIGN_RADIUS : HYPO_RADIUS,
              Number(f.properties?.m ?? 0),
            ),
            order: Number(f.properties?.order ?? 0),
          },
        ];
      });
    return nearestEpicenter(found, reach);
  }

  /**
   * 押した所の観測点の丸。丸は小さい (半径 2.5〜9 px) ので、押せる範囲を丸より広く取る。指は 44px 四方
   * (denpa の design.md の押せる大きさ)、マウスは 20px 四方。範囲に幾つもあるときは押した所にいちばん近いもの
   */
  function station(
    pt: Pt,
    ev: Ev,
  ): { properties: Record<string, unknown>; at: [number, number] } | undefined {
    const m = map();
    if (!m?.getLayer("intensity-stations")) return undefined;
    return nearestStation(
      nearPoints(m, ["intensity-stations"], pt, byFinger(ev) ? 22 : 10).map(
        ({ f, at, d2 }) => ({
          properties: f.properties as Record<string, unknown>,
          at,
          d2,
          order: Number(f.properties?.order ?? 0),
        }),
      ),
    );
  }

  /** 押した所の海しるの点。観測点の丸と同じく、押せる範囲は点より広い (指 22px・マウス 10px) */
  function marine(
    pt: Pt,
    ev: Ev,
  ): { properties: MarinePoint; at: [number, number] } | undefined {
    const m = map();
    // 海上保安部署等と潮汐推算の地点は、寄せたときだけ描く別の層 (`marine-office`・`marine-tide`)
    const layers = MARINE_LAYERS.filter((id) => m?.getLayer(id));
    if (!m || layers.length === 0) return undefined;
    return nearestMarine(
      nearPoints(m, layers, pt, byFinger(ev) ? 22 : 10).map(
        ({ f, at, d2 }) => ({
          properties: f.properties as MarinePoint,
          at,
          d2,
        }),
      ),
    );
  }

  /**
   * 押した所に一番近い点の印 (properties と位置)。海しるの点と同じく、押せる範囲は印より広い (指 22px・マウス 12px)。
   * `pick` が undefined を返す点は選ばない。火山の監視カメラと YouTube のライブカメラが使う
   */
  function point<P>(
    layer: string,
    pt: Pt,
    ev: Ev,
    pick: (props: Record<string, unknown>) => P | undefined,
  ): { properties: P; at: [number, number] } | undefined {
    const m = map();
    if (!m?.getLayer(layer)) return undefined;
    let best: { properties: P; at: [number, number]; d2: number } | undefined;
    for (const { f, at, d2 } of nearPoints(
      m,
      [layer],
      pt,
      byFinger(ev) ? 22 : 12,
    )) {
      const properties = pick(f.properties ?? {});
      if (properties !== undefined && (!best || d2 < best.d2))
        best = { properties, at, d2 };
    }
    return best;
  }

  /** 押した所のカメラの印 */
  const camera = (pt: Pt, ev: Ev) =>
    point("cameras", pt, ev, (p) => p as unknown as CameraPoint);

  /** 押した所の印 (properties の id と位置。id の無い点は選ばない) */
  const icon = (layer: string, pt: Pt, ev: Ev) =>
    point(layer, pt, ev, (p) =>
      typeof p.id === "string" ? { id: p.id } : undefined,
    );

  /** 押した所の台風の中心か予報円の中心。海しるの点と同じく、押せる範囲は点より広い (指 22px・マウス 10px) */
  function typhoon(
    pt: Pt,
    ev: Ev,
  ): { properties: TyphoonPoint; at: [number, number] } | undefined {
    const m = map();
    if (!m?.getLayer("typhoon-center")) return undefined;
    return nearestTyphoonPoint(
      nearPoints(m, ["typhoon-center"], pt, byFinger(ev) ? 22 : 10).map(
        ({ f, at, d2 }) => {
          const props = f.properties as TyphoonPoint;
          return { properties: props, at, d2, index: Number(props.index) };
        },
      ),
    );
  }

  /** 押した所の線。通行止めを先に見る。線は細いので、押せる範囲は指 22px・マウス 8px */
  function road(pt: Pt, ev: Ev): RoadLine | undefined {
    const m = map();
    if (!m?.getLayer("road-closed")) return undefined;
    const r = byFinger(ev) ? 22 : 8;
    const box: [[number, number], [number, number]] = [
      [pt.x - r, pt.y - r],
      [pt.x + r, pt.y + r],
    ];
    for (const layer of ["road-closed", "road-speed"]) {
      if (m.getLayoutProperty(layer, "visibility") === "none") continue;
      const f = m.queryRenderedFeatures(box, { layers: [layer] })[0];
      if (f) return f.properties as RoadLine;
    }
    return undefined;
  }

  return { epicenter, station, marine, camera, icon, typhoon, road };
}

/** 吹き出しを開く (地図ごと) */
export function openers(ctx: MapCtx) {
  /** 吹き出しを地図に置く */
  const show = (
    at: LngLat | [number, number],
    box: HTMLElement,
    options: Partial<ReturnType<typeof popupOptions>> & {
      anchor?: "bottom";
    } = {},
  ): Popup | undefined => {
    const map = ctx.map.peek();
    const P = ctx.Popup;
    if (!map || !P) return undefined;
    return new P({ ...popupOptions(ctx), ...options })
      .setLngLat(at)
      .setDOMContent(box)
      .addTo(map);
  };
  const ready = () => ctx.map.peek() !== undefined && ctx.Popup !== undefined;

  /** 押した避難場所の名前・住所と、どの災害に対応するか */
  function shelter(p: Record<string, unknown>, at: LngLat): void {
    if (!ready()) return;
    // MapLibre は GeoJSON の配列を文字列にして渡してくる
    const disasters = (
      typeof p.disasters === "string"
        ? (JSON.parse(p.disasters) as number[])
        : ((p.disasters as number[]) ?? [])
    ).map((i) => SHELTER_DISASTERS[i - 1]);
    const box = document.createElement("div");
    box.className = "shelter-pop";
    const line = (text: string, cls = "") => {
      const el = document.createElement("p");
      el.textContent = text;
      if (cls) el.className = cls;
      box.append(el);
    };
    line(String(p.name ?? ""), "bold");
    if (p.address) line(String(p.address), "small muted");
    if (disasters.length > 0)
      line(`指定緊急避難場所: ${disasters.join("、")}`, "small");
    if (p.shelter === true || p.shelter === "true") line("指定避難所", "small");
    if (p.welfare === true || p.welfare === "true") {
      line(
        p.accept
          ? `福祉避難所 (受け入れる人: ${String(p.accept)})`
          : "福祉避難所",
        "small",
      );
      line(
        "配慮の要る人のための避難所で、受け入れる人が決まっています。",
        "tiny muted",
      );
    }
    line(
      "国土地理院のデータで、最新でないことがあります。避難先は市町村の情報で確かめてください。",
      "tiny muted",
    );
    closePopups(ctx);
    ctx.popups.shelter = show(at, box);
  }

  /**
   * 押した市町村等の名前と、いま出ている警報・注意報 (重い順)、発表した府県予報区と時刻、詳しい内容へのリンク。
   * 段のラベルは WarningLevel.svelte と同じ形と色
   */
  function warning(code: string, at: LngLat): void {
    // 重ねる図が重なっている間と、地震か降灰予報の範囲を見ている間は塗りを隠しているので、吹き出しも出さない
    if (!ready() || ctx.warningsHidden.peek()) return;
    const props = now(ctx);
    const c = cityWarnings(props.warnings, code);
    if (!c) return;
    const box = document.createElement("div");
    box.className = "warning-pop";
    box.dataset.testid = "warning-pop";
    const name = document.createElement("p");
    name.className = "bold";
    name.textContent = c.name;
    const list = document.createElement("ul");
    list.className = "warning-kinds";
    for (const k of c.kinds) {
      const li = document.createElement("li");
      const label = document.createElement("span");
      const color = WARNING_COLORS[k.level];
      label.className = "level-label";
      label.textContent = kindText(k.name);
      if (color) {
        label.style.background = color.bg;
        label.style.color = color.fg;
      }
      li.append(label);
      list.append(li);
    }
    const from = document.createElement("p");
    from.className = "small muted";
    from.textContent = `${c.office.name}・${jstFull(c.reportedAt)} 発表`;
    box.append(name, list, from);
    if (props.officeHref) {
      const link = document.createElement("a");
      link.className = "small";
      link.href = props.officeHref(c.office.code);
      link.textContent = `${c.office.name}の警報・注意報を見る`;
      link.addEventListener("click", () => {
        ctx.popups.warning?.remove();
        now(ctx).onoffice?.();
      });
      const p = document.createElement("p");
      p.append(link);
      box.append(p);
    }
    closePopups(ctx);
    ctx.popups.warning = show(at, box);
  }

  /** 押した観測点の名前・震度・都道府県と市町村・設置者。震度のラベルは一覧の震度と同じ色 */
  function station(p: Record<string, unknown>, at: [number, number]): void {
    if (!ready()) return;
    const box = document.createElement("div");
    box.className = "station-pop";
    box.dataset.testid = "station-pop";
    const name = document.createElement("p");
    name.className = "bold";
    name.textContent = String(p.name ?? "");
    const int = document.createElement("p");
    const label = document.createElement("span");
    const c = INTENSITY_COLORS[String(p.int ?? "")];
    label.className = "level-label";
    label.textContent = String(p.label ?? "");
    if (c) {
      label.style.background = c.bg;
      label.style.color = c.fg;
    }
    int.append(label);
    box.append(name, int);
    for (const text of [p.place, p.owner]) {
      if (!text) continue;
      const el = document.createElement("p");
      el.className = "small muted";
      el.textContent = String(text);
      box.append(el);
    }
    closePopups(ctx);
    ctx.popups.station = show(at, box);
  }

  /** 押した点の名前・種類・水深か標高など (`marinePopup` が組んだ中身) */
  function marine(p: MarinePoint, at: [number, number]): void {
    if (!ready()) return;
    const box = document.createElement("div");
    box.className = "station-pop";
    box.dataset.testid = "marine-pop";
    for (const line of marinePopup(p)) box.append(popupLine(line));
    closePopups(ctx);
    const popup = show(at, box);
    ctx.popups.marine = popup;
    if (p.kind === "tide" && p.code) {
      box.classList.add("tide-pop");
      // 種類の行の下に、今日の推算の潮位を読んでから足す
      const body = document.createElement("div");
      body.className = "tide-body";
      const wait = document.createElement("p");
      wait.className = "small muted";
      wait.textContent = "推算の潮位を読んでいます";
      body.append(wait);
      box.children[1]?.after(body);
      void loadTide(p.code, body, () => ctx.popups.marine === popup);
    }
  }

  /**
   * カメラの吹き出し。開くと、サーバーの中継から気象庁のカメラのページを読んでいちばん新しい画像の名前を拾い、その画像も
   * 中継から読む (docs/design.md の 2.14)。開いている間は 10 分ごとに読み直し、閉じたらやめる。
   * 画面が隠れている間は読み直さない
   */
  let cameraTimer: ReturnType<typeof setInterval> | undefined;
  function camera(p: CameraPoint, at: [number, number]): void {
    if (!ready()) return;
    const page = cameraPageRelay(p.vc);
    if (!page) return;
    const box = document.createElement("div");
    box.className = "station-pop camera-pop";
    box.dataset.testid = "camera-pop";
    for (const l of cameraHead(p)) box.append(popupLine(l));
    const frameBox = document.createElement("div");
    frameBox.className = "camera-frame";
    const img = document.createElement("img");
    img.decoding = "async";
    img.hidden = true;
    const caption = popupLine({
      text: "画像を読んでいます",
      cls: "small muted",
    });
    frameBox.append(img);
    box.append(frameBox, caption);
    for (const l of cameraFoot(p)) box.append(popupLine(l));
    let shown: CameraFrame | undefined;
    const fail = (text: string) => {
      // 次の読み直しで同じ画像の名前が返っても、もう一度読む
      shown = undefined;
      img.hidden = true;
      img.removeAttribute("src");
      frameBox.dataset.state = "empty";
      caption.textContent = text;
    };
    img.onload = () => {
      // 無い名前にも、気象庁は 200 で小さな画像を返す
      if (img.naturalWidth < CAMERA_MIN_WIDTH) return fail(CAMERA_EMPTY);
      img.hidden = false;
      frameBox.dataset.state = "shown";
    };
    img.onerror = () => fail(CAMERA_FAILED);
    let loadedAt = 0;
    const load = async () => {
      loadedAt = Date.now();
      try {
        const r = await fetch(page);
        if (!r.ok) throw new Error(String(r.status));
        const frame = latestFrame(await r.text());
        if (ctx.popups.camera !== popup) return;
        if (!frame) return fail(CAMERA_EMPTY);
        caption.textContent = frameCaption(frame, Date.now(), relayStale(r));
        if (shown?.url === frame.url) return;
        shown = frame;
        img.alt = frameAlt(p, frame);
        img.src = frame.url;
      } catch {
        if (ctx.popups.camera === popup && !shown) fail(CAMERA_FAILED);
      }
    };
    closePopups(ctx);
    clearInterval(cameraTimer);
    const popup = show(at, box);
    if (!popup) return;
    ctx.popups.camera = popup;
    // 隠れている間は読み直さないので、戻ったときに前に読んでから 10 分たっていれば読み直す
    const onvisible = () => {
      if (!document.hidden && Date.now() - loadedAt >= CAMERA_REFRESH_MS)
        void load();
    };
    document.addEventListener("visibilitychange", onvisible);
    popup.on("close", () => {
      document.removeEventListener("visibilitychange", onvisible);
      if (ctx.popups.camera !== popup) return;
      clearInterval(cameraTimer);
      cameraTimer = undefined;
      ctx.popups.camera = undefined;
    });
    void load();
    cameraTimer = setInterval(() => {
      if (!document.hidden) void load();
    }, CAMERA_REFRESH_MS);
  }

  /**
   * ライブカメラの吹き出し。開くと `/api/livecams` で、サーバーが確かめたいまの配信を読み、配信中なら YouTube の
   * 埋め込みのプレーヤー (プライバシー強化モード) を出す。押すまでプレーヤーを読まない。閉じるとプレーヤーごと消える
   */
  function livecam(id: string, at: [number, number]): void {
    const c = livecamById(id);
    const map = ctx.map.peek();
    if (!map || !ctx.Popup || !c) return;
    const box = document.createElement("div");
    box.className = "station-pop livecam-pop";
    box.dataset.testid = "livecam-pop";
    for (const l of livecamHead(c)) box.append(popupLine(l));
    const body = document.createElement("div");
    body.append(
      popupLine({ text: "配信を確かめています", cls: "small muted" }),
    );
    box.append(body);
    closePopups(ctx);
    // プレーヤーの吹き出しは幅も高さも要る (200 px 以上)。狭い画面で印が端に近いと横に置けずにはみ出し、
    // 印の下に開くと下のタブと dock に隠れる。そこで開く前に、印を横の真ん中・縦の下寄り (真ん中から高さの 30% 下) へ
    // 移し (camera.ts で寄せる)、吹き出しを印の上に開く
    const narrow = map.getContainer().clientWidth < 640;
    if (narrow) {
      // 印が画面の縦の真ん中から 30% 下に来るよう、印の 30% 上の点を真ん中にする
      const p = map.project(at);
      moveCamera(map, {
        center: map.unproject([
          p.x,
          p.y - map.getContainer().clientHeight * 0.3,
        ]),
      });
    }
    const popup = show(at, box, {
      maxWidth: "none",
      ...(narrow ? { anchor: "bottom" as const } : {}),
    });
    if (!popup) return;
    ctx.popups.livecam = popup;
    popup.on("close", () => {
      if (ctx.popups.livecam === popup) ctx.popups.livecam = undefined;
    });
    void (async () => {
      let r: LivecamResponse | undefined;
      try {
        const res = await fetch(LIVECAMS_URL);
        if (res.ok) r = (await res.json()) as LivecamResponse;
      } catch {
        // 読めなければ、リンクだけを出す
      }
      if (ctx.popups.livecam !== popup) return;
      const text = livecamStatusText(r, c);
      const videoId = text ? undefined : r?.cams[c.id]?.videoId;
      // ソフトウェアで描いている端末・動きを減らす設定では、自動で再生しない (雨雲 (いま→予測) と同じ `loopStill`)
      const src = videoId
        ? embedUrl(videoId, !ctx.loopStill.peek())
        : undefined;
      body.replaceChildren();
      if (src) {
        // 埋め込みの決まり: 200×200 px 以上・何も重ねない・Referer を消さない (docs/design.md の 2.13)
        const f = document.createElement("iframe");
        f.className = "livecam-player";
        f.src = src;
        f.title = `${c.name} のライブカメラ (YouTube)`;
        f.allow = "autoplay; encrypted-media; picture-in-picture; fullscreen";
        f.allowFullscreen = true;
        f.referrerPolicy = "strict-origin-when-cross-origin";
        body.append(f);
      } else if (text) body.append(popupLine({ text, cls: "small muted" }));
      for (const l of livecamFoot(c, videoId)) body.append(popupLine(l));
      // 中身で高さが変わったので、置き場を決め直す
      popup.setLngLat(at);
    })();
  }

  /** 押した中心の名前・号数・中心気圧・最大風速・予報の時刻 (`typhoonPopup` が組んだ中身) */
  function typhoon(p: TyphoonPoint, at: [number, number]): void {
    const w = ctx.typhoonById.get(String(p.id));
    if (!ready() || !w) return;
    const box = document.createElement("div");
    box.className = "station-pop";
    box.dataset.testid = "typhoon-pop";
    for (const line of typhoonPopup(w, Number(p.index), jst))
      box.append(popupLine(line));
    closePopups(ctx);
    ctx.popups.typhoon = show(at, box);
  }

  /** 押した線の路線名・区間・規制の内容・更新の時刻 (`roadPopup` が組んだ中身) */
  function road(p: RoadLine, at: LngLat): void {
    if (!ready()) return;
    const box = document.createElement("div");
    box.className = "station-pop";
    box.dataset.testid = "road-pop";
    for (const line of roadPopup(p)) box.append(popupLine(line));
    closePopups(ctx);
    ctx.popups.road = show(at, box);
  }

  /** 止めるとき (カメラの読み直しをやめる) */
  const stop = () => clearInterval(cameraTimer);

  return {
    shelter,
    warning,
    station,
    marine,
    camera,
    livecam,
    typhoon,
    road,
    stop,
  };
}

/**
 * 潮汐推算の地点の、今日の推算の潮位を `/api/tide` から読み、満潮・干潮と 1 日の図を吹き出しに書く。
 * 図は値の高さを図の中で合わせるだけで、値は変えない。いまの時刻に縦の線を引く (開いた時刻のまま。動かさない)
 */
async function loadTide(
  code: string,
  body: HTMLElement,
  alive: () => boolean,
): Promise<void> {
  const say = (text: string) => {
    const el = document.createElement("p");
    el.className = "small muted";
    el.textContent = text;
    body.replaceChildren(el);
  };
  let day: TideDay;
  try {
    const r = await fetch(
      `${TIDE_URL}?${new URLSearchParams({ station: code })}`,
    );
    const j = (await r.json()) as TideDay | TideError;
    if (!alive()) return;
    if ("error" in j) return say(j.error);
    day = j;
  } catch {
    if (alive()) say("推算の潮位を読めませんでした");
    return;
  }
  const W = 240;
  const H = 56;
  const line = tidePolyline(day, W, H);
  const title = document.createElement("p");
  title.className = "small bold";
  title.textContent = `${tideDayLabel(day.date)} の推算の潮位 (cm)`;
  const ns = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(ns, "svg");
  svg.setAttribute("viewBox", `0 0 ${W} ${H}`);
  svg.setAttribute("preserveAspectRatio", "none");
  svg.setAttribute("class", "tide-chart");
  svg.setAttribute("role", "img");
  svg.setAttribute(
    "aria-label",
    `推算の潮位の 1 日の図。いちばん高い ${line.max} cm、いちばん低い ${line.min} cm`,
  );
  const pl = document.createElementNS(ns, "polyline");
  pl.setAttribute("points", line.points);
  pl.setAttribute("class", "tide-line");
  svg.append(pl);
  const t0 = Date.parse(day.start);
  const span = (day.tide.length - 1) * day.stepSec * 1000;
  const t = Date.now();
  if (span > 0 && t >= t0 && t <= t0 + span) {
    const x = ((t - t0) / span) * W;
    const nl = document.createElementNS(ns, "line");
    nl.setAttribute("x1", x.toFixed(1));
    nl.setAttribute("x2", x.toFixed(1));
    nl.setAttribute("y1", "0");
    nl.setAttribute("y2", String(H));
    nl.setAttribute("class", "tide-now");
    svg.append(nl);
  }
  const axis = document.createElement("p");
  axis.className = "tide-axis tiny muted";
  for (const label of ["0時", "6時", "12時", "18時", "24時"]) {
    const s = document.createElement("span");
    s.textContent = label;
    axis.append(s);
  }
  const turns = document.createElement("p");
  turns.className = "small tide-turns";
  // 満潮・干潮ごとに折り返さない塊にし、塊の間で折り返す
  const list = tideTurns(day).map(tideTurnText);
  if (list.length === 0)
    turns.textContent = "この日は満潮・干潮を拾えませんでした";
  for (const text of list) {
    const s = document.createElement("span");
    s.textContent = text;
    turns.append(s);
  }
  body.replaceChildren(title, svg, axis, turns);
}

/**
 * 地図を押したときの受け手を付ける (読み終えた `load` の後に 1 度)。
 * 観測点の丸を押すと、観測点の名前・震度・場所・設置者の吹き出し。押せる範囲は丸より広い (`station`)。
 * 上の層 (避難場所の印) を押したときはそちらだけ。震央の × と震度のラベルは吹き出しを持たないので、
 * その下の丸を選ぶ。どれでもなければ、ライブカメラ・火山の監視カメラの印・海しるの点・台風の中心・線・震源の丸の順
 */
export function bindClicks(
  ctx: MapCtx,
  map: MapLibreMap,
  open: ReturnType<typeof openers>,
): void {
  const hit = hits(ctx);
  // 地図のメニューを開いている間 (長押しの指を離したときの click も) は吹き出しを出さない
  map.on("click", "shelters", (e) => {
    if (ctx.placeMenu.peek()) return;
    const f = e.features?.[0];
    if (f) open.shelter(f.properties as Record<string, unknown>, e.lngLat);
  });
  map.on("click", (e) => {
    if (
      ctx.placeMenu.peek() ||
      map.queryRenderedFeatures(e.point, { layers: ["shelters"] }).length > 0
    )
      return;
    const s = hit.station(e.point, e.originalEvent);
    if (s) return open.station(s.properties, s.at);
    // YouTube のライブカメラ (観測点の丸の下、火山の監視カメラの上に描いている)
    const lc = hit.icon("livecams", e.point, e.originalEvent);
    if (lc) return open.livecam(lc.properties.id, lc.at);
    // 火山の監視カメラ (海しるの点の上に描いている)
    const cam = hit.camera(e.point, e.originalEvent);
    if (cam) return open.camera(cam.properties, cam.at);
    // 海しるの点 (観測点の丸の下に描いている)
    const mk = hit.marine(e.point, e.originalEvent);
    if (mk) return open.marine(mk.properties, mk.at);
    // 台風の実況の中心と予報円の中心 (海しるの点の下、通行止めの線の上に描いている)
    const ty = hit.typhoon(e.point, e.originalEvent);
    if (ty) return open.typhoon(ty.properties, ty.at);
    // 災害時の通行止めと通れた道 (目安) の線 (点の下に描いている)
    const rd = hit.road(e.point, e.originalEvent);
    if (rd) return open.road(rd, e.lngLat);
    // 震源の丸 (線と点の下に描いている)。押すと一覧でその地震を選んだのと同じにする
    const ep = hit.epicenter(e.point, e.originalEvent);
    if (ep) {
      closePopups(ctx);
      now(ctx).onpick?.(ep.kind, ep.id);
    }
  });
  // マウスでは押せるものの上でだけ指の形にする
  for (const id of POINTER_LAYERS) {
    map.on("mouseenter", id, () => {
      map.getCanvas().style.cursor = "pointer";
    });
    map.on("mouseleave", id, () => {
      map.getCanvas().style.cursor = "";
    });
  }
  // 塗った市町村等を押すと、出ている警報・注意報の吹き出し。上の層 (避難場所の印・観測点の丸・ライブカメラと
  // 火山の監視カメラの印・海しるの点・台風の中心・通行止めと通れた道の線・震源の丸) を押したときはそちらだけ
  map.on("click", "warning-fill", (e) => {
    if (
      ctx.placeMenu.peek() ||
      map.queryRenderedFeatures(e.point, { layers: ["shelters"] }).length > 0 ||
      hit.station(e.point, e.originalEvent) ||
      hit.icon("livecams", e.point, e.originalEvent) ||
      hit.camera(e.point, e.originalEvent) ||
      hit.marine(e.point, e.originalEvent) ||
      hit.typhoon(e.point, e.originalEvent) ||
      hit.road(e.point, e.originalEvent) ||
      hit.epicenter(e.point, e.originalEvent)
    )
      return;
    const code = e.features?.[0]?.properties?.code;
    if (typeof code === "string") open.warning(code, e.lngLat);
  });
  // 面は塗っていない所にもあるので、塗った所の上でだけ指の形にする。上の押せるもの (震源の丸など) の上でも指の形
  map.on("mousemove", "warning-fill", (e) => {
    const code = e.features?.[0]?.properties?.code;
    const over =
      map.queryRenderedFeatures(e.point, {
        layers: POINTER_LAYERS.filter((id) => map.getLayer(id)),
      }).length > 0;
    map.getCanvas().style.cursor =
      over || (typeof code === "string" && ctx.paintedCities.has(code))
        ? "pointer"
        : "";
  });
  map.on("mouseleave", "warning-fill", () => {
    map.getCanvas().style.cursor = "";
  });
}
