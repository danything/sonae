/**
 * 緊急地震速報の P 波・S 波の広がりの円を描く (docs/map.md の「緊急地震速報の揺れの広がり」)。
 *
 * - 円を描く緊急地震速報 (`waveSources`) が出たときに、初めて走時表を読む
 * - 円は地図の画像のすぐ上 (震央の × や震度のラベルの下) に重ねた SVG。線は数秒に 1 度だけ描き、あいだは transform の
 *   アニメーション (`Element.animate`) で広げる。動かすのはブラウザの合成なので、地図も JS も毎コマは動かない
 * - 地図を動かしたら、重ねた箱ごと transform で付いていき、描いた範囲を外れたら描き直す。拡大縮小の途中は、地図も毎コマ
 *   描かれているので、円も同じコマで描き直す (線の太さが揺れず、地図とずれない)。止まったら transform の動きに戻す
 * - 画面 (タブ) が見えない間は止める。ソフトウェアで描いている端末 (`data-lite`) と動きを減らす設定では広げず、
 *   報が替わったときと、円が出る・消える時刻 (波が地表に届く・時間切れ) にだけ描く
 *   (強震モニタが出し始めに 1 枚だけ読んで止まるのと同じ。docs/design.md の 6.3)
 * - 取消・最終報・発生から `WAVE_MAX_MS` を過ぎたら消す
 */
import type { Map as MapLibreMap } from "maplibre-gl";

import {
  type Box,
  mercatorOffset,
  nextWaveChange,
  type Phase,
  ringBounds,
  ringBox,
  ringPath,
  ringTransform,
  TRAVEL_URL,
  type TravelTable,
  waveKm,
  waveMotion,
  type WaveSource,
  waveSources,
} from "#lib/map/waves.ts";

import { svg } from "../h.ts";
import { computed, effect, signal } from "../signal.ts";
import { motion as device } from "./camera.ts";
import { type MapCtx, sig } from "./context.ts";
import { followWave } from "./focus.ts";
import { eewSig } from "./layers-quake.ts";

/** 画面の外へ余分に描いておく幅 (px)。地図をこれより動かしたら描き直す */
const MARGIN = 128;
/** 拡大縮小の途中で手が止まったとき (つまんだままなど)、円をまた広げ始めるまで (ms) */
const ZOOM_IDLE_MS = 200;
/** 円が見える範囲を出そうかを見る間隔 (ms) */
const FOLLOW_MS = 1000;

/** 経度 `lng` を、`center` にいちばん近い側の経度にする */
const nearLng = (lng: number, center: number) =>
  lng + Math.round((center - lng) / 360) * 360;

/** 円 1 本 */
interface Ring {
  box: SVGSVGElement;
  /** 淡い光と線 */
  glow: SVGPathElement[];
  line: SVGPathElement;
  animation: Animation | undefined;
  /** 描き直す時刻 (ms) */
  redrawAt: number;
}

function createRing(phase: Phase): Ring {
  const glow = [1, 2, 3].map(() => svg("path", { class: "glow" }));
  const line = svg("path", { class: "line" });
  const box = svg("svg", { class: `eew-wave ${phase}` }, glow, line);
  return { box, glow, line, animation: undefined, redrawAt: 0 };
}

/** 地図の上に重ねる円。`still` は広げない */
class WaveOverlay {
  private readonly root = document.createElement("div");
  private readonly pane = document.createElement("div");
  private readonly rings = new Map<string, Ring>();
  private sources: WaveSource[] = [];
  private table: TravelTable | null = null;
  private still = false;
  /** 拡大縮小の途中か (円は動かさず、毎コマ描く) */
  private zooming = false;
  /** いま出している円の時刻 (広げないとき。地図を動かして描き直しても、この時刻のまま) */
  private at = 0;
  /** 地図の動きに合わせて描き直したときに呼ぶ (次に描き直す時刻が早まることがあるため) */
  onredraw: ((now: number) => void) | undefined;
  /** 描いたときの地図の中心 (経度・緯度と、画面の位置)・ズーム・大きさ */
  private base = { lng: 0, lat: 0, x: 0, y: 0, zoom: 0, width: 0, height: 0 };

  constructor(private readonly map: MapLibreMap) {
    this.root.className = "eew-waves";
    this.root.setAttribute("aria-hidden", "true");
    this.root.append(this.pane);
    map.getCanvas().after(this.root);
  }

  /** 描くものを替えて、全部描く */
  show(
    sources: WaveSource[],
    table: TravelTable | null,
    now: number,
    still: boolean,
  ): void {
    this.sources = table ? sources : [];
    this.table = table;
    this.at = now;
    this.still = still;
    this.redraw(now);
  }

  clear(): void {
    this.sources = [];
    for (const ring of this.rings.values()) {
      ring.animation?.cancel();
      ring.box.remove();
    }
    this.rings.clear();
  }

  /** 次に円を描き直す時刻 (ms)。広げていなければ Infinity */
  get next(): number {
    return Math.min(...[...this.rings.values()].map((r) => r.redrawAt));
  }

  /** 描き直す時刻が来た円だけ描き直す */
  tick(now: number): void {
    for (const src of this.sources)
      for (const phase of ["p", "s"] as const) {
        const ring = this.rings.get(`${src.eventId} ${phase}`);
        if (ring && ring.redrawAt <= now)
          this.draw(ring, src, phase, now, this.still);
      }
  }

  /** 地図が動いた。拡大縮小なら描き直し、動かしただけなら描いた範囲で足りる間は箱ごと動かす */
  move(): void {
    if (this.rings.size === 0) return;
    const { map, base } = this;
    if (map.getZoom() !== base.zoom) {
      this.zooming = true;
      this.refit();
      return;
    }
    // 日付変更線をまたいで動かしても、近い側の経度で測る
    const center = map.project([
      nearLng(base.lng, map.getCenter().lng),
      base.lat,
    ]);
    const x = center.x - base.x;
    const y = center.y - base.y;
    if (Math.abs(x) > MARGIN || Math.abs(y) > MARGIN) this.refit();
    else this.pane.style.transform = `translate(${x}px, ${y}px)`;
  }

  /** 地図が止まった。拡大縮小の後なら、また広げ始める */
  settle(): void {
    if (!this.zooming) return;
    this.zooming = false;
    this.refit();
  }

  /** 地図の動きや大きさに合わせて描き直す */
  refit(): void {
    const now = this.still ? this.at : Date.now();
    this.redraw(now);
    if (!this.still) this.onredraw?.(now);
  }

  /** いまの地図に合わせて全部描く */
  private redraw(now: number): void {
    const { map } = this;
    const { clientWidth: width, clientHeight: height } = map.getContainer();
    const { lng, lat } = map.getCenter();
    const { x, y } = map.project([lng, lat]);
    this.base = { lng, lat, x, y, zoom: map.getZoom(), width, height };
    this.root.style.width = `${width}px`;
    this.root.style.height = `${height}px`;
    this.pane.style.transform = "";
    const keep = new Set<string>();
    for (const src of this.sources)
      for (const phase of ["p", "s"] as const) {
        const key = `${src.eventId} ${phase}`;
        let ring = this.rings.get(key);
        if (!ring) {
          ring = createRing(phase);
          this.rings.set(key, ring);
          this.pane.append(ring.box);
        }
        keep.add(key);
        this.draw(ring, src, phase, now, this.still || this.zooming);
      }
    for (const [key, ring] of this.rings) {
      if (keep.has(key)) continue;
      ring.animation?.cancel();
      ring.box.remove();
      this.rings.delete(key);
    }
  }

  /** `now` の円を描き、`still` でなければ広げ始める */
  private draw(
    ring: Ring,
    src: WaveSource,
    phase: Phase,
    now: number,
    still: boolean,
  ): void {
    const old = ring.animation;
    ring.animation = undefined;
    const table = this.table;
    if (!table) return;
    const { lat, depthKm } = src;
    const { base } = this;
    const elapsedS = (now - src.origin) / 1000;
    // MapLibre の世界の幅は、ズーム 0 で 512px
    const unit = (512 * 2 ** base.zoom) / (2 * Math.PI);
    const motion = still ? null : waveMotion(table, phase, src, elapsedS, unit);
    const km = motion?.drawnKm ?? waveKm(table, phase, depthKm, elapsedS);
    // 出ていない円は、出る時刻 (`nextWaveChange`) に描く
    ring.redrawAt = motion
      ? now + motion.redrawS * 1000
      : km !== null && !this.still
        ? now + ZOOM_IDLE_MS
        : Infinity;
    const frames = (motion?.frames ?? []).map((f) => ({
      offset: f.offset,
      to: ringTransform(lat, km ?? 0, f.km, unit),
    }));
    // 震央の位置。描いたときの地図で測る (地図が動いている途中に描き直しても、箱の中の位置は同じ)
    const [dx, dy] = mercatorOffset(
      [base.lng, base.lat],
      [nearLng(src.lon, base.lng), lat],
    );
    const c = { x: base.x + dx * unit, y: base.y + dy * unit };
    const view: Box = {
      left: -MARGIN - c.x,
      top: -MARGIN - c.y,
      right: base.width + MARGIN - c.x,
      bottom: base.height + MARGIN - c.y,
    };
    const ends = frames.length ? [frames[0]!.to, frames.at(-1)!.to] : [];
    const box = km ? ringBounds(lat, km, unit, ringBox(view, ends)) : null;
    const solid = box && km ? ringPath(lat, km, unit, box, false) : "";
    ring.box.style.display = solid ? "" : "none";
    old?.cancel();
    if (!solid || !box || !km) return;
    // SVG の箱は px の整数の位置に置く (半端だとブラウザが丸め、描き直すたびに円が 1px ほど揺れる)
    const left = Math.floor(c.x + box.left);
    const top = Math.floor(c.y + box.top);
    const w = Math.ceil(c.x + box.right) - left;
    const h = Math.ceil(c.y + box.bottom) - top;
    ring.box.setAttribute("viewBox", `${left - c.x} ${top - c.y} ${w} ${h}`);
    Object.assign(ring.box.style, {
      left: `${left}px`,
      top: `${top}px`,
      width: `${w}px`,
      height: `${h}px`,
      transformOrigin: `${c.x - left}px ${c.y - top}px`,
    });
    for (const path of ring.glow) path.setAttribute("d", solid);
    ring.line.setAttribute(
      "d",
      phase === "p" ? ringPath(lat, km, unit, box, true) : solid,
    );
    if (!motion) return;
    ring.animation = ring.box.animate(
      frames.map(({ offset, to }) => ({
        offset,
        transform: `translateY(${to.ty}px) scale(${to.sx}, ${to.sy})`,
      })),
      { duration: motion.lengthS * 1000, fill: "both" },
    );
    // 描き終えるのが遅れても時刻どおりの大きさになるよう、始まりの時刻を決めておく。最初のコマの時刻はこれより少し前に
    // なるので、その前も最初の大きさにする (`both`。`forwards` だと、描き直すたびに 1 コマだけ 1 割大きく出る)
    ring.animation.startTime = performance.now() - (Date.now() - now);
  }
}

export function setupWaveLayers(ctx: MapCtx): void {
  const { p } = ctx;
  const table = signal<TravelTable | null>(null);
  /** 円を広げない端末か (ソフトウェアで描いている・動きを減らす設定) */
  const still = signal(false);
  /** 画面 (タブ) が見えているか */
  const visible = signal(true);
  let loading = false;

  effect(() => {
    const reduce = matchMedia("(prefers-reduced-motion: reduce)");
    const seen = () => (still.value = device.still());
    seen();
    reduce.addEventListener("change", seen);
    const onvisible = () =>
      (visible.value = document.visibilityState === "visible");
    onvisible();
    document.addEventListener("visibilitychange", onvisible);
    return () => {
      reduce.removeEventListener("change", seen);
      document.removeEventListener("visibilitychange", onvisible);
    };
  });

  // 走時表は、円を描く緊急地震速報が初めて出たときに読む (読めなければ、次の報で読み直す)
  effect(() => {
    const eews = p.eews.value;
    if (table.value || loading || waveSources(eews, Date.now()).length === 0)
      return;
    loading = true;
    fetch(TRAVEL_URL)
      .then((r) => {
        if (!r.ok) throw new Error(`jma2001.json: ${r.status}`);
        return r.json() as Promise<TravelTable>;
      })
      .then((t) => {
        table.value = t;
      })
      .catch((err: unknown) => {
        console.warn(`走時表を読めませんでした: ${err}`);
        loading = false;
      });
  });

  // 重ねる箱は地図ごとに 1 つ。地図を捨てるときは MapLibre が箱ごと消す
  const overlay = signal<WaveOverlay | null>(null);
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const o = new WaveOverlay(map);
    map.on("move", () => o.move());
    map.on("moveend", () => o.settle());
    map.on("resize", () => o.refit());
    overlay.value = o;
    return () => {
      o.clear();
      overlay.value = null;
    };
  });

  // 寄せた緊急地震速報の P 波の円が見える範囲を出そうなら、地図を引く (見えない間と、広げない端末では引かない)
  const follows = computed(
    () => visible.value && !still.value && p.eews.value.length > 0,
  );
  effect(() => {
    const map = ctx.map.value;
    const t = table.value;
    if (!map || !t || !follows.value) return;
    const timer = setInterval(() => followWave(ctx, map, t), FOLLOW_MS);
    return () => clearInterval(timer);
  });

  let drawnSig = "";
  let drawnOn: WaveOverlay | null = null;
  effect(() => {
    const o = overlay.value;
    if (!o) return;
    const eews = p.eews.value;
    const t = table.value;
    // 見えない間は止め、見えたら描き直す
    if (!visible.value) {
      o.clear();
      drawnSig = "";
      return;
    }
    const moving = !still.value;
    // 地図を作り直したら、前の地図に描いた印は使えない
    if (o !== drawnOn) drawnSig = "";
    drawnOn = o;
    let timer: ReturnType<typeof setTimeout> | undefined;
    /** `changed`: 円が出る・消える時刻が来た */
    const tick = (changed: boolean) => {
      const now = Date.now();
      const sources = waveSources(eews, now);
      const next = sig(eewSig(eews), sources, t !== null, moving);
      if (changed || next !== drawnSig) {
        drawnSig = next;
        o.show(sources, t, now, !moving);
      }
      // 描く地震が無くなったら (取消・最終報・時間切れ) 消えて止まる
      clearTimeout(timer);
      if (sources.length === 0 || !t) return;
      o.tick(now);
      arm(t, now);
    };
    /** `now` より後の、次に描く時刻まで待つ */
    const arm = (loaded: TravelTable, now: number) => {
      clearTimeout(timer);
      const change = nextWaveChange(eews, loaded, now) ?? Infinity;
      const at = Math.min(o.next, change);
      if (at < Infinity)
        timer = setTimeout(() => tick(at === change), at - Date.now());
    };
    tick(false);
    if (t) o.onredraw = (now) => arm(t, now);
    return () => {
      clearTimeout(timer);
      o.onredraw = undefined;
    };
  });
}
