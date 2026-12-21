/**
 * 現在地 (QuakeMap.svelte の同じ所を写したもの)。オンの間だけ watchPosition で追う。既定はオン。位置は端末の中で描き、
 * 入る市町村等を開いているときの通知の「住んでいる地域と現在地」に使うだけで、サーバーには送らない。
 * 選んだオン・オフは端末に覚え、開いたときは `#lib/map/locate.ts` の決まりで自動で始める
 */
import {
  autoLocate,
  type GeoPermission,
  LOCATE_PREF,
  readLocate,
} from "#lib/map/locate.ts";
import { meFeatures } from "#lib/map/style.ts";
import { readPref, writePref } from "#lib/prefs.ts";

import { take } from "../h.ts";
import { icon } from "../icon.ts";
import { computed, effect, onCleanup, type Signal, signal } from "../signal.ts";
import { trackHere } from "../state/push-client.ts";
import { moveCamera } from "./camera.ts";
import { type MapCtx, setData } from "./context.ts";

type Locating = "off" | "waiting" | "on";

export interface Locate {
  button: HTMLButtonElement;
  /** 位置を取れないわけ (無ければ空)。操作の 1 行の上に積んで出す */
  note: Signal<string>;
}

/** `el` はサーバー (Razor の Slices/Map) が描いた現在地のボタン */
export function setupLocate(ctx: MapCtx, el: HTMLButtonElement): Locate {
  const locating = signal<Locating>("off");
  /** オンを覚えているか。許可を待っていて追っていない間も true (ボタンはオンの見た目で、押すと始める) */
  const remembered = signal(false);
  /** オンを覚えているのに、まだ追っていない (開いたときに許可が無かった) */
  const paused = computed(() => remembered.value && locating.value === "off");
  const note = signal("");
  const me = signal<{ lon: number; lat: number; accuracy: number } | undefined>(
    undefined,
  );
  let watchId: number | undefined;
  /** 今回始めてから、もう寄せたか (寄せるのは押して始めたときの最初の 1 回だけ。自動で始めたときは寄せない) */
  let panned = false;

  function stop(): void {
    if (watchId !== undefined) navigator.geolocation.clearWatch(watchId);
    watchId = undefined;
    locating.value = "off";
    me.value = undefined;
  }

  /** 人が選んだ (か、許可が拒まれた) オン・オフを覚える。既定はオンなので、オフも覚える */
  function remember(on: boolean): void {
    remembered.value = on;
    writePref(LOCATE_PREF, on ? "on" : "off");
  }

  /** 追い始める。`pan` は押して始めたとき (最初に取れた所へ寄せる) */
  function start(pan: boolean): void {
    if (!("geolocation" in navigator)) {
      // 開いたときに自動で始めようとしたときは、何も言わずにオフにする (押したときだけ言う)
      if (pan) note.value = "このブラウザは位置を取れません";
      remember(false);
      return;
    }
    locating.value = "waiting";
    panned = !pan;
    watchId = navigator.geolocation.watchPosition(
      (pos) => {
        locating.value = "on";
        me.value = {
          lon: pos.coords.longitude,
          lat: pos.coords.latitude,
          accuracy: pos.coords.accuracy,
        };
      },
      (err) => {
        // 許可されなかったときは追うのをやめ、オフを覚える (聞き直さない)。一時的に取れないだけなら追い続ける
        if (err.code === err.PERMISSION_DENIED) {
          stop();
          remember(false);
          note.value =
            "位置の利用が許可されていません。ブラウザのサイトの設定で許可すると使えます";
        } else if (locating.peek() === "waiting") {
          note.value =
            "位置を取れませんでした。しばらくすると、取れたら出します";
        }
      },
      { enableHighAccuracy: true, maximumAge: 30_000, timeout: 30_000 },
    );
  }

  function toggle(): void {
    note.value = "";
    if (locating.peek() !== "off") {
      stop();
      remember(false);
      return;
    }
    // 覚えたオンで待っているときに押しても、ここで始める (許可の窓は押したこの操作の中で出る)
    remember(true);
    start(true);
  }

  // 開いたとき: オフを選んでいなければ (既定はオン)、位置の許可がもうあれば自動で始める。まだ選んでいない
  // 端末は許可を聞く (断られたらオフを覚える)。人がオンにした端末で許可が消えていたら、押すのを待つ。
  // 許可が変わったら (サイトの設定で変えたとき) 合わせる。拒まれたらオフを覚える (聞き直さない)
  {
    remembered.value = readLocate(readPref(LOCATE_PREF)) !== "off";
    let status: PermissionStatus | undefined;
    let gone = false;
    const apply = (p: GeoPermission) => {
      // 覚えた選択は、許可が変わったときにも読み直す (押して選び直していることがある)
      const next = autoLocate(readLocate(readPref(LOCATE_PREF)), p);
      if ((next === "start" || next === "ask") && locating.peek() === "off")
        start(false);
      else if (next === "forget") {
        stop();
        remember(false);
      }
    };
    void (async () => {
      let p: GeoPermission = "unknown";
      try {
        status = await navigator.permissions.query({ name: "geolocation" });
        p = status.state;
      } catch {
        // query が無い・geolocation を聞けないブラウザは unknown のまま (autoLocate が決める。まだ選んでいなければ聞く)
      }
      if (gone) return;
      apply(p);
      if (status) {
        const s = status;
        s.onchange = () => apply(s.state);
      }
    })();
    onCleanup(() => {
      gone = true;
      if (status) status.onchange = null;
      if (watchId !== undefined) navigator.geolocation.clearWatch(watchId);
    });
  }

  // 現在地が入る市町村等を、開いているときの通知の範囲に使う (端末の中だけ。緯度・経度は送らない)。
  // 前の市町村等の中にいる間は面を引き直さない (`trackHere`)
  effect(() => {
    const at = me.value;
    void trackHere(at ? { lat: at.lat, lon: at.lon } : undefined);
  });
  // 地図が外れたら (位置も追わなくなる) 現在地の市町村等を空にする
  onCleanup(() => void trackHere(undefined));

  // 現在地を描き、押して始めたときは最初に取れたときだけそこへ寄せる
  effect(() => {
    const map = ctx.map.value;
    if (!map) return;
    const at = me.value;
    setData(
      map,
      "me",
      at
        ? meFeatures(at.lon, at.lat, at.accuracy)
        : { type: "FeatureCollection", features: [] },
    );
    if (at && !panned) {
      panned = true;
      note.value = "";
      // 人が現在地のボタンを押して寄せた所なので、詳しい内容を閉じても元の位置へ戻さない
      ctx.keeper.moved();
      moveCamera(map, {
        center: [at.lon, at.lat],
        zoom: Math.max(map.getZoom(), 13),
      });
    }
  });

  const button = take(el, {
    "aria-pressed": () =>
      paused.value ? "mixed" : String(locating.value !== "off"),
    "aria-label": () =>
      paused.value
        ? "現在地の表示はオンです (押すと位置を探します)"
        : locating.value === "off"
          ? "現在地を表示"
          : locating.value === "waiting"
            ? "現在地を探しています (押すとやめる)"
            : "現在地の表示をやめる",
    title: () =>
      paused.value
        ? "現在地の表示はオンです。押すと位置を探します"
        : locating.value === "off"
          ? "現在地を表示"
          : "現在地の表示をやめる",
    onclick: toggle,
    disabled: () => !ctx.map.value,
    "data-locating": () => (paused.value ? "paused" : locating.value),
  });
  // アイコンは追っている間だけ替える (サーバーが描いた「locate」のアイコンはそのまま使う)
  let shown = "locate";
  effect(() => {
    const name = locating.value === "on" ? "locate-fixed" : "locate";
    if (name === shown) return;
    shown = name;
    button.replaceChildren(icon(name));
  });
  return { button, note };
}
