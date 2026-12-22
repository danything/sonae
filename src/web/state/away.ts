/**
 * お出かけ先を足すかを聞く (docs/design.md の 2.4 の「お出かけ先」)。地図の現在地 (`alerter.here`) が、登録した
 * 地域のどれとも違う市町村のとき、同じ所では 1 日 1 回だけ、一覧と dock に 1 行出す。
 * 位置の許可はここでは求めない。Web Push に登録していない端末では聞かない (足しても閉じている間は届かないため)
 */
import { jstDate } from "#lib/format.ts";
import { readPref, removePref, writePref } from "#lib/prefs.ts";
import { type Home, registeredPlaces } from "#lib/push.ts";

import { effect, signal } from "../signal.ts";
import { alerter } from "./alerter.ts";
import { browserSubscription, setAway } from "./push-client.ts";

const ASKED = "away.asked";

/** いま聞いている市町村。無ければ聞いていない */
export const awayOffer = signal<Home | null>(null);

/** 足した結果の文。同じ所に少しの間だけ出す */
export const awayNote = signal("");
let noteTimer: ReturnType<typeof setTimeout> | undefined;

/** この画面で聞いて、まだ答えていない市町村 (位置が一度切れて戻っても、続けて出す) */
let unanswered: string | null = null;

const known = (h: Home) =>
  registeredPlaces(alerter.conditions).some((p) => p.code === h.code);

/** 現在地が替わったら、聞くかを決める */
export function watchAway(): void {
  forgetAsked();
  effect(() => {
    const here = alerter.here;
    if (!here || known(here)) {
      awayOffer.value = null;
      return;
    }
    if (awayOffer.peek()?.code === here.code) return;
    awayOffer.value = null;
    void offer(here);
  });
}

async function offer(here: Home): Promise<void> {
  const mark = `${jstDate(Date.now())} ${here.code}`;
  if (readPref(ASKED) === mark && unanswered !== here.code) return;
  const sub = await browserSubscription().catch(() => null);
  if (!sub || alerter.here?.code !== here.code || known(here)) return;
  writePref(ASKED, mark);
  unanswered = here.code;
  awayOffer.value = here;
}

/** 答えた。足したら結果の文を出す (サーバーに送れなかったことも分かるように) */
export async function answerAway(add: boolean): Promise<void> {
  const here = awayOffer.peek();
  unanswered = null;
  awayOffer.value = null;
  clearTimeout(noteTimer);
  awayNote.value = here && add ? await setAway(here) : "";
  noteTimer = setTimeout(() => (awayNote.value = ""), 8000);
}

/** 前の日に聞いた所は残さない */
function forgetAsked(): void {
  if (!readPref(ASKED)?.startsWith(jstDate(Date.now()))) removePref(ASKED);
}
