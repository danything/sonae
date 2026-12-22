/**
 * 詳しい内容の「読み上げを聞く」で読む通知 (docs/design.md の 2.4)。原稿は自動の読み上げと同じ `readoutOfAll` で作る。
 *
 * - 開いた後に続報が来ていれば、いちばん新しいものを読む。取消・解除は読まない (画面の表示に任せる)
 * - 起きたことの報 (地震・噴火など) は古くても読む。「いま警戒して」と言う報 (緊急地震速報・津波・竜巻注意情報) は、
 *   出ている間だけ読む (終わった後に聞くと、いま出ていると取り違えるため)
 */

import { activeEews } from "./eew.ts";
import {
  isExpired,
  isTsunamiActive,
  type SonaeEvent,
  type Volcano,
  type WeatherInfo,
} from "./model.ts";
import { hereNoticeFor, type Notice, noticeOf, noticesFor } from "./notify.ts";
import { type Home, type PushPrefs, registeredPlaces } from "./push.ts";

/** 古さを見ずに通知を作る (`noticeOf` が古さで外さない時刻) */
const ANY_AGE = Number.NEGATIVE_INFINITY;

/** 続報が別の id になる報 (火山・気象の報) を引く所 */
interface Reports {
  volcanoes: readonly Volcano[];
  weatherInfos: readonly WeatherInfo[];
}

const latest = <T extends { reportedAt: string }>(first: T, rest: T[]): T =>
  rest.reduce(
    (a, b) => (Date.parse(b.reportedAt) > Date.parse(a.reportedAt) ? b : a),
    first,
  );

/** 同じ事象のいちばん新しい報 (火山は通知の tag、気象の報は一連の情報の鍵が同じもの)。ほかの種類は同じ id で替わるのでそのまま */
function newest(e: SonaeEvent, r: Reports): SonaeEvent {
  if (e.type === "volcano") {
    const tagOf = (data: Volcano) =>
      noticeOf({ seq: 0, type: "volcano", data }, ANY_AGE)?.tag;
    const tag = tagOf(e.data);
    if (!tag) return e;
    const same = r.volcanoes.filter((v) => tagOf(v) === tag);
    return { ...e, data: latest(e.data, same) };
  }
  if (e.type === "weather") {
    const { kind, series } = e.data;
    const same = r.weatherInfos.filter(
      (i) => i.kind === kind && i.series === series && i.status === "normal",
    );
    return { ...e, data: latest(e.data, same) };
  }
  return e;
}

/** いま読んでよいか (取消と、終わった緊急地震速報・津波・竜巻注意情報は読まない) */
function readable(e: SonaeEvent, now: number): boolean {
  switch (e.type) {
    case "eew":
      return activeEews([e.data], now).length > 0;
    case "tsunami":
      return isTsunamiActive(e.data, now);
    case "weather":
      return !e.data.cancelled && !isExpired(e.data, now);
    default:
      return true;
  }
}

/**
 * 選んだもの (`events`。府県予報区の警報・注意報は種別ごとに幾つか) から、読む通知を重い順に作る。
 * 警報・注意報は、自動の読み上げと同じく登録した地域と現在地 (とどこかの特別警報) を読む。どれにも当たらなければ
 * 「全国」と同じ段 (危険警報から) を読み、それも無ければ空 (読む文が無い)
 */
export function listenNotices(
  events: readonly SonaeEvent[],
  reports: Reports,
  prefs: PushPrefs,
  here: Home | null,
  now: number,
): Notice[] {
  const bases = events
    .map((e) => newest(e, reports))
    .filter((e) => readable(e, now))
    .map((e) => noticeOf(e, ANY_AGE))
    .filter((n) => n !== null);
  const pick = (p: PushPrefs) =>
    bases
      .flatMap((n) => {
        const mine = noticesFor(n, p);
        const near =
          here && !registeredPlaces(p).some((x) => x.code === here.code)
            ? hereNoticeFor(n, p, here)
            : null;
        // 気象の報の文は地域で変わらないので 1 つだけ (どれにも当たらなくても読む)
        if (n.event.type === "weather") return [mine[0] ?? near ?? n];
        return near ? [...mine, near] : mine;
      })
      .filter((n) => !n.closing)
      .toSorted((a, b) => b.level - a.level);
  const own = pick(prefs);
  return own.length > 0 ? own : pick({ ...prefs, weather: "everywhere" });
}
