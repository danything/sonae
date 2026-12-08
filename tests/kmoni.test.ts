import { describe, expect, test } from "bun:test";

import {
  jstStamp,
  KMONI_BASE_MAP,
  KMONI_FAIL_NOTE_AFTER,
  KMONI_GROW_LIMIT,
  KMONI_LAG,
  KMONI_SCALE,
  KMONI_SHRINK_AFTER,
  KMONI_TICK_MS,
  KMONI_URL,
  kmoniContinues,
  kmoniKickOnOpen,
  kmoniMiniShown,
  kmoniShindoUrl,
  kmoniStarts,
  LMONI_URL,
  nextLag,
  probeKmoni,
  startLag,
} from "#lib/kmoni.ts";
import { CREDITS, creditText, KMONI_NOTE } from "#lib/notice.ts";

test("強震モニタ: 時刻は日本時間の YYYYMMDDhhmmss で、秒より下は切り捨てる", () => {
  // 2026-12-01 04:42:31.900 (UTC) は日本時間で 13:42:31
  expect(jstStamp(Date.UTC(2026, 11, 1, 4, 42, 31, 900))).toBe(
    "20261201134231",
  );
  // 日本時間で日付をまたぐ (UTC では前の日の 15:00)
  expect(jstStamp(Date.UTC(2026, 10, 30, 15, 0, 0))).toBe("20261201000000");
  // 年をまたぐ
  expect(jstStamp(Date.UTC(2026, 11, 31, 14, 59, 59))).toBe("20261231235959");
  expect(jstStamp(Date.UTC(2026, 11, 31, 15, 0, 0))).toBe("20270101000000");
});

test("強震モニタ: 地表のリアルタイム震度の画像は、長周期地震動モニタ (HTTPS) の日付のフォルダの 1 秒ごとの GIF", () => {
  expect(kmoniShindoUrl(Date.UTC(2026, 11, 1, 4, 42, 31, 400))).toBe(
    "https://www.lmoni.bosai.go.jp/img_svr/data/map_img/RealTimeImg/jma_s/20261201/20261201134231.jma_s.gif",
  );
  // 日本時間の日付でフォルダを分ける
  expect(kmoniShindoUrl(Date.UTC(2026, 10, 30, 15, 0, 1))).toBe(
    "https://www.lmoni.bosai.go.jp/img_svr/data/map_img/RealTimeImg/jma_s/20261201/20261201000001.jma_s.gif",
  );
});

test("強震モニタ: ブラウザが読む先は長周期地震動モニタの HTTPS だけ (強震モニタ本体の HTTP はリンクだけ)", () => {
  for (const url of [
    KMONI_BASE_MAP,
    KMONI_SCALE,
    kmoniShindoUrl(Date.UTC(2026, 11, 1)),
  ])
    expect(url.startsWith("https://www.lmoni.bosai.go.jp/")).toBe(true);
  expect(KMONI_URL).toBe("http://www.kmoni.bosai.go.jp/");
  expect(LMONI_URL.startsWith("https://www.lmoni.bosai.go.jp/")).toBe(true);
});

test("強震モニタ: 読む間隔は 1 秒より短くしない", () => {
  expect(KMONI_TICK_MS).toBeGreaterThanOrEqual(1000);
});

test("強震モニタ: 読めなければ 1 秒遅らせ、上限で止める", () => {
  expect(nextLag({ lag: 2, streak: 5, fails: 0 }, false)).toEqual({
    lag: 3,
    streak: 0,
    fails: 1,
  });
  expect(nextLag({ lag: KMONI_LAG.max, streak: 0, fails: 0 }, false)).toEqual({
    lag: KMONI_LAG.max,
    streak: 0,
    fails: 1,
  });
});

test("強震モニタ: 長く読めないとき (通信が切れた) は、遅れを伸ばし続けない", () => {
  let s = startLag();
  for (let i = 0; i < 60; i++) s = nextLag(s, false);
  expect(s.lag).toBe(KMONI_LAG.start + KMONI_GROW_LIMIT);
  expect(s.fails).toBe(60);
  // 戻ったら、続けて読めるたびに詰めていき、始めの値まで数十秒で戻る
  let n = 0;
  while (s.lag > KMONI_LAG.start) {
    s = nextLag(s, true);
    n++;
  }
  expect(n).toBe(KMONI_GROW_LIMIT * KMONI_SHRINK_AFTER);
  expect(n * KMONI_TICK_MS).toBeLessThanOrEqual(60_000);
});

test("強震モニタ: 続けて読めたら 1 秒詰め、下限より詰めない", () => {
  let s = { lag: 3, streak: 0, fails: 0 };
  for (let i = 0; i < KMONI_SHRINK_AFTER - 1; i++) s = nextLag(s, true);
  expect(s).toEqual({ lag: 3, streak: KMONI_SHRINK_AFTER - 1, fails: 0 });
  expect(nextLag(s, true)).toEqual({ lag: 2, streak: 0, fails: 0 });
  // 下限では詰めず、数え続ける
  expect(
    nextLag({ lag: KMONI_LAG.min, streak: KMONI_SHRINK_AFTER, fails: 0 }, true),
  ).toEqual({ lag: KMONI_LAG.min, streak: KMONI_SHRINK_AFTER + 1, fails: 0 });
});

test("強震モニタ: 始めの遅れは下限と上限の間", () => {
  expect(KMONI_LAG.start).toBeGreaterThanOrEqual(KMONI_LAG.min);
  expect(KMONI_LAG.start).toBeLessThanOrEqual(KMONI_LAG.max);
});

test("強震モニタ: 出典は防災科研の 2 つのモニタと K-NET・KiK-net、注意は生活振動・ノイズと気象庁の震度との違い", () => {
  const c = CREDITS.find((x) => x.label.startsWith("強震モニタ"));
  if (!c) throw new Error("強震モニタの出典がありません");
  const text = creditText(c);
  expect(text).toContain(
    "出典：防災科学技術研究所「強震モニタ」「長周期地震動モニタ」",
  );
  expect(text).toContain("K-NET・KiK-net");
  expect(text).toContain("色から値を読み取ることもしません");
  expect(KMONI_NOTE).toContain("生活振動やノイズ");
  expect(KMONI_NOTE).toContain("気象庁が発表する震度とは一致しません");
});

test("強震モニタ: 地図の左下の小さな枠は既定で出し、隠していても緊急地震速報が出ている間は出す。スマホの形は地図のタブだけ", () => {
  const wide = { phone: false, mapTab: false };
  expect(kmoniMiniShown({ hidden: false, eew: false, ...wide })).toBe(true);
  expect(kmoniMiniShown({ hidden: true, eew: false, ...wide })).toBe(false);
  expect(kmoniMiniShown({ hidden: true, eew: true, ...wide })).toBe(true);
  // スマホの形: 一覧のタブでは、緊急地震速報が出ていても出さない
  expect(
    kmoniMiniShown({ hidden: false, eew: true, phone: true, mapTab: false }),
  ).toBe(false);
  expect(
    kmoniMiniShown({ hidden: false, eew: false, phone: true, mapTab: true }),
  ).toBe(true);
  expect(
    kmoniMiniShown({ hidden: true, eew: true, phone: true, mapTab: true }),
  ).toBe(true);
});

test("強震モニタ: 止めている間は、まだ出していないときと窓を開いたときだけ 1 枚読む", () => {
  // 1 秒ごとに読んでいれば、いつも読む
  expect(kmoniStarts({ playing: true, shown: true, kicked: false })).toBe(true);
  // 止めた端末の出し始め (まだ 1 枚も無い)
  expect(kmoniStarts({ playing: false, shown: false, kicked: false })).toBe(
    true,
  );
  // 出している 1 枚があれば、読み直さない (小さな枠と窓の両方が出ていても 1 回)
  expect(kmoniStarts({ playing: false, shown: true, kicked: false })).toBe(
    false,
  );
  // 窓を開いた (古い 1 枚を出し続けない)
  expect(kmoniStarts({ playing: false, shown: true, kicked: true })).toBe(true);
});

test("強震モニタ: 止めている間の 1 枚は、読めなかったときだけ決めた回数まで読み直す", () => {
  expect(kmoniContinues(true, true, 0)).toBe(true);
  expect(kmoniContinues(true, false, 99)).toBe(true);
  expect(kmoniContinues(false, true, 0)).toBe(false);
  expect(kmoniContinues(false, false, 1)).toBe(true);
  expect(kmoniContinues(false, false, KMONI_FAIL_NOTE_AFTER - 1)).toBe(true);
  expect(kmoniContinues(false, false, KMONI_FAIL_NOTE_AFTER)).toBe(false);
});

test("強震モニタ: 窓を開いて 1 枚読み直すのは、止まっていて自動で読まない端末だけ (人の ⏸ / ▶ は変えない)", () => {
  expect(kmoniKickOnOpen(true, false)).toBe(true);
  // 自動で読まない端末でも、▶ で読ませている間はそのまま
  expect(kmoniKickOnOpen(true, true)).toBe(false);
  // ふつうの端末で ⏸ で止めた後に開き直しても、止めたまま
  expect(kmoniKickOnOpen(false, false)).toBe(false);
  expect(kmoniKickOnOpen(false, true)).toBe(false);
});

describe("強震モニタ: 1 枚を読む (probeKmoni)", () => {
  const img = () => ({
    src: "",
    onload: null as (() => void) | null,
    onerror: null as (() => void) | null,
  });

  test("読めたら true を 1 回だけ渡す", () => {
    const i = img();
    const got: boolean[] = [];
    probeKmoni(i, "https://x/1.gif", 50, (ok) => got.push(ok));
    expect(i.src).toBe("https://x/1.gif");
    i.onload?.();
    i.onerror?.();
    expect(got).toEqual([true]);
  });

  test("読めなければ false を渡し、読み込みを捨てる", () => {
    const i = img();
    const got: boolean[] = [];
    probeKmoni(i, "https://x/1.gif", 50, (ok) => got.push(ok));
    i.onerror?.();
    expect(got).toEqual([false]);
    expect(i.src).toBe("");
  });

  test("返らないまま上限を過ぎたら false (次の 1 枚へ進む)", async () => {
    const i = img();
    const got: boolean[] = [];
    probeKmoni(i, "https://x/1.gif", 10, (ok) => got.push(ok));
    await Bun.sleep(30);
    expect(got).toEqual([false]);
    expect(i.src).toBe("");
    // 後から返っても渡さない
    i.onload?.();
    expect(got).toEqual([false]);
  });

  test("途中でやめたら、その後は何も渡さない", async () => {
    const i = img();
    const got: boolean[] = [];
    const cancel = probeKmoni(i, "https://x/1.gif", 10, (ok) => got.push(ok));
    cancel();
    expect(i.src).toBe("");
    await Bun.sleep(30);
    i.onload?.();
    expect(got).toEqual([]);
  });
});
