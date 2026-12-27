/**
 * 画面 1 枚ぶんの、ブラウザで持つ状態。選んだもの・地図に渡すもの・
 * 題・カレンダー・スマホの形のタブ。一覧・数・先頭に貼るもの・dock の字はサーバーが view で渡す (bind で入れる)
 */
import { targetOf } from "#lib/auto-open.ts";
import { activeEews } from "#lib/eew.ts";
import { evacPortalFor } from "#lib/evac.ts";
import { jst, quakeName, weatherTitle } from "#lib/format.ts";
import { typhoonsOnMap } from "#lib/map/typhoon.ts";
import {
  isTsunamiActive,
  type Quake,
  type SonaeEvent,
  warningsByOffice,
} from "#lib/model.ts";
import { PHONE_FORM } from "#lib/phone-form.ts";
import type { Place } from "#lib/places.ts";
import { removePref } from "#lib/prefs.ts";
import {
  dayKey,
  type Kind,
  OFFICE_PREFIX,
  pickOnly,
  readView,
  selectHref,
  UNSELECT,
  viewHref,
} from "#lib/view.ts";

import type { App } from "../app.ts";
import { aboutHref as aboutHrefOf } from "../dialogs/state.ts";
import { computed, effect, type ReadSignal, signal } from "../signal.ts";
import type { Alerter } from "../state/alerter.ts";
import type { Live } from "../state/live.ts";
import { sync } from "../state/sync.ts";
import { only as clientOnly, query as clientQuery } from "./client.ts";

const quakeTime = (q: Quake) => q.originTime ?? q.updatedAt;

/** `matchMedia` を追う signal (無い所では `fallback`) */
function media(query: string, fallback = false): ReadSignal<boolean> {
  if (typeof matchMedia !== "function") return signal(fallback);
  const mq = matchMedia(query);
  const s = signal(mq.matches);
  const on = () => (s.value = mq.matches);
  mq.addEventListener?.("change", on);
  return s;
}

/**
 * 画面の状態を作る。effect を使うので、持ち主 (root・部品の mount) の中で呼ぶ
 */
export function createPage(app: App) {
  const { router } = app;
  const live: Live = app.live;
  const alerter: Alerter = app.alerter;
  const data = app.data;

  const params = computed(() => router.url.value.searchParams);
  const v = computed(() => readView(params.value));
  const snap = computed(() => live.view(data.value.snapshot));
  const phone = media(PHONE_FORM);

  /** 緊急地震速報。訓練・試験を出していないときは、SSE で来たもの (通常だけ) を重ねる */
  const allEews = computed(() => {
    const d = data.value;
    const s = snap.value;
    return d.training
      ? d.eewHistory
      : [
          ...s.eews.filter(
            (e) => !d.eewHistory.some((h) => h.eventId === e.eventId),
          ),
          ...d.eewHistory.map(
            (h) => s.eews.find((e) => e.eventId === h.eventId) ?? h,
          ),
        ];
  });
  /** 府県予報区ごとの、いま出ている気象警報・注意報 */
  const allOffices = computed(() => warningsByOffice(snap.value.warnings));
  // ---- 種類で絞るチップ (全部か 1 つの種類。端末に覚える) ----
  const only = clientOnly;
  // 前の形 (隠す種類の配列) と、前の地図の層のオン・オフは読まずに消す
  removePref("list.hidden");
  removePref("map.layers");

  // ---- 地図と強震モニタに出す、いま出ているもの ----
  const activeTsunamis = computed(() =>
    snap.value.tsunamis.filter((t) => isTsunamiActive(t, live.now)),
  );
  /** いま出ている緊急地震速報 (取消・最終報の後も 3 分は残る。訓練・試験は除く) */
  const liveEews = computed(() => activeEews(snap.value.eews, live.now));
  const pinnedEews = computed(() => liveEews.value.filter((e) => !e.cancelled));
  /** 地図が選んだ地震の観測点を置いたときの、位置の引けなかった観測点 */
  const stationMiss = signal<{ id: string; missing: string[] } | null>(null);

  // ---- 選んだもの (SSE で続報が来たら差し替える) ----
  // 押したら、詳しい内容を読み終える前から行き先の選んだものにする (地図が先に寄せ始める。router の pending)
  const target = computed(() =>
    readView((router.pending.value ?? router.url.value).searchParams),
  );
  const sel = () => target.value.selected;
  /** 読んだ詳しい内容 (`data`) の値は、いま選んだものの値のときだけ使う (読み終える前は前に選んだもの) */
  const mine = <T>(x: T | null | undefined, id: (x: T) => string) =>
    x && id(x) === sel()?.id ? x : null;
  /** 長周期地震動に関する観測情報を地震識別番号で引く */
  const longPeriodOf = (q: Quake | null | undefined) =>
    q?.eventId
      ? snap.value.longPeriods.find(
          (lp) => lp.eventId === q.eventId && lp.status === q.status,
        )
      : undefined;
  const selQuake = computed(() =>
    sel()?.kind === "quake"
      ? (snap.value.quakes.find((q) => q.id === sel()?.id) ??
        mine(data.value.quake, (q) => q.id))
      : null,
  );
  const selLongPeriod = computed(
    () =>
      longPeriodOf(selQuake.value) ??
      (selQuake.value && mine(data.value.quake, (q) => q.id)
        ? data.value.longPeriod
        : null),
  );
  const selTsunami = computed(() =>
    sel()?.kind === "tsunami"
      ? (snap.value.tsunamis.find((t) => t.id === sel()?.id) ??
        mine(data.value.tsunami, (t) => t.id))
      : null,
  );
  const selEew = computed(() =>
    sel()?.kind === "eew"
      ? (allEews.value.find((e) => e.eventId === sel()?.id) ??
        mine(data.value.eew, (e) => e.eventId))
      : null,
  );
  const selVolcano = computed(() =>
    sel()?.kind === "volcano"
      ? (snap.value.volcanoes.find((x) => x.id === sel()?.id) ??
        mine(data.value.volcano, (x) => x.id))
      : null,
  );
  const selForeign = computed(() =>
    sel()?.kind === "foreign"
      ? (snap.value.foreignQuakes.find((x) => x.id === sel()?.id) ??
        mine(data.value.foreign, (x) => x.id))
      : null,
  );
  const selInfo = computed(() =>
    sel()?.kind === "info"
      ? (snap.value.advisories.find((a) => a.id === sel()?.id) ??
        mine(data.value.advisory, (x) => x.id))
      : null,
  );
  /** 選んだ府県予報区の警報・注意報 (`w=office-<コード>`)。解除されて無くなったら null */
  const selOffice = computed(() => {
    const s = sel();
    return s?.kind === "weather" && s.id.startsWith(OFFICE_PREFIX)
      ? (allOffices.value.find(
          (o) => `${OFFICE_PREFIX}${o.office.code}` === s.id,
        ) ?? null)
      : null;
  });
  /** 選んだ府県予報区の早期注意情報 (警報・注意報が無くても出す) */
  const selOutlooks = computed(() => {
    const s = sel();
    const id = s?.kind === "weather" ? s.id : "";
    if (!id.startsWith(OFFICE_PREFIX)) return [];
    const code = id.slice(OFFICE_PREFIX.length);
    return snap.value.outlooks.filter((o) => o.office.code === code);
  });
  /** 住んでいる地域の都道府県の防災ポータル */
  const evacPortal = computed(() => evacPortalFor(alerter.prefs.home?.code));
  const selWeather = computed(() => {
    const s = sel();
    return s?.kind === "weather" && !s.id.startsWith(OFFICE_PREFIX)
      ? (snap.value.weatherInfos.find((x) => x.id === s.id) ??
          mine(data.value.weatherInfo, (x) => x.id))
      : null;
  });
  /** 選んだもの (「読み上げを聞く」が読むもの)。府県予報区は、出ている種別ごとの報 */
  const selEvents = computed((): SonaeEvent[] => {
    const seq = 0;
    const q = selQuake.value;
    if (q) return [{ seq, type: "quake", data: q }];
    const t = selTsunami.value;
    if (t) return [{ seq, type: "tsunami", data: t }];
    const e = selEew.value;
    if (e) return [{ seq, type: "eew", data: e }];
    const v = selVolcano.value;
    if (v) return [{ seq, type: "volcano", data: v }];
    const i = selInfo.value;
    if (i) return [{ seq, type: "advisory", data: i }];
    const w = selWeather.value;
    if (w) return [{ seq, type: "weather", data: w }];
    const office = selOffice.value?.office.code;
    return snap.value.warnings
      .filter((x) => x.office.code === office)
      .map((data) => ({ seq, type: "warning", data }));
  });
  /** いま読んでいるものが、開いている詳しい内容か (「読み上げを聞く」が「止める」になる) */
  const readingShown = computed(() => {
    const { reading, readingOf } = alerter;
    const s = sel();
    const r = reading && readingOf ? targetOf(readingOf) : null;
    return r !== null && r.kind === s?.kind && r.id === s.id;
  });
  /** 詳しい内容の「止める」が見えている (浮かせた「読み上げ中断」を出さない) */
  const stopInView = signal(false);
  const backHref = computed(() => viewHref(params.value, { ...UNSELECT }));

  // ---- 地図 (地震は選んだときだけ。docs/map.md の「何も選んでいないとき」) ----
  const mapQuake = computed(() => selQuake.value ?? undefined);
  const mapLongPeriod = computed(() =>
    selQuake.value ? selLongPeriod.value : null,
  );
  const mapTsunamis = computed(() =>
    selTsunami.value ? [selTsunami.value] : activeTsunamis.value,
  );
  const mapTyphoons = computed(() =>
    typhoonsOnMap(snap.value.weatherInfos, live.now),
  );
  /** 緊急地震速報は、出ている間はほかのものを選んでいても出す */
  const mapEews = computed(() => {
    const e = selEew.value;
    return e && !liveEews.value.some((x) => x.eventId === e.eventId)
      ? [e, ...liveEews.value]
      : liveEews.value;
  });
  // ---- スマホの形: 地図と一覧の切り替え (選んだもので開いたときは一覧) ----
  const tab = signal<"map" | "list">(v.peek().selected ? "list" : "map");

  /** 検索の欄で選んだ場所 */
  const found = signal<{ place: Place; n: number } | null>(null);
  function pickPlace(place: Place): void {
    found.value = { place, n: (found.peek()?.n ?? 0) + 1 };
    if (phone.peek()) tab.value = "map";
  }
  // 欄を空にしたら、選んだ場所の印も消す
  effect(() => {
    if (clientQuery.value.trim() === "") found.value = null;
  });

  // ---- カレンダー ----
  const today = computed(() => dayKey(new Date(live.now).toISOString()));
  const picked = signal<string | null>(null);
  const pinned = computed(() => {
    const q = selQuake.value;
    const t = selTsunami.value;
    const e = selEew.value;
    const vo = selVolcano.value;
    const o = selOffice.value;
    const w = selWeather.value;
    const i = selInfo.value;
    const f = selForeign.value;
    return q
      ? dayKey(quakeTime(q))
      : t
        ? dayKey(t.issuedAt)
        : e
          ? dayKey(e.issuedAt)
          : vo
            ? dayKey(vo.eventTime ?? vo.reportedAt)
            : o
              ? dayKey(o.reportedAt)
              : w
                ? dayKey(w.reportedAt)
                : i
                  ? dayKey(i.reportedAt)
                  : f
                    ? dayKey(f.originTime)
                    : picked.value;
  });

  // ---- 出典と注意 (窓は dialogs の組) ----
  const aboutHref = computed(() => aboutHrefOf(router.url.value));

  /** 緊急地震速報 (取消を除く) が出ている間は、小さな強震モニタを隠していても出す */
  const kmoniMiniForced = computed(() => pinnedEews.value.length > 0);

  // ---- 題 ----
  const title = computed(() => {
    const q = selQuake.value;
    const t = selTsunami.value;
    const e = selEew.value;
    const vo = selVolcano.value;
    const o = selOffice.value;
    const w = selWeather.value;
    const i = selInfo.value;
    const f = selForeign.value;
    const ol = selOutlooks.value[0];
    return q
      ? `${quakeName(q)} ${jst(quakeTime(q))} - sonae`
      : t
        ? `津波 ${jst(t.issuedAt)} - sonae`
        : e
          ? `緊急地震速報 ${jst(e.issuedAt)} - sonae`
          : vo
            ? `${vo.title} ${jst(vo.reportedAt)} - sonae`
            : o
              ? `${o.office.name}の警報・注意報 - sonae`
              : w
                ? `${weatherTitle(w)} ${jst(w.reportedAt)} - sonae`
                : i
                  ? `${i.title} ${jst(i.reportedAt)} - sonae`
                  : f
                    ? `${f.place} ${jst(f.originTime)} - sonae`
                    : ol
                      ? `${ol.office.name}の警報級の可能性 - sonae`
                      : "sonae";
  });
  /** 先出し (page/peek.ts) を出しているか。箱の中身と一覧を入れ替えた後に替える */
  const peeking = signal(false);
  /** 選び直した一覧へ戻る (詳しい内容を見ているときだけ) */
  const goBack = () => router.goto(backHref.peek(), { reset: false });

  /** チップを押した (null は「すべて」) */
  function pickKind(k: Kind | null): void {
    sync.setOnly(pickOnly(only.peek(), k));
    // 詳しい内容を見ているときは、絞った一覧へ戻る
    if (v.peek().selected || peeking.peek()) void goBack();
  }

  /** 行のリンク */
  const hrefOf = (kind: Kind, id: string) => selectHref(params.value, kind, id);

  return {
    live,
    alerter,
    router,
    params,
    v,
    target,
    snap,
    phone,
    pickKind,
    liveEews,
    pinnedEews,
    stationMiss,
    selEew,
    selVolcano,
    selForeign,
    selOffice,
    selWeather,
    selEvents,
    readingShown,
    stopInView,
    evacPortal,
    mapQuake,
    mapLongPeriod,
    mapTsunamis,
    mapTyphoons,
    mapEews,
    tab,
    found,
    pickPlace,
    today,
    picked,
    pinned,
    aboutHref,
    kmoniMiniForced,
    title,
    peeking,
    goBack,
    hrefOf,
  };
}

export type Page = ReturnType<typeof createPage>;
