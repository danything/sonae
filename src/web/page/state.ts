/**
 * 画面 1 枚ぶんの状態 (+page.svelte の <script> の `$state`・`$derived` を写したもの)。絞り込み・数・選んだもの・地図に渡すもの・
 * 一覧の先頭に貼るもの・題。部品 (header・list・phone など) はみなこれ 1 つを受ける
 */
import { activeEews } from "#lib/eew.ts";
import { evacPortalFor } from "#lib/evac.ts";
import {
  jst,
  jstDate,
  placeName,
  quakeName,
  receiveGapText,
  sourceInTrouble,
  weatherTitle,
} from "#lib/format.ts";
import { typhoonsOnMap } from "#lib/map/typhoon.ts";
import {
  collapseNotes,
  isPinnedAdvisory,
  isTsunamiActive,
  isTsunamiWarning,
  outlookFor,
  type Quake,
  VOLCANO_RESIDENTIAL,
  volcanoTop,
  type WeatherInfo,
  warningsByOffice,
  isFarNote,
} from "#lib/model.ts";
import { PHONE_FORM } from "#lib/phone-form.ts";
import type { Place } from "#lib/places.ts";
import { readPref, removePref, writePref } from "#lib/prefs.ts";
import { relayInTrouble } from "#lib/relay-view.ts";
import {
  dayKey,
  type Kind,
  KINDS,
  matches,
  OFFICE_PREFIX,
  pickOnly,
  pinFirst,
  readOnly,
  readView,
  selectHref,
  UNSELECT,
  viewHref,
} from "#lib/view.ts";

import type { App } from "../app.ts";
import {
  computed,
  effect,
  type ReadSignal,
  type Signal,
  signal,
} from "../signal.ts";
import type { Alerter } from "../state/alerter.ts";
import { createKmoniFeed } from "../state/kmoni-feed.ts";
import type { Live } from "../state/live.ts";
import { kmoniMiniShown } from "#lib/kmoni.ts";

const WEEK = 7 * 24 * 60 * 60_000;
const DAY = 24 * 60 * 60_000;

export const quakeTime = (q: Quake) => q.originTime ?? q.updatedAt;

/** `matchMedia` を追う signal (無い所では `fallback`) */
export function media(query: string, fallback = false): ReadSignal<boolean> {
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

  // ---- 一覧 ----
  const query = signal("");
  const quakes = computed(() =>
    snap.value.quakes.filter((q) =>
      matches(query.value, q.hypocenter?.name, ...q.areas.map((a) => a.name)),
    ),
  );
  const tsunamis = computed(() =>
    snap.value.tsunamis.filter((t) =>
      matches(query.value, t.headline, ...t.areas.map((a) => a.name)),
    ),
  );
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
  const eews = computed(() =>
    allEews.value.filter((e) =>
      matches(query.value, e.hypocenter?.name, ...e.warnAreas),
    ),
  );
  const volcanoes = computed(() =>
    snap.value.volcanoes.filter((x) =>
      matches(
        query.value,
        x.title,
        x.headline,
        ...x.volcanoes.map((a) => a.name),
        ...x.cities,
      ),
    ),
  );
  const foreigns = computed(() =>
    snap.value.foreignQuakes.filter((x) =>
      matches(query.value, x.place, ...x.reports.map((r) => r.place)),
    ),
  );
  const infos = computed(() =>
    snap.value.advisories.filter((a) =>
      matches(query.value, a.title, a.headline, a.serialName, a.text),
    ),
  );
  /** 府県予報区ごとの、いま出ている気象警報・注意報 */
  const allOffices = computed(() => warningsByOffice(snap.value.warnings));
  const offices = computed(() =>
    allOffices.value.filter((o) =>
      matches(
        query.value,
        o.office.name,
        ...o.kinds.map((k) => k.name),
        ...o.kinds.flatMap((k) => k.areas.map((a) => a.name)),
      ),
    ),
  );
  /** 気象の報。続けて出る情報は、一連の情報ごとにいちばん新しい報だけ */
  const weathers = computed(() =>
    collapseNotes(snap.value.weatherInfos).filter((x) =>
      matches(
        query.value,
        x.title,
        x.headline,
        x.kindName,
        ...x.areas.map((a) => a.name),
        ...(x.stations ?? []).map((s) => s.name),
      ),
    ),
  );
  /** 「すべて」で隠す、ほかの府県の解説 */
  const farNote = (x: WeatherInfo) => isFarNote(x, alerter.prefs.home);
  const counts = computed<Record<Kind, number>>(() => ({
    quake: quakes.value.length,
    tsunami: tsunamis.value.length,
    eew: eews.value.length,
    volcano: volcanoes.value.length,
    weather: offices.value.length + weathers.value.length,
    info: infos.value.length,
    foreign: foreigns.value.length,
  }));

  // ---- 種類で絞るチップ (全部か 1 つの種類。端末に覚える) ----
  const only = signal<Kind | null>(readOnly(readPref("list.only")));
  // 前の形 (隠す種類の配列) と、前の地図の層のオン・オフは読まずに消す
  removePref("list.hidden");
  removePref("map.layers");
  const shownKind = (k: Kind) => only.value === null || only.value === k;
  const allCount = computed(
    () =>
      KINDS.reduce((n, k) => n + counts.value[k], 0) -
      weathers.value.filter((x) => farNote(x)).length,
  );

  // ---- 一覧の上に出す、いま出ているもの ----
  const activeTsunamis = computed(() =>
    snap.value.tsunamis.filter((t) => isTsunamiActive(t, live.now)),
  );
  const advisories = computed(() =>
    snap.value.advisories.filter(
      (a) =>
        isPinnedAdvisory(a) &&
        !a.cancelled &&
        Date.parse(a.reportedAt) > live.now - WEEK,
    ),
  );
  /** いま出ている緊急地震速報 (取消・最終報の後も 3 分は残る。訓練・試験は除く) */
  const liveEews = computed(() => activeEews(snap.value.eews, live.now));
  /** 火山: 1 日以内の噴火速報と、いま噴火警報 (レベル 4・5 相当) が出ている火山 */
  const volcanoAlerts = computed(() => [
    ...snap.value.volcanoes.filter(
      (x) =>
        x.code === "VFVO56" &&
        !x.cancelled &&
        Date.parse(x.eventTime ?? x.reportedAt) > live.now - DAY,
    ),
    ...snap.value.volcanoLevels.filter(
      (x) => volcanoTop(x) >= VOLCANO_RESIDENTIAL,
    ),
  ]);
  /** 気象: いま特別警報 (レベル 5) が出ている府県予報区 */
  const specialOffices = computed(() =>
    allOffices.value.filter((o) => o.top === 5),
  );
  const pinnedEews = computed(() => liveEews.value.filter((e) => !e.cancelled));
  const pinnedTsunamis = computed(() =>
    activeTsunamis.value.filter(isTsunamiWarning),
  );
  const otherTsunamis = computed(() =>
    shownKind("tsunami")
      ? activeTsunamis.value.filter((t) => !isTsunamiWarning(t))
      : [],
  );
  const shownVolcanoAlerts = computed(() =>
    shownKind("volcano") ? volcanoAlerts.value : [],
  );
  const shownAdvisories = computed(() =>
    shownKind("info") ? advisories.value : [],
  );
  const hasPinned = computed(
    () =>
      pinnedEews.value.length +
        pinnedTsunamis.value.length +
        specialOffices.value.length +
        otherTsunamis.value.length +
        shownVolcanoAlerts.value.length +
        shownAdvisories.value.length >
      0,
  );

  /** 地図が選んだ地震の観測点を置いたときの、位置の引けなかった観測点 */
  const stationMiss = signal<{ id: string; missing: string[] } | null>(null);

  // ---- 選んだもの (SSE で続報が来たら差し替える) ----
  const sel = () => v.value.selected;
  /** 長周期地震動に関する観測情報を地震識別番号で引く */
  const longPeriodOf = (q: Quake | null | undefined) =>
    q?.eventId
      ? snap.value.longPeriods.find(
          (lp) => lp.eventId === q.eventId && lp.status === q.status,
        )
      : undefined;
  const selQuake = computed(() =>
    sel()?.kind === "quake"
      ? (snap.value.quakes.find((q) => q.id === sel()?.id) ?? data.value.quake)
      : null,
  );
  const selLongPeriod = computed(
    () =>
      longPeriodOf(selQuake.value) ??
      (selQuake.value ? data.value.longPeriod : null),
  );
  const selTsunami = computed(() =>
    sel()?.kind === "tsunami"
      ? (snap.value.tsunamis.find((t) => t.id === sel()?.id) ??
        data.value.tsunami)
      : null,
  );
  const selEew = computed(() =>
    sel()?.kind === "eew"
      ? (allEews.value.find((e) => e.eventId === sel()?.id) ?? data.value.eew)
      : null,
  );
  const selVolcano = computed(() =>
    sel()?.kind === "volcano"
      ? (snap.value.volcanoes.find((x) => x.id === sel()?.id) ??
        data.value.volcano)
      : null,
  );
  const selForeign = computed(() =>
    sel()?.kind === "foreign"
      ? (snap.value.foreignQuakes.find((x) => x.id === sel()?.id) ??
        data.value.foreign)
      : null,
  );
  const selInfo = computed(() =>
    sel()?.kind === "info"
      ? (snap.value.advisories.find((a) => a.id === sel()?.id) ??
        data.value.advisory)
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
  /** 住んでいる地域の、今日から先の警報級の可能性 (「高」「中」の日) */
  const homeOutlook = computed(() => {
    const home = alerter.prefs.home;
    if (!home?.office) return null;
    const today = jstDate(live.now);
    const days = outlookFor(snap.value.outlooks, home).filter(
      (d) => d.date >= today,
    );
    return days.length > 0 ? { office: home.office, days } : null;
  });
  /** 選んだ府県予報区が一覧に無いとき、全部解除されたと分かればその府県予報区と解除した報の時刻 */
  const selLifted = computed(() => {
    const s = sel();
    const id = s?.kind === "weather" ? s.id : "";
    if (selOffice.value || !id.startsWith(OFFICE_PREFIX)) return null;
    const code = id.slice(OFFICE_PREFIX.length);
    const lifted = data.value.liftedOffice;
    return (
      live.liftedOffices[code] ??
      (lifted?.office.code === code ? lifted : null)
    );
  });
  const selWeather = computed(() => {
    const s = sel();
    return s?.kind === "weather" && !s.id.startsWith(OFFICE_PREFIX)
      ? (snap.value.weatherInfos.find((x) => x.id === s.id) ??
          data.value.weatherInfo)
      : null;
  });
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
  /** スマホの形の地図のタブで、何も選んでいないときに dock に出すもの */
  const dockPin = computed(() =>
    pinFirst(
      pinnedEews.value,
      pinnedTsunamis.value,
      specialOffices.value.map((o) => o.office),
    ),
  );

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
    if (query.value.trim() === "") found.value = null;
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

  // ---- 状態 (つながっていないものがあるときだけ注意の印) ----
  const trouble = computed(
    () =>
      !live.connected ||
      snap.value.statuses.some(sourceInTrouble) ||
      snap.value.relay.some(relayInTrouble),
  );
  /** 一覧の先頭の、受けられていない情報源の 1 行 */
  const receiveGap = computed(() =>
    receiveGapText(snap.value.statuses, live.now),
  );

  // ---- 出典と注意 ----
  const aboutHref = computed(() => viewHref(params.value, { about: "1" }));
  const closeAbout = () =>
    router.goto(viewHref(params.peek(), { about: null }), {
      reset: false,
      replace: true,
    });

  /** 通知の設定の窓 */
  const pushOpen = signal(false);
  /** 強震モニタの窓 */
  const kmoniOpen = signal(false);
  /** 地図の左下の小さな強震モニタ (隠したかを端末に覚える) */
  const kmoniMiniPref = signal(readPref("kmoni.mini") !== "off");
  function setKmoniMini(on: boolean): void {
    kmoniMiniPref.value = on;
    if (on) removePref("kmoni.mini");
    else writePref("kmoni.mini", "off");
  }
  /** KmoniDialog の `bind:mini` (読むと覚えた値、書くと覚え直す) */
  const kmoniMiniBind: Signal<boolean> = {
    get value() {
      return kmoniMiniPref.value;
    },
    set value(on: boolean) {
      setKmoniMini(on);
    },
    peek: () => kmoniMiniPref.peek(),
  };
  const kmoniMiniForced = computed(() => pinnedEews.value.length > 0);
  const kmoniMini = computed(() =>
    kmoniMiniShown({
      hidden: !kmoniMiniPref.value,
      eew: kmoniMiniForced.value,
      phone: phone.value,
      mapTab: tab.value === "map",
    }),
  );
  /** 強震モニタの画像を読む 1 つの仕組み (窓と小さな枠が同じ 1 枚を出す) */
  const kmoniFeed = createKmoniFeed(
    () => kmoniOpen.value || kmoniMini.value,
    // ほかの窓 (出典と注意・通知の設定) が小さな枠を覆っている間は読まない
    () => !kmoniOpen.value && (v.value.about || pushOpen.value),
  );
  /** 小さな枠を置いた所 (地図の吹き出しと寄せる範囲は、ここを避ける) */
  const kmoniSlot = signal<HTMLElement | undefined>(undefined);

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
  /** 選んだ緊急地震速報が、いま出ているもの */
  const selEewLive = computed(() => {
    const e = selEew.value;
    return e !== null && liveEews.value.some((x) => x.eventId === e.eventId);
  });
  /** スマホの形の地図のタブで、地震でないものを選んでいるときの dock の 1 行 */
  const dockText = computed(() => {
    const e = selEew.value;
    if (e)
      return [
        e.cancelled
          ? "緊急地震速報 (取消)"
          : e.kind === "warning"
            ? "緊急地震速報 (警報) 強い揺れに警戒"
            : "緊急地震速報 (予報)",
        e.cancelled ? "" : placeName(e.hypocenter),
      ]
        .filter(Boolean)
        .join("・");
    const t = title.value;
    return t === "sonae" ? "この情報はありません" : t.replace(/ - sonae$/, "");
  });
  const user = computed(() => data.value.user);

  /** 選び直した一覧へ戻る (詳しい内容を見ているときだけ) */
  const goBack = () => router.goto(backHref.peek(), { reset: false });

  /** チップを押した (null は「すべて」) */
  function pickKind(k: Kind | null): void {
    only.value = pickOnly(only.peek(), k);
    const now = only.peek();
    if (now) writePref("list.only", now);
    else removePref("list.only");
    // 詳しい内容を見ているときは、絞った一覧へ戻る
    if (v.peek().selected) void goBack();
  }

  /** 行のリンク */
  const hrefOf = (kind: Kind, id: string) => selectHref(params.value, kind, id);

  return {
    app,
    live,
    alerter,
    router,
    params,
    v,
    snap,
    phone,
    query,
    quakes,
    tsunamis,
    allEews,
    eews,
    volcanoes,
    foreigns,
    infos,
    allOffices,
    offices,
    weathers,
    farNote,
    counts,
    only,
    shownKind,
    allCount,
    pickKind,
    activeTsunamis,
    liveEews,
    specialOffices,
    pinnedEews,
    pinnedTsunamis,
    otherTsunamis,
    shownVolcanoAlerts,
    shownAdvisories,
    hasPinned,
    stationMiss,
    longPeriodOf,
    selQuake,
    selLongPeriod,
    selTsunami,
    selEew,
    selVolcano,
    selForeign,
    selInfo,
    selOffice,
    selOutlooks,
    evacPortal,
    homeOutlook,
    selLifted,
    selWeather,
    backHref,
    mapQuake,
    mapLongPeriod,
    mapTsunamis,
    mapTyphoons,
    mapEews,
    dockPin,
    tab,
    found,
    pickPlace,
    today,
    picked,
    pinned,
    trouble,
    receiveGap,
    aboutHref,
    closeAbout,
    pushOpen,
    kmoniOpen,
    kmoniMiniPref,
    kmoniMiniBind,
    setKmoniMini,
    kmoniMiniForced,
    kmoniMini,
    kmoniFeed,
    kmoniSlot,
    title,
    selEewLive,
    dockText,
    user,
    goBack,
    hrefOf,
  };
}

export type Page = ReturnType<typeof createPage>;
