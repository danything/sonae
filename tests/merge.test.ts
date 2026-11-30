import { describe, expect, test } from "bun:test";

import type {
  AreaIntensity,
  PredictedArea,
  Quake,
  QuakeReport,
} from "#lib/model.ts";
import {
  LINK_WINDOW_MS,
  mergeEew,
  sameQuakeByTime,
} from "#lib/server/merge.ts";
import type { EewReport } from "#lib/server/sources/types.ts";

const ORIGIN = "2026-11-13T12:00:30+09:00";
const at = (deltaMs: number) =>
  new Date(Date.parse(ORIGIN) + deltaMs).toISOString();
const area = (name: string): AreaIntensity => ({ name, int: "3" });

const quake = (areas: AreaIntensity[] = [area("石川県能登")]): Quake =>
  ({ id: "q", originTime: ORIGIN, areas }) as unknown as Quake;
const report = (
  r: Partial<QuakeReport> & Pick<QuakeReport, "areas">,
): QuakeReport => r as QuakeReport;

describe("番号が合わないときの結び付け (閾値は自前の値で、ここで固定する)", () => {
  test("時刻の差の上限は 90 秒", () => {
    expect(LINK_WINDOW_MS).toBe(90_000);
  });

  test("時刻の差が 90 秒以内なら結び、超えたら結ばない (前後どちらも)", () => {
    const q = quake();
    const areas = [area("石川県能登")];
    for (const d of [0, 89_000, 90_000, -90_000]) {
      expect(sameQuakeByTime(q, report({ originTime: at(d), areas }))).toBe(
        true,
      );
    }
    for (const d of [90_001, -90_001, 5 * 60_000]) {
      expect(sameQuakeByTime(q, report({ originTime: at(d), areas }))).toBe(
        false,
      );
    }
  });

  test("震度速報は発生の時刻が無いので TargetDateTime (分まで) で比べる", () => {
    // 12:00:30 に発生、検知の時刻は分に切り捨てて 12:00:00 (30 秒前に見える)
    const r = report({
      targetTime: "2026-11-13T12:00:00+09:00",
      areas: [area("石川県能登")],
    });
    expect(sameQuakeByTime(quake(), r)).toBe(true);
    // 発生の時刻があれば、そちらを使う
    expect(
      sameQuakeByTime(quake(), { ...r, originTime: at(10 * 60_000) }),
    ).toBe(false);
  });

  test("震度の地域が 1 つでも重なれば結び、重ならなければ結ばない", () => {
    const q = quake([area("石川県能登"), area("富山県東部")]);
    expect(
      sameQuakeByTime(
        q,
        report({
          originTime: ORIGIN,
          areas: [area("富山県東部"), area("新潟県上越")],
        }),
      ),
    ).toBe(true);
    expect(
      sameQuakeByTime(
        q,
        report({ originTime: ORIGIN, areas: [area("福島県浜通り")] }),
      ),
    ).toBe(false);
  });

  test("どちらかに地域が無ければ、時刻だけで結ぶ", () => {
    expect(
      sameQuakeByTime(
        quake([]),
        report({ originTime: ORIGIN, areas: [area("x")] }),
      ),
    ).toBe(true);
    expect(
      sameQuakeByTime(quake(), report({ originTime: ORIGIN, areas: [] })),
    ).toBe(true);
    expect(
      sameQuakeByTime(quake(), report({ originTime: at(91_000), areas: [] })),
    ).toBe(false);
  });

  test("時刻が分からなければ結ばない", () => {
    expect(sameQuakeByTime(quake(), report({ areas: [] }))).toBe(false);
    expect(
      sameQuakeByTime(
        { ...quake(), originTime: undefined },
        report({ originTime: ORIGIN, areas: [] }),
      ),
    ).toBe(false);
  });
});

describe("緊急地震速報の予測震度の結び方 (mergeEew)", () => {
  const NOW = "2026-11-29T00:00:10Z";
  const r = (over: Partial<EewReport> = {}): EewReport => ({
    source: "wolfx",
    eventId: "20261129000000",
    serial: 1,
    issuedAt: "2026-11-29T00:00:05Z",
    kind: "warning",
    final: false,
    cancelled: false,
    status: "normal",
    assumed: false,
    warnAreas: ["上川地方北部"],
    ...over,
  });

  test("新しい報数の値を採る", () => {
    const prev = mergeEew(
      undefined,
      r({ maxInt: "5-", areaInts: [{ name: "上川地方北部", upper: "5-" }] }),
      NOW,
    );
    if (!prev) throw new Error("採っていない");
    const next = mergeEew(
      prev,
      r({
        serial: 2,
        maxInt: "6-",
        maxIntOver: true,
        areaInts: [{ name: "上川地方北部", upper: "6-", over: true }],
      }),
      NOW,
    );
    expect(next?.maxInt).toBe("6-");
    expect(next?.maxIntOver).toBe(true);
    expect(next?.areaInts).toEqual([
      { name: "上川地方北部", upper: "6-", over: true },
    ]);
  });

  test("同じ報数を別の情報源から受けたら、Wolfx の値を採る。P2P は予測震度がまだ無いときだけ埋める", () => {
    const p2p = mergeEew(
      undefined,
      r({
        source: "p2p",
        maxInt: "5-",
        areaInts: [{ name: "上川地方北部", upper: "5-", lower: "4" }],
      }),
      NOW,
    );
    if (!p2p) throw new Error("採っていない");
    const wolfxAreas: PredictedArea[] = [
      { name: "上川地方北部", upper: "5-", lower: "4" },
      { name: "宗谷地方北部", upper: "4", lower: "3" },
    ];
    const both = mergeEew(
      p2p,
      r({ maxInt: "5+", areaInts: wolfxAreas }),
      "2026-11-29T00:00:11Z",
    );
    if (!both) throw new Error("変わっていない");
    // P2P の最大予測震度は警報の地域から出した近似なので、Wolfx の電文の値で置き換える。地域も Wolfx のもの
    expect(both.maxInt).toBe("5+");
    expect(both.areaInts).toEqual(wolfxAreas);
    expect(both.updatedAt).toBe("2026-11-29T00:00:11Z");
    // 同じ値をもう一度受けても、変わっていない (並びは中身で比べる)
    expect(
      mergeEew(
        both,
        r({ maxInt: "5+", areaInts: structuredClone(wolfxAreas) }),
        NOW,
      ),
    ).toBeNull();
    // あとから P2P が来ても、Wolfx の値を残す
    expect(
      mergeEew(
        both,
        r({
          source: "p2p",
          maxInt: "5-",
          areaInts: [{ name: "上川地方北部", upper: "5-", lower: "4" }],
        }),
        NOW,
      ),
    ).toBeNull();

    // Wolfx に最大予測震度だけがあって地域が無ければ、P2P の地域の並びは残す
    const onlyMax = mergeEew(p2p, r({ maxInt: "5+" }), NOW);
    expect(onlyMax?.maxInt).toBe("5+");
    expect(onlyMax?.areaInts).toEqual([
      { name: "上川地方北部", upper: "5-", lower: "4" },
    ]);

    // 予測震度の無い報を先に受けたら、後の報で埋める (変わったとして返す)
    const bare = mergeEew(undefined, r({ source: "wolfx" }), NOW);
    if (!bare) throw new Error("採っていない");
    const filled = mergeEew(
      bare,
      r({
        source: "p2p",
        maxInt: "5-",
        areaInts: [{ name: "上川地方北部", upper: "5-" }],
      }),
      NOW,
    );
    expect(filled?.maxInt).toBe("5-");
    expect(filled?.areaInts).toHaveLength(1);

    // AXIS の予報の電文は Wolfx と同じく電文の値なので、P2P の近似を置き換える。警報の電文 (地域は警報の地域だけ) は置き換えない
    const axisAreas: PredictedArea[] = [
      { name: "上川地方北部", upper: "5+", lower: "5-" },
      { name: "宗谷地方北部", upper: "4", lower: "3" },
    ];
    const axis = mergeEew(
      p2p,
      r({ source: "axis", maxInt: "5+", areaInts: axisAreas }),
      NOW,
    );
    expect(axis?.maxInt).toBe("5+");
    expect(axis?.areaInts).toEqual(axisAreas);
    const axisWarning = mergeEew(
      p2p,
      r({
        source: "axis",
        warningTelegram: true,
        kind: "warning",
        maxInt: "5+",
        areaInts: [{ name: "上川地方北部", upper: "5+", lower: "5-" }],
      }),
      NOW,
    );
    expect(axisWarning?.maxInt).toBe("5-");

    // Wolfx の最大予測震度だけを先に受けていたら、後の P2P の地域の並びでは埋めない (違う報の値を混ぜない)
    const wolfxMax = mergeEew(undefined, r({ maxInt: "5+" }), NOW);
    if (!wolfxMax) throw new Error("採っていない");
    expect(
      mergeEew(
        wolfxMax,
        r({
          source: "p2p",
          maxInt: "5-",
          areaInts: [{ name: "上川地方北部", upper: "5-" }],
        }),
        NOW,
      )?.areaInts,
    ).toBeUndefined();
  });
});
