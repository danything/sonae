/**
 * 受けたイベントから、通知の中身と「誰に・鳴らすか」を決める (docs/design.md の 2.4)。
 * 開いている画面の音・読み上げ (`src/web/state/alerter.ts`) が使い、Web Push と Webhook はサーバーが同じ判定 (src/Sonae/Notify.cs) で送る
 * (変えるときは両方)。時刻と前に送ったものを引数で受ける、副作用の無い関数だけ。
 */

import {
  eewMaxIntLine,
  jst,
  jstDate,
  kindText,
  magnitudeText,
  placeName,
  quakeName,
} from "#lib/format.ts";
import {
  type Advisory,
  areaLevel,
  type Eew,
  type Intensity,
  intensityLabel,
  intensityRank,
  isExpired,
  isHeavyAsh,
  isNotifiedBosai,
  isUrgentAdvisory,
  type Quake,
  type SonaeEvent,
  type Tsunami,
  type TsunamiGrade,
  tsunamiGradeLabel,
  tsunamiTop,
  type Volcano,
  VOLCANO_RESIDENTIAL,
  volcanoTop,
  WARNING_PHENOMENON,
  type WarningArea,
  type WarningLevel,
  warningLevelLabel,
  WEATHER_INFO_LABEL,
  type WeatherInfo,
  type WeatherWarning,
} from "#lib/model.ts";
import {
  type Home,
  type PushPayload,
  type PushPrefs,
  quakeMinOf,
  registeredPlaces,
  type Scope,
  type ScopeKind,
} from "#lib/push.ts";
import { OFFICE_PREFIX, selectHref } from "#lib/view.ts";

/** 押したときに開く所 (`url`) を組む元の空の条件 (1 つの画面で、その件を選んだ URL。docs/ui.md) */
const NONE = new URLSearchParams();

/** 1 つのイベントから作る通知。送り先ごとに `matches` で絞り、`decideDaily` で鳴らすかを決める */
export interface Notice {
  /** 事象の id。同じ事象の続報は、この tag で前の通知を置き換える */
  tag: string;
  /** 重さ。前に送ったときより大きくなったら鳴らし直す */
  level: number;
  title: string;
  body: string;
  url: string;
  urgency: "high" | "normal";
  /** 配信サービスが預かる秒数 (届くのが遅れたら意味が無いものは短く) */
  ttl: number;
  sticky: boolean;
  /** 取消・解除。前に知らせた購読にだけ、通知を置き換えに行く */
  closing: boolean;
  /** 事象の時刻 (ミリ秒)。古すぎるもの (起動したときの埋め直しなど) は送らない */
  at: number;
  /**
   * 続報を送り直すかを見る値。無ければ見出しと本文。緊急地震速報は 1 分ほどの間に報が何十も出て、
   * 報ごとに M や震源が少しずつ変わるので、警報は警報の地域が増えたときだけ、予報は決まった値で送り直さない。
   * 津波の「住んでいる地域と現在地」は、見出しと本文にそこの区分の重さを足す (`noticeFor`)
   */
  changeKey?: string;
  /**
   * 住んでいる地域でなく、府県予報区ごとに知らせる気象の通知 (どこかの特別警報はいつも、「全国」なら
   * 危険警報から。`warningFor`)。その段が府県予報区から無くなったことを伝える通知 (`wideEndFor`) も
   */
  special?: boolean;
  /**
   * 気象警報・注意報の通知で、住んでいる地域に当たる市町村等 (電文の名前と、出ている種類)。
   * 読み上げはこれを読む (住んでいる地域の名前は端末ごとに違うので、電文の名前で読む)
   */
  area?: WarningArea;
  /** 現在地の市町村等の気象の通知 (`hereNoticeFor`。開いている画面だけが作る)。読み上げで現在地と言う */
  here?: boolean;
  /** 気象の通知で、住んでいる地域のほかに登録した地域のもの (`placeKey`)。控えと注意報の数え方を分ける */
  place?: string;
  /** 幾つかの地域をまとめた通知 (`mergeNotices`) で、読み上げる地域ごとの通知 */
  parts?: Notice[];
  event: SonaeEvent;
}

/**
 * 送るのをやめる古さ。緊急地震速報は数分で意味が無くなる。地震は 1 時間、津波・お知らせ・火山・気象の警報は 6 時間。
 * 気象の報 (記録的短時間大雨情報・竜巻注意情報・気象防災速報) は 1 時間 (竜巻注意情報の有効期限は約 1 時間)
 */
const FRESH_MS = {
  eew: 3 * 60_000,
  quake: 60 * 60_000,
  tsunami: 6 * 60 * 60_000,
  advisory: 6 * 60 * 60_000,
  volcano: 6 * 60 * 60_000,
  warning: 6 * 60 * 60_000,
  weather: 60 * 60_000,
} as const;

const TTL = {
  eew: 120,
  quake: 60 * 60,
  tsunami: 6 * 60 * 60,
  advisory: 6 * 60 * 60,
  volcano: 6 * 60 * 60,
  warning: 6 * 60 * 60,
  weather: 60 * 60,
} as const;

const BODY_MAX = 300;
const clip = (s: string) =>
  s.length > BODY_MAX ? `${s.slice(0, BODY_MAX - 1)}…` : s;

const GRADE_RANK: Record<TsunamiGrade, number> = {
  none: 0,
  forecast: 1,
  watch: 2,
  warning: 3,
  major: 4,
};
/*
 * 範囲 (全国 / 住んでいる地域と現在地 / 知らせない) ごとに、何の段から知らせるか。人には選ばせない
 * 既定値 (持ち主の決定、2026-11-16。理由は docs/design.md の 2.4 の表)。
 * 「全国」は「住んでいる地域と現在地」で知らせるものに、どこのものでも知らせる段を足したもの
 */
/**
 * 地震の「全国」で、選んだ震度 (`quakeMinOf`) に加えて、住んでいる地域と現在地でこの震度から知らせる
 * (前の既定の、住んでいる地域で震度 3。全国を選んで自分の所の揺れが減らないように)
 */
const QUAKE_LOCAL_FLOOR: Intensity = "3";
/** 気象の「全国」: どこに出ても府県予報区ごとに知らせる段 (危険警報、レベル 4)。ほかの範囲は特別警報 (5) だけ */
const WEATHER_WIDE_EVERYWHERE = 4;

/** 登録した地域と、開いている画面の現在地 (どちらも無いことがある) */
const placesOf = (prefs: PushPrefs, here: Home | null): Home[] =>
  here ? [...registeredPlaces(prefs), here] : registeredPlaces(prefs);

/** 控えの tag に使う地域の印。お出かけ先は市町村のコードを残さない (期限が来たら消すため) */
const placeKey = (p: Home): string => (p.away ? "away" : p.code);

/**
 * 地域を 2 つ以上登録しているとき、どの地域のことかを本文の先頭に足す (緊急地震速報・地震・津波・火山は
 * 事象ごとに通知が 1 つなので)。どれにも当たらなければ、そのまま
 */
function withHits(n: Notice, prefs: PushPrefs): Notice {
  const places = registeredPlaces(prefs);
  if (places.length < 2 || n.closing) return n;
  const e = n.event;
  const each = (text: (p: Home) => string | undefined): string[] =>
    places.flatMap((p) => {
      const t = text(p);
      return t === undefined ? [] : [t ? `${p.name}: ${t}` : p.name];
    });
  let hits: string[] = [];
  if (e.type === "eew") {
    const listed = [...e.data.warnAreas, ...(e.data.areas ?? [])];
    hits = each((p) =>
      p.quake && listed.includes(p.quake.name) ? "" : undefined,
    );
  } else if (e.type === "quake") {
    hits = each((p) => {
      const ints = e.data.areas
        .filter((a) => p.quake && sameArea(a, p.quake))
        .map((a) => a.int)
        .toSorted((a, b) => intensityRank(b) - intensityRank(a));
      return ints[0] && `震度${intensityLabel(ints[0])}`;
    });
  } else if (e.type === "tsunami") {
    hits = each((p) => {
      const top = e.data.areas
        .filter((a) => p.tsunami?.some((x) => sameArea(a, x)))
        .map((a) => a.grade)
        .toSorted((a, b) => GRADE_RANK[b] - GRADE_RANK[a])[0];
      return top && GRADE_RANK[top] >= GRADE_RANK.watch
        ? tsunamiGradeLabel(top)
        : undefined;
    });
  } else if (e.type === "volcano") {
    hits = each((p) =>
      volcanoNearby(e.data, [p]) || heavyAshNearby(e.data, [p])
        ? ""
        : undefined,
    );
  }
  if (hits.length === 0) return n;
  const line = hits.join("、");
  return {
    ...n,
    body: clip(`${line}\n${n.body}`),
    ...(n.changeKey === undefined
      ? {}
      : { changeKey: `${n.changeKey}\n${line}` }),
  };
}

/** 電文の地域 (コードが無ければ名前) と同じか */
const sameArea = (
  a: { code?: string; name: string },
  x: { code: string; name: string },
): boolean => (a.code ? a.code === x.code : a.name === x.name);

/**
 * 住んでいる地域と現在地の沿岸の予報区に出ている、いちばん高い区分の重さ。前の形で覚えた住んでいる地域
 * (津波予報区を持たない) は、分からないのでどの予報区でも当たるとみなす (知らせない側に倒さない)
 */
function nearbyTsunamiRank(t: Tsunami, places: Home[]): number {
  let top = 0;
  for (const a of t.areas) {
    const hit = places.some(
      (p) => p.tsunami === undefined || p.tsunami.some((x) => sameArea(a, x)),
    );
    if (hit) top = Math.max(top, GRADE_RANK[a.grade]);
  }
  return top;
}

/**
 * 緊急地震速報の「住んでいる地域と現在地」(docs/design.md の 2.4)。住んでいる地域か現在地の
 * 地震情報／細分区域が、警報の地域か電文に並ぶ地域 (予報で震度 4 以上が予想される地域を含む) にあるとき。
 * 予報で地域が 1 つも無いとき (気象庁は最大予測震度 3 以下なら地域を出さない。地域を流さない
 * 情報源もある) は、どこが揺れるかを自分で見積もらず、全国と同じく知らせる (安全側)
 */
function eewNearby(e: Eew, places: Home[]): boolean {
  const listed = [...e.warnAreas, ...(e.areas ?? [])];
  if (e.kind === "forecast" && listed.length === 0) return true;
  return places.some((p) => p.quake !== null && listed.includes(p.quake.name));
}

/** 噴火速報・噴火警報の対象の市町村等に、住んでいる地域か現在地が入るか */
const volcanoNearby = (v: Volcano, places: Home[]): boolean =>
  (v.cityCodes ?? []).some((c) => places.some((p) => p.code === c));

/** 降灰予報 (速報・詳細) の「多量の降灰」の市町村等に、住んでいる地域か現在地が入るか */
const heavyAshNearby = (v: Volcano, places: Home[]): boolean =>
  (v.ash ?? [])
    .filter(isHeavyAsh)
    .some((a) => a.cityCodes.some((c) => places.some((p) => p.code === c)));

/** 知らせる降灰予報か (速報・詳細で、どこかに「多量の降灰」がある) */
const isHeavyAshForecast = (v: Volcano) =>
  (v.code === "VFVO54" || v.code === "VFVO55") &&
  (v.ash ?? []).some(isHeavyAsh);

function eewNotice(e: Eew, event: SonaeEvent): Notice {
  const place = e.hypocenter?.name;
  const base = {
    tag: `eew:${e.eventId}`,
    url: selectHref(NONE, "eew", e.eventId),
    urgency: "high" as const,
    ttl: TTL.eew,
    at: Date.parse(e.issuedAt),
    event,
  };
  if (e.cancelled) {
    return {
      ...base,
      level: 0,
      title: "緊急地震速報 (取消)",
      body: "先ほどの緊急地震速報は取り消されました。",
      sticky: false,
      closing: true,
    };
  }
  // 最大予測震度は気象庁の値をそのまま書く (docs/design.md の 2.4 と 5 章)。地域ごとの予測震度は長いので画面で見てもらう。
  // 値が変わっても鳴らし直さない (changeKey に入れない)
  const max = eewMaxIntLine(e);
  // 警報は「強い揺れに警戒」と地域名で伝える
  if (e.kind === "warning") {
    const areas = e.warnAreas.length > 0 ? `\n${e.warnAreas.join("・")}` : "";
    return {
      ...base,
      level: 2,
      title: "緊急地震速報 (警報) 強い揺れに警戒",
      changeKey: `warning:${[...e.warnAreas].sort().join(",")}`,
      body: clip(
        `${place ? `${place}で地震。` : ""}強い揺れに警戒してください。${max ? `${max}。` : ""}${areas}`,
      ),
      sticky: true,
      closing: false,
    };
  }
  const m = e.magnitude === undefined ? "" : ` ${magnitudeText(e)}`;
  return {
    ...base,
    level: 1,
    title: "緊急地震速報 (予報)",
    changeKey: "forecast",
    body: `${place ?? placeName(undefined)}${m}${e.assumed ? " (仮定震源)" : ""}${max ? `・${max}` : ""}`,
    sticky: false,
    closing: false,
  };
}

function quakeNotice(q: Quake, event: SonaeEvent): Notice {
  const latest = q.reports.at(-1);
  const at = Date.parse(
    q.originTime ?? latest?.targetTime ?? latest?.reportedAt ?? q.updatedAt,
  );
  const base = {
    tag: `quake:${q.id}`,
    url: selectHref(NONE, "quake", q.id),
    urgency: "normal" as const,
    ttl: TTL.quake,
    at,
    sticky: false,
    event,
  };
  if (q.cancelled) {
    return {
      ...base,
      level: 0,
      title: "地震情報 (取消)",
      body: "先ほどの地震情報は取り消されました。",
      closing: true,
    };
  }
  const max = q.maxInt ? `最大震度${intensityLabel(q.maxInt)} ` : "";
  const place = quakeName(q);
  const when = q.originTime ? `${jst(q.originTime)} 頃 ` : "";
  const mag = magnitudeText(q);
  return {
    ...base,
    level: q.maxInt ? intensityRank(q.maxInt) + 1 : 0,
    title: `${max}${place}`,
    body: clip(`${when}${mag === "—" ? "" : mag}`.trim() || "震度速報"),
    closing: false,
  };
}

function tsunamiNotice(t: Tsunami, event: SonaeEvent): Notice {
  const top = tsunamiTop(t);
  const base = {
    tag: `tsunami:${t.id}`,
    url: selectHref(NONE, "tsunami", t.id),
    urgency: "high" as const,
    ttl: TTL.tsunami,
    at: Date.parse(t.issuedAt),
    event,
  };
  if (t.ended || t.cancelled || top === "none") {
    return {
      ...base,
      level: 0,
      title: t.cancelled ? "津波の情報 (取消)" : "津波の警報・注意報の解除",
      body: t.cancelled
        ? "先ほどの津波の情報は取り消されました。"
        : "津波の警報・注意報はすべて解除されました。",
      sticky: false,
      closing: true,
    };
  }
  const names = t.areas.filter((a) => a.grade === top).map((a) => a.name);
  const shown = names.slice(0, 6).join("・");
  const more = names.length > 6 ? ` ほか ${names.length - 6} 区域` : "";
  return {
    ...base,
    level: GRADE_RANK[top],
    title: tsunamiGradeLabel(top),
    body: clip(`${shown}${more}`),
    sticky: top === "major" || top === "warning",
    closing: false,
  };
}

function advisoryNotice(a: Advisory, event: SonaeEvent): Notice {
  return {
    tag: `advisory:${a.id}`,
    // 報が新しくなるたびに鳴らす (調査中 → 巨大地震注意 など)
    level: Date.parse(a.reportedAt) || 0,
    title: a.cancelled
      ? `${a.title} (取消)`
      : a.serialName
        ? `${a.title} (${a.serialName})`
        : a.title,
    // Wolfx の予備 (見出しが無い) は、本文の最初の段落を電文の文のまま使う
    body: clip(
      a.cancelled
        ? "先ほどの情報は取り消されました。"
        : a.headline || (a.text.trim().split(/\n\s*\n/)[0] ?? "").trim(),
    ),
    url: selectHref(NONE, "info", a.id),
    urgency: "normal",
    ttl: TTL.advisory,
    sticky: false,
    closing: a.cancelled,
    at: Date.parse(a.reportedAt),
    event,
  };
}

/**
 * 火山。噴火速報は報ごとに、噴火警報・予報は火山ごとに tag を分ける (段が上がったら鳴らし直す)。
 * 噴火速報は段が無いので、いちばん重い 9 として扱う
 */
function volcanoNotice(v: Volcano, event: SonaeEvent): Notice {
  const flash = v.code === "VFVO56";
  const names = v.volcanoes.map((a) => a.name).join("・");
  const top = volcanoTop(v);
  const ended = v.warning?.code === "04";
  return {
    tag: flash
      ? `volcano:flash:${v.eventId}`
      : `volcano:${v.volcanoes.map((a) => a.code).join(",") || v.eventId}`,
    level: v.cancelled ? 0 : flash ? 9 : top,
    title: v.cancelled
      ? `${v.title} (取消)`
      : flash
        ? `噴火速報 ${names}`
        : v.title,
    body: clip(
      v.cancelled
        ? "先ほどの火山の情報は取り消されました。"
        : v.headline
            .replace(/[＜＞]/g, " ")
            .replace(/\s+/g, " ")
            .trim(),
    ),
    url: selectHref(NONE, "volcano", v.id),
    urgency: flash || top >= VOLCANO_RESIDENTIAL ? "high" : "normal",
    ttl: TTL.volcano,
    sticky: !v.cancelled && (flash || top >= VOLCANO_RESIDENTIAL),
    closing: v.cancelled || ended,
    at: Date.parse(v.eventTime ?? v.reportedAt),
    event,
  };
}

/**
 * 降灰予報 (速報・詳細) の「多量の降灰」。噴火ごとに tag を分け (同じ噴火の速報と詳細は同じ tag で、
 * 詳細は鳴らさずに置き換える)、見出しと文は電文のまま出す
 */
function ashNotice(v: Volcano, event: SonaeEvent): Notice {
  return {
    tag: `volcano:ash:${v.volcanoes.map((a) => a.code).join(",") || v.eventId}:${v.eventTime ?? v.reportedAt}`,
    level: v.cancelled ? 0 : 1,
    title: v.cancelled ? `${v.title} (取消)` : v.title,
    body: clip(
      v.cancelled
        ? "先ほどの火山の情報は取り消されました。"
        : v.headline.replace(/\s+/g, " ").trim(),
    ),
    url: selectHref(NONE, "volcano", v.id),
    urgency: "normal",
    ttl: TTL.volcano,
    sticky: false,
    closing: v.cancelled,
    at: Date.parse(v.reportedAt),
    event,
  };
}

/**
 * 気象の通知の元。住んでいる地域で中身が変わるので、ここでは時刻と送り方だけを決め、
 * 中身は購読ごとに `noticeFor` で作る
 */
function weatherBase(event: SonaeEvent, at: number, ttl: number): Notice {
  return {
    tag: "",
    level: 0,
    title: "",
    body: "",
    url: "/",
    urgency: "normal",
    ttl,
    sticky: false,
    closing: false,
    at,
    event,
  };
}

/**
 * どこに出ても府県予報区ごとに知らせる段。どこかの特別警報はいつも知らせる (選ばせない。持ち主の決定、2026-11-16)。
 * 「全国」を選んでいれば危険警報 (レベル 4) から (2026-11-16。docs/design.md の 2.4 の表)
 */
const wideLevelOf = (prefs: PushPrefs): number =>
  prefs.weather === "everywhere" ? WEATHER_WIDE_EVERYWHERE : 5;

/** 府県予報区ごとに知らせる通知の tag (府県予報区と種別ごとに 1 つ) */
const wideTag = (w: WeatherWarning) =>
  `warning:special:${w.office.code}:${w.code}`;

/**
 * 府県予報区ごとに知らせる段 (`wideLevelOf`) が、その府県予報区のどの市町村等からも無くなったことを伝える
 * 通知 (閉じる通知。前にその tag で知らせた送り先にだけ届く)。解除・警報以下への切り替え・訂正の
 * どれでも、電文はその府県予報区のいまの状態をまるごと持つので、段の出ている市町村等が無いことで分かる。
 * 控えの重さを戻し (`keptLevel`)、30 日の間に同じ府県予報区・同じ種別でまた出たときに鳴らすため。
 * 中身は電文によらず決まった文にする (終わった後の続報ごとに送り直さないため)。まだ出ていれば null
 */
function wideEndFor(
  n: Notice,
  w: WeatherWarning,
  prefs: PushPrefs,
): Notice | null {
  const wide = wideLevelOf(prefs);
  if (w.areas.some((a) => areaLevel(a) >= wide)) return null;
  const what = wide >= 5 ? "特別警報" : "危険警報・特別警報";
  const below = wide >= 5 ? "危険警報" : "警報";
  return {
    ...n,
    tag: wideTag(w),
    level: 0,
    title: `${w.office.name}の${WARNING_PHENOMENON[w.code]}の${what}は終わりました`,
    body: `どの市町村も${below}以下になりました。`,
    url: selectHref(NONE, "weather", `${OFFICE_PREFIX}${w.office.code}`),
    urgency: "normal",
    sticky: false,
    closing: true,
    special: true,
  };
}

/** 気象警報・注意報の通知。住んでいる地域の段か、どこかの特別警報か */
function warningFor(
  n: Notice,
  w: WeatherWarning,
  prefs: PushPrefs,
): Notice | null {
  const url = selectHref(NONE, "weather", `${OFFICE_PREFIX}${w.office.code}`);
  const home = prefs.home;
  const mine = home ? w.areas.find((a) => a.code === home.code) : undefined;
  const released = home
    ? w.released.find((a) => a.code === home.code)
    : undefined;
  const phenomenon = WARNING_PHENOMENON[w.code];
  let homeNotice: Notice | null = null;
  if (home && (mine || released)) {
    const level = mine ? areaLevel(mine) : 0;
    const kinds = (mine?.kinds ?? [])
      .toSorted((a, b) => b.level - a.level)
      .map((k) => kindText(k.name));
    homeNotice = {
      ...n,
      tag: `warning:${home.code}:${w.code}`,
      level,
      title:
        level > 0
          ? `${home.name}に${kinds[0] ?? warningLevelLabel(level)}`
          : `${home.name}の${phenomenon}の警報・注意報の解除`,
      body: clip(
        level > 0
          ? [kinds.join("・"), w.headline].filter(Boolean).join("\n")
          : (
              released?.kinds.map((k) => `${kindText(k.name)}は解除`) ?? []
            ).join("・"),
      ),
      url,
      urgency: level >= 4 ? "high" : "normal",
      sticky: level >= 4,
      closing: level === 0,
      ...(mine ? { area: mine } : {}),
    };
  }
  const wide = wideLevelOf(prefs);
  const special = w.areas.filter((a) => areaLevel(a) >= wide);
  const homeLevel = homeNotice?.level ?? 0;
  // 同じ府県予報区のほかの市町村等にその段が出ているときは、そちらを先に言う
  // (住んでいる地域がその段以上なら、上の住んでいる地域の通知が言う)
  if (special.length === 0) return homeNotice;
  const top = Math.max(...special.map(areaLevel));
  if (homeLevel >= top) return homeNotice;
  const names = [
    ...new Set(
      special.flatMap((a) =>
        a.kinds.filter((k) => k.level >= wide).map((k) => kindText(k.name)),
      ),
    ),
  ];
  const cities = special.map((a) => a.name);
  const where = `${cities.slice(0, 8).join("・")}${cities.length > 8 ? ` ほか ${cities.length - 8} 市町村` : ""}`;
  const sp: Notice = {
    ...n,
    tag: wideTag(w),
    level: top,
    title: `${w.office.name}に${names.join("・")}`,
    body: clip(where),
    url,
    urgency: "high",
    sticky: true,
    closing: false,
    special: true,
  };
  if (!homeNotice) return sp;
  // 住んでいる地域がこの府県予報区にあるときは、住んでいる地域の tag のまま特別警報を言い、
  // 住んでいる地域の状態も添える (住んでいる地域の続報・解除を落とさない。特別警報が終われば
  // 住んでいる地域だけの中身に戻り、同じ tag で置き換わる)
  return {
    ...sp,
    ...(homeNotice.area ? { area: homeNotice.area } : {}),
    tag: homeNotice.tag,
    body: clip(
      `${where}\n${home?.name}: ${homeLevel > 0 ? (mine?.kinds.map((k) => kindText(k.name)).join("・") ?? "") : `${phenomenon}の警報・注意報は解除`}`,
    ),
  };
}

/**
 * 記録的短時間大雨情報・竜巻注意情報・府県気象防災速報 (線状降水帯・短時間大雪)。住んでいる地域 (市町村等・
 * 一次細分区域・府県予報区) が対象のときだけ。気象防災速報は見出しに種類 (情報タグ) を添える
 */
function weatherInfoFor(
  n: Notice,
  i: WeatherInfo,
  prefs: PushPrefs,
): Notice | null {
  const home = prefs.home;
  if (!home) return null;
  const keys = [home.code, home.ichiji, home.office].filter(Boolean);
  if (!i.areas.some((a) => keys.includes(a.code))) return null;
  const label = weatherInfoLabel(i);
  return {
    ...n,
    tag: `weather:${i.series}`,
    level: i.cancelled ? 0 : 3,
    title: i.cancelled ? `${label} (取消)` : `${label} ${home.name}`,
    body: clip(
      i.cancelled
        ? "先ほどの情報は取り消されました。"
        : i.headline.replace(/\s+/g, " ").trim(),
    ),
    url: selectHref(NONE, "weather", i.id),
    urgency: "high",
    closing: i.cancelled,
  };
}

/**
 * 購読の条件に合わせて通知の中身を決める。気象は住んでいる地域で中身が変わるので、ここで作る。
 * 津波は「住んでいる地域と現在地」のとき、重さを住んでいる地域と現在地 (`here`。開いている画面だけ) の
 * 予報区の区分にする (そこの区分が上がったら鳴らし直す)。どこかに大津波警報が出ていれば、その重さ
 * (大津波警報は気象の特別警報と同じく、どこに出ても知らせる。docs/design.md の 2.4)。
 * ほかの種類はそのまま返す。この購読に関係しない気象の通知は null
 */
export function noticeFor(
  n: Notice,
  prefs: PushPrefs,
  here: Home | null = null,
): Notice | null {
  const e = n.event;
  if (e.type === "warning") return warningFor(n, e.data, prefs);
  if (e.type === "weather") return weatherInfoFor(n, e.data, prefs);
  n = withHits(n, prefs);
  if (e.type === "tsunami" && prefs.tsunami === "nearby" && !n.closing) {
    const near = nearbyTsunamiRank(e.data, placesOf(prefs, here));
    const level =
      n.level === GRADE_RANK.major ? n.level : Math.min(near, n.level);
    // 見出しと本文は全国と同じなので、重さも中身の値に入れる。そうしないと、住んでいる地域か現在地の
    // 区分だけが上がった (見出しと本文は変わらない) ときに、同じ中身として鳴らし直さない
    return { ...n, level, changeKey: `${contentOf(n)}\nnearby:${level}` };
  }
  return n;
}

/**
 * 登録した地域ごとの気象の通知。控えと注意報の数え方は地域ごとで、出すときに `mergeNotices` で 1 つにする。
 * どの地域も入らないときは、どこかの特別警報など (住んでいる地域が無いときと同じ)
 */
function weatherNotices(n: Notice, prefs: PushPrefs): Notice[] {
  const { places: _, ...one } = prefs;
  const own = registeredPlaces(prefs).flatMap((home, i) => {
    const m = noticeFor(n, { ...one, home });
    if (!m || m.tag.startsWith("warning:special:")) return [];
    if (i === 0 && prefs.home) return [m];
    const key = placeKey(home);
    const tag = m.tag.startsWith("warning:")
      ? `warning:${key}:${m.tag.slice(m.tag.lastIndexOf(":") + 1)}`
      : `${m.tag}:${key}`;
    return [{ ...m, tag, place: key }];
  });
  if (own.length > 0) return own;
  const m = noticeFor(n, { ...one, home: null });
  return m ? [m] : [];
}

/** 地域ごとの通知 1 つと、それを送るか。`prev` は前に知らせた控え */
export interface Judged<P extends { send: boolean }> {
  notice: Notice;
  prev: Sent | undefined;
  plan: P;
}

/**
 * 1 つの電文から作った地域ごとの気象の通知を、出す 1 つにまとめる。`judged` は `noticesFor` の順。
 * 1 つも送らないなら null。`members` は出した通知に中身が入る (控えを付ける) 地域ごとの通知で、
 * 前に知らせた地域の続報と、注意報を今日はもう数えた地域のいまの状態も入る。
 * 出す通知の tag は、登録した地域の並びで決まる (地域が増減しても、前の通知を置き換えられるように)
 */
export function mergeNotices<P extends { send: boolean; renotify?: boolean }>(
  judged: Judged<P>[],
  prefs: PushPrefs,
): { notice: Notice; renotify: boolean; members: Judged<P>[] } | null {
  if (!judged.some((j) => j.plan.send)) return null;
  const members = judged.filter(
    (j) => j.plan.send || j.prev !== undefined || matches(j.notice, prefs),
  );
  const renotify = members.some((j) => j.plan.send && j.plan.renotify === true);
  const [first] = members;
  if (!first) return null;
  const tag = mergedTag(first.notice, prefs);
  if (members.length === 1)
    return { notice: { ...first.notice, tag }, renotify, members };
  const ns = members.map((j) => j.notice);
  const parts = members
    .filter((j) => j.plan.send && j.plan.renotify === true)
    .map((j) => j.notice);
  return {
    notice: { ...mergedContent(ns, prefs), tag, parts },
    renotify,
    members,
  };
}

/** まとめた通知の tag。府県予報区 (気象の報は続きの報) ごとに 1 つ */
function mergedTag(n: Notice, prefs: PushPrefs): string {
  const e = n.event;
  if (e.type === "weather") return `weather:${e.data.series}`;
  if (e.type !== "warning" || n.tag.startsWith("warning:special:"))
    return n.tag;
  const w = e.data;
  const i = registeredPlaces(prefs).findIndex(
    (p) => p.office === w.office.code || inWarning(w, p),
  );
  const p = registeredPlaces(prefs)[i];
  return p ? `warning:${placeKey(p)}:${w.code}` : n.tag;
}

const inWarning = (w: WeatherWarning, p: Home): boolean =>
  [...w.areas, ...w.released].some((a) => a.code === p.code);

/** まとめた通知の中身。見出しはいちばん重い段の地域、本文は地域ごとのいまの状態 */
function mergedContent(ns: Notice[], prefs: PushPrefs): Notice {
  const top = ns.toSorted(
    (a, b) =>
      b.level - a.level ||
      Number(a.special === true) - Number(b.special === true),
  )[0] as Notice;
  const e = top.event;
  const { place: _, ...base } = top;
  const placeOf = (n: Notice) =>
    registeredPlaces(prefs).find((p, i) =>
      n.place === undefined
        ? i === 0 && prefs.home !== null
        : placeKey(p) === n.place,
    );
  const names = (of: Notice[]) => {
    const all = of.map((n) => placeOf(n)?.name ?? "");
    return `${all.slice(0, 3).join("・")}${all.length > 3 ? ` ほか ${all.length - 3} か所` : ""}`;
  };
  if (e.type === "weather")
    return e.data.cancelled
      ? base
      : { ...base, title: `${weatherInfoLabel(e.data)} ${names(ns)}` };
  if (e.type !== "warning") return base;
  const w = e.data;
  const phenomenon = WARNING_PHENOMENON[w.code];
  const kindsOf = (n: Notice): string[] =>
    (w.areas.find((a) => a.code === placeOf(n)?.code)?.kinds ?? [])
      .toSorted((a, b) => b.level - a.level)
      .map((k) => kindText(k.name));
  const lines = ns.map((n) => {
    const kinds = kindsOf(n);
    return `${placeOf(n)?.name}: ${kinds.length > 0 ? kinds.join("・") : `${phenomenon}の警報・注意報は解除`}`;
  });
  if (top.special)
    return {
      ...base,
      body: clip([top.body.split("\n")[0], ...lines].join("\n")),
    };
  if (top.level === 0)
    return {
      ...base,
      title: `${names(ns)}の${phenomenon}の警報・注意報の解除`,
      body: clip(lines.join("\n")),
    };
  const kind = kindsOf(top)[0];
  const same = ns.filter(
    (n) => n.level === top.level && !n.special && kindsOf(n)[0] === kind,
  );
  return {
    ...base,
    title: `${names(same)}に${kind ?? warningLevelLabel(top.level as WarningLevel)}`,
    body: clip([...lines, w.headline].filter(Boolean).join("\n")),
  };
}

/** 記録的短時間大雨情報などの名前。気象防災速報は種類 (情報タグ) を添える */
const weatherInfoLabel = (i: WeatherInfo): string =>
  i.kind === "bosai" && i.kindName
    ? `${WEATHER_INFO_LABEL.bosai} (${i.kindName})`
    : WEATHER_INFO_LABEL[i.kind];

/**
 * 購読の条件で作る通知の全部 (開いている画面の `planAlerts` が使う。サーバーは SentLog.cs の PlanSends)。
 * 気象は登録した地域ごとに 1 つずつ (`weatherNotices`)。
 * `noticeFor` の 1 つに、気象警報・注意報では府県予報区ごとに知らせる段が終わったことを伝える通知
 * (`wideEndFor`) を足す。府県予報区ごとの通知が住んでいる地域の tag で出ていた後も、どこかの特別警報の
 * tag の控えが残っていれば戻すので、`noticeFor` が住んでいる地域の通知を返すときも足す
 */
export function noticesFor(
  n: Notice,
  prefs: PushPrefs,
  here: Home | null = null,
): Notice[] {
  const e = n.event;
  if (e.type === "weather") return weatherNotices(n, prefs);
  const m = e.type === "warning" ? null : noticeFor(n, prefs, here);
  const out = e.type === "warning" ? weatherNotices(n, prefs) : m ? [m] : [];
  if (e.type === "warning") {
    const end = wideEndFor(n, e.data, prefs);
    if (end) out.push(end);
  }
  return out;
}

/**
 * 現在地の市町村等の、気象の通知 (開いている画面だけが使う。docs/design.md の 2.4 の範囲の「現在地」)。
 * 住んでいる地域の通知と同じ作り方で、地域の名前の前に「現在地の」を付け、`here` を立てる。
 * 気象のほかの種類と、現在地が入らないどこかの特別警報 (住んでいる地域の側で言う) は null。
 * `left` は前にいた (もう出た) 市町村等で、出ている通知を解除・続報で置き換えるためのもの。
 * 「現在地の」も `here` も付けない (もういないので。読み上げもしない)
 */
export function hereNoticeFor(
  n: Notice,
  prefs: PushPrefs,
  here: Home,
  left = false,
): Notice | null {
  const e = n.event;
  if (e.type !== "warning" && e.type !== "weather") return null;
  const { places: _, ...one } = prefs;
  const m = noticeFor(n, {
    ...one,
    home: left ? here : { ...here, name: `現在地の${here.name}` },
  });
  if (!m || m.tag.startsWith("warning:special:")) return null;
  if (left) return m;
  // 同じ府県予報区のほかの市町村の特別警報を言う通知は、見出しが府県予報区の名前になるので、
  // 現在地の通知と分かるように添える (現在地の状態は本文に「現在地の…」で入る)
  if (m.special)
    return { ...m, title: `${m.title} (現在地を含む地域)`, here: true };
  return { ...m, here: true };
}

/**
 * イベントから通知を作る。知らせないもの (訓練・試験・遠地地震・定例のお知らせ・古すぎるもの) は null。
 * 気象の通知は、購読ごとに `noticeFor` で中身を決める
 */
export function noticeOf(event: SonaeEvent, now: number): Notice | null {
  // 海外の地震は知らせない (遠地地震と同じ。日本に津波のおそれがあれば気象庁が津波の情報を出す)
  if (event.type === "foreign") return null;
  if (event.data.status !== "normal") return null;
  let n: Notice;
  switch (event.type) {
    case "eew":
      n = eewNotice(event.data, event);
      break;
    case "quake":
      if (event.data.foreign) return null;
      n = quakeNotice(event.data, event);
      break;
    case "tsunami":
      n = tsunamiNotice(event.data, event);
      break;
    case "advisory":
      if (!isUrgentAdvisory(event.data)) return null;
      n = advisoryNotice(event.data, event);
      break;
    case "volcano": {
      // 知らせるのは噴火警報・予報と噴火速報と、「多量の降灰」のある降灰予報 (速報・詳細) だけ。
      // 解説情報・観測報・降灰予報 (定時)・推定噴煙流向報は一覧と詳しい内容に出すだけ (docs/design.md の 2.4)
      const v = event.data;
      if (v.code === "VFVO50" || v.code === "VFVO56")
        n = volcanoNotice(v, event);
      else if (isHeavyAshForecast(v)) n = ashNotice(v, event);
      else return null;
      break;
    }
    case "longperiod":
      // 長周期地震動は地震情報の後に出る観測の詳しい内容なので、知らせない (地震情報で知らせている)
      return null;
    case "outlook":
      // 早期注意情報 (警報級の可能性) は備えの情報なので、知らせない (docs/design.md の 2.8)
      return null;
    case "warning":
      n = weatherBase(event, Date.parse(event.data.reportedAt), TTL.warning);
      break;
    case "weather": {
      const i = event.data;
      // 知らせるのは記録的短時間大雨情報・竜巻注意情報と、府県気象防災速報の線状降水帯・短時間大雪だけ
      // (`isNotifiedBosai`)。有効期限の過ぎた竜巻注意情報は知らせない
      if (i.kind !== "rain" && i.kind !== "tornado" && !isNotifiedBosai(i))
        return null;
      if (isExpired(i, now)) return null;
      n = weatherBase(event, Date.parse(i.reportedAt), TTL.weather);
      break;
    }
  }
  // 取消は原報の時刻のままなので、古さは取消を受けた時刻で見る (原報から 1 時間より後に出た取消も、
  // 前に知らせた端末の通知を「(取消)」に置き換えに行く)
  const d = event.data as { cancelled?: boolean; updatedAt?: string };
  const freshAt =
    d.cancelled && d.updatedAt !== undefined ? Date.parse(d.updatedAt) : n.at;
  if (
    !Number.isFinite(n.at) ||
    !Number.isFinite(freshAt) ||
    now - freshAt > FRESH_MS[event.type]
  )
    return null;
  return n;
}

/** この購読の条件に合うか (取消・解除は合わない。前に送った購読にだけ plan が送る) */
export function matches(
  n: Notice,
  prefs: PushPrefs,
  here: Home | null = null,
): boolean {
  if (n.closing) return false;
  const e = n.event;
  const places = placesOf(prefs, here);
  switch (e.type) {
    case "eew":
      // 警報と予報 (2026-11-16 に予報を戻した。docs/design.md の 2.4)
      if (prefs.eew === "off") return false;
      return prefs.eew === "everywhere" || eewNearby(e.data, places);
    case "quake": {
      if (prefs.quake === "off") return false;
      const q = e.data;
      const min = quakeMinOf(prefs);
      if (
        prefs.quake === "everywhere" &&
        q.maxInt &&
        intensityRank(q.maxInt) >= intensityRank(min)
      )
        return true;
      // 住んでいる地域と現在地は選んだ震度から。「全国」なら、選んだ震度が高くても震度 3 から
      const local =
        prefs.quake === "everywhere" &&
        intensityRank(QUAKE_LOCAL_FLOOR) < intensityRank(min)
          ? QUAKE_LOCAL_FLOOR
          : min;
      // 住んでいる地域と現在地が入る地震情報／細分区域。P2P の震度速報には地域のコードが無いので、名前でも見る
      return places.some((p) => {
        const area = p.quake;
        return (
          area !== null &&
          q.areas.some(
            (a) =>
              (a.code === area.code || (!a.code && a.name === area.name)) &&
              intensityRank(a.int) >= intensityRank(local),
          )
        );
      });
    }
    case "tsunami":
      // 大津波警報は特別警報なので、どの範囲でも (「知らせない」でも) 知らせる (2026-11-16)。
      // ほかは津波注意報以上。「住んでいる地域と現在地」の重さは noticeFor がそこの予報区の区分にしてある
      if (n.level >= GRADE_RANK.major) return true;
      return prefs.tsunami !== "off" && n.level >= GRADE_RANK.watch;
    case "advisory":
      // 南海トラフ地震臨時情報等はいつも知らせる (選ばせない。持ち主の決定、2026-11-16)
      return true;
    case "volcano": {
      // 降灰予報は、住んでいる地域か現在地に「多量の降灰」が予想されるときだけ (全国でも、ほかの所の降灰は知らせない)
      if (e.data.code === "VFVO54" || e.data.code === "VFVO55")
        return prefs.volcano !== "off" && heavyAshNearby(e.data, places);
      // 噴火警報 (居住地域。レベル 4・5) は特別警報なので、どこに出ても、「知らせない」でも知らせる (2026-11-16)
      if (e.data.code !== "VFVO56" && n.level >= VOLCANO_RESIDENTIAL)
        return true;
      if (prefs.volcano === "off") return false;
      const near = volcanoNearby(e.data, places);
      // 噴火速報は、全国ならどこでも、地域なら対象の市町村等のとき
      if (e.data.code === "VFVO56")
        return prefs.volcano === "everywhere" || near;
      // 火口周辺警報 (レベル 2・3) は、住んでいる地域か現在地が対象のときだけ
      return near && n.level >= 2;
    }
    case "warning":
      // 特別警報はどこに出ても (住んでいる地域でも、「知らせない」にしてあっても) 知らせる。
      // 府県予報区ごとに知らせる通知 (special) は、「全国」なら危険警報から (warningFor が作る)。
      // ほかは住んでいる地域 (と現在地) の注意報以上 (注意報だけの通知は 1 日 1 回まで。`decideDaily`)
      if (n.level >= 5) return true;
      if (n.special) return prefs.weather === "everywhere";
      if (prefs.weather === "off") return false;
      return n.level >= 2;
    case "weather":
      // 住んでいる地域の記録的短時間大雨情報・竜巻注意情報・気象防災速報 (線状降水帯・短時間大雪。地域は noticeFor で絞ってある)
      return prefs.weather !== "off";
    case "longperiod":
    case "foreign":
    case "outlook":
      return false;
  }
}

/** 同じ事象で前に鳴らしたもの (Web Push は購読ごとに push_log、開いている画面はメモリに持つ) */
export interface Sent {
  level: number;
  digest: string;
}

export type Plan = { send: false } | { send: true; renotify: boolean };

/** 中身が変わったかを見るための元の字 (サーバーはこれの SHA-256 を digest として持つ) */
export const contentOf = (n: Pick<Notice, "title" | "body" | "changeKey">) =>
  n.changeKey ?? `${n.title}\n${n.body}`;

/**
 * 鳴らすかどうか (Web Push と、開いている画面の音・読み上げで同じ判定)。同じ事象の続報で何度も鳴らさない:
 * - 初めて: 条件に合えば鳴らす。
 * - 前に送った: 中身が同じなら送らない。重さが上がって条件に合えば鳴らし直す。
 *   それ以外 (震源が決まった・取消・解除など) は、同じ tag で鳴らさずに置き換える。
 *
 * `digest` はこの通知の中身の値 (prev.digest と同じ作り方のもの)。`here` は開いている画面の現在地
 * (サーバーは持たない)。
 */
export function decide(
  n: Notice,
  prefs: PushPrefs,
  prev: Sent | undefined,
  digest: string,
  here: Home | null = null,
): Plan {
  const ok = matches(n, prefs, here);
  if (!prev) return ok ? { send: true, renotify: true } : { send: false };
  if (prev.digest === digest) return { send: false };
  return { send: true, renotify: ok && n.level > prev.level };
}

/**
 * 送った後に控えへ残す重さ。続報では大きいほうを残す (下がって戻っただけでは鳴らし直さない)。
 * 解除・取消 (`closing`) ではその重さに戻す。気象 (`warning:<市町村等>:<種別>`・どこかの特別警報の
 * `warning:special:<府県予報区>:<種別>`) と火山 (`volcano:<火山のコード>`) の tag は出来事ごとに分かれないので、
 * 戻さないと控えの残る 30 日の間、次に出た同じ段の注意報・警報が鳴らない
 */
export const keptLevel = (prev: Sent | undefined, n: Notice): number =>
  n.closing ? n.level : Math.max(prev?.level ?? 0, n.level);

/**
 * 注意報だけの通知 (気象警報・注意報の通知で、いちばん高い段が注意報のもの)。1 日 1 回まで知らせる
 * (持ち主の決定、2026-11-16。docs/design.md の 2.4)。警報以上に上がったもの・解除は入らない
 */
export const isAdvisoryOnly = (n: Notice): boolean =>
  n.event.type === "warning" && !n.closing && n.level === 2;

/**
 * 注意報だけの通知を数える控えの tag。送り先ごとの控え (サーバーは push_log・webhook_log、
 * 画面はメモリと localStorage) に、この tag で最後に数えた日 (日本時間の暦日) を digest として持つ。
 * 地域ごとに数える (実家の注意報で、住んでいる地域の注意報を鳴らさなくしない)。ほかの地域は
 * 後ろに地域の印を付ける。現在地も別 (サーバーは現在地を持たないので、住んでいる地域の数をそろえるため)
 */
export const ADVISORY_QUOTA = {
  home: "quota:advisory",
  here: "quota:advisory:here",
} as const;

export const advisoryQuotaTag = (n: Pick<Notice, "here" | "place">): string =>
  n.here
    ? ADVISORY_QUOTA.here
    : n.place
      ? `${ADVISORY_QUOTA.home}:${n.place}`
      : ADVISORY_QUOTA.home;

/** 注意報を数えた控えの tag か */
export const isQuotaTag = (tag: string): boolean =>
  tag === ADVISORY_QUOTA.home || tag.startsWith(`${ADVISORY_QUOTA.home}:`);

/** お出かけ先の控えの tag か (お出かけ先を替えた・消したときに捨てる) */
export const isAwayTag = (tag: string): boolean =>
  tag.startsWith("warning:away:") || tag.endsWith(":away");

export type DailyPlan =
  { send: false } | { send: true; renotify: boolean; day?: string };

/**
 * `decide` に、注意報だけの通知の 1 日 1 回の決まりを足したもの (サーバーと画面で同じ)。
 * 注意報だけの通知を新しく知らせる (前に送っていないか、鳴らし直す) ときだけ数え、`quota` (その送り先の
 * 数えた日の控え) の日が今日なら送らない (一覧と地図に出るだけ)。送るなら `day` を返すので、
 * 呼ぶ側が控えをその日に書き直す。前に知らせた注意報の続報 (鳴らさずに置き換える) は数えない
 */
export function decideDaily(
  n: Notice,
  prefs: PushPrefs,
  prev: Sent | undefined,
  digest: string,
  here: Home | null,
  quota: Sent | undefined,
  now: number,
): DailyPlan {
  const p = decide(n, prefs, prev, digest, here);
  if (!p.send || !isAdvisoryOnly(n) || (prev && !p.renotify)) return p;
  // 日本時間の暦日で区切る
  const day = jstDate(now);
  if (quota?.digest === day) return { send: false };
  return { ...p, day };
}

/**
 * 通知に出す中身。開いている画面の通知 (`alerter.ts`) はこれで作り (サーバーの Web Push も同じ中身)、
 * `toNotification` で通知の形にする (同じ事象は同じ tag・見出し・本文になり、前の通知を置き換える)
 */
export function payloadOf(n: Notice, renotify: boolean): PushPayload {
  return {
    title: n.title,
    body: n.body,
    tag: n.tag,
    url: n.url,
    renotify,
    sticky: n.sticky,
    timestamp: n.at,
  };
}

/**
 * 「通知」の窓の住んでいる地域の下に出す文。何で照らすか (地震の細分区域・津波予報区) と、
 * 選んでいないときに「住んでいる地域と現在地」がどうなるかを言う。`push` は、閉じている間も知らせるか (公開モードは false)
 */
export function homeNote({ home, places }: PushPrefs, push = true): string {
  if (!home && places) return "";
  if (!home && !push)
    return "選んでいないと、「住んでいる地域と現在地のものだけ」の種類は、地図の現在地を出している間だけ知らせます。";
  if (!home)
    return "選んでいないと、「住んでいる地域と現在地のものだけ」の種類は、開いている画面で地図の現在地を出している間だけ知らせます。その種類の Web Push と Webhook には、どこに出ても知らせるもの (大津波警報・噴火警報・特別警報など) だけが届きます。";
  const parts = [home.name];
  if (home.quake) parts.push(`地震は「${home.quake.name}」の震度で見ます`);
  if (home.tsunami)
    parts.push(
      home.tsunami.length > 0
        ? `津波は「${home.tsunami.map((t) => t.name).join("」「")}」の予報区で見ます`
        : "海に面していないので、津波は現在地の予報区と、どこに出たものでも大津波警報で見ます",
    );
  return `${parts.join("。")}。`;
}

/** 「通知」の窓の種類の名前 */
export const SCOPE_LABEL: Record<ScopeKind, string> = {
  eew: "緊急地震速報",
  quake: "地震",
  tsunami: "津波",
  volcano: "火山",
  weather: "気象",
};

/** 範囲の選択肢の名前 (どの種類も同じ) */
export const SCOPE_OPTION: Record<Scope, string> = {
  everywhere: "全国のものを知らせる",
  nearby: "住んでいる地域と現在地のものだけ",
  off: "知らせない",
};

/**
 * 「知らせない」の 1 文。特別警報にあたるもの (気象の特別警報・大津波警報・噴火警報 (居住地域)) は、
 * 「知らせない」でも知らせる (2026-11-16。docs/design.md の 2.4)
 */
const OFF_TEXT: Record<ScopeKind, string> = {
  eew: "知らせません。",
  quake: "知らせません。",
  tsunami: "特別警報にあたる大津波警報だけを知らせます。",
  volcano: "特別警報にあたる噴火警報 (レベル 4・5) だけを知らせます。",
  weather: "特別警報だけを、どこに出ても知らせます。",
};

/**
 * 選んでいる範囲で何を知らせるかの 1 文 (選択のすぐ下に出す)。段は選ばせない既定値なので、ここで言う
 * (地震だけは選んだ震度 `quakeMin` で言う)。判定 (`matches`) と同じことを言うよう、決まりを変えたらここも直す
 */
export function scopeText(
  kind: ScopeKind,
  scope: Scope,
  quakeMin?: Intensity,
): string {
  if (scope === "off") return OFF_TEXT[kind];
  const q = (i: Intensity) => `震度${intensityLabel(i)}以上`;
  const min = quakeMinOf({ quake: scope, quakeMin });
  const floor =
    intensityRank(QUAKE_LOCAL_FLOOR) < intensityRank(min)
      ? `と、住んでいる地域か現在地で${q(QUAKE_LOCAL_FLOOR)}の地震`
      : "";
  const advisory = "注意報だけの通知は、地域ごとに 1 日 1 回までです。";
  const texts: Record<ScopeKind, Record<"everywhere" | "nearby", string>> = {
    eew: {
      everywhere: "どこに出た警報と予報も知らせます。",
      nearby:
        "住んでいる地域か現在地が対象の警報と予報を知らせます。対象の地域が書かれていない予報は、どこに出たものも知らせます。",
    },
    quake: {
      everywhere: `最大${q(min)}の地震${floor}を知らせます。`,
      nearby: `住んでいる地域か現在地で${q(min)}の地震だけを知らせます。`,
    },
    tsunami: {
      everywhere: "どこに出た津波注意報・津波警報・大津波警報も知らせます。",
      nearby:
        "住んでいる地域か現在地の沿岸の予報区に出た津波注意報以上と、どこに出た大津波警報も知らせます。",
    },
    volcano: {
      everywhere:
        "どこに出た噴火速報と噴火警報 (レベル 4・5) も知らせます。住んでいる地域か現在地が対象なら、火口周辺警報 (レベル 2・3) と多量の降灰の降灰予報も知らせます。",
      nearby:
        "住んでいる地域か現在地が対象の噴火速報・火口周辺警報・多量の降灰の降灰予報と、どこに出た噴火警報 (レベル 4・5) も知らせます。",
    },
    weather: {
      everywhere: `住んでいる地域か現在地の注意報以上と記録的短時間大雨情報・竜巻注意情報・線状降水帯・短時間大雪 (気象防災速報) に加え、どこに出た危険警報 (レベル 4) と特別警報も知らせます。${advisory}`,
      nearby: `住んでいる地域か現在地の注意報以上と記録的短時間大雨情報・竜巻注意情報・線状降水帯・短時間大雪 (気象防災速報)、どこに出た特別警報を知らせます。${advisory}`,
    },
  };
  return texts[kind][scope];
}
