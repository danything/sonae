import { describe, expect, test } from "bun:test";

import { parseP2p } from "#lib/server/sources/p2p-json.ts";
import {
  parseWolfx,
  parseWolfxEqlist,
  parseWolfxSpecialEq,
  parseWolfxTsunami,
  wolfxShindo,
} from "#lib/server/sources/wolfx-json.ts";

import { json } from "./helpers.ts";

describe("P2P地震情報 (仕様書の例)", () => {
  test("551 地震情報: 震源・M・観測点、日本時間の時刻", () => {
    const [item] = parseP2p(json("p2p/spec-551.json"));
    if (item?.type !== "quake") throw new Error("quake ではない");
    expect(item.eventId).toBeUndefined();
    expect(item.report).toMatchObject({
      kind: "detail",
      source: "p2p",
      reportedAt: "2019-08-26T20:57:00+09:00",
      originTime: "2019-08-26T20:53:00+09:00",
      hypocenter: { name: "宮古島近海", lat: 24.4, lon: 125.2, depthKm: 50 },
      magnitude: 4,
      maxInt: "1",
    });
    expect(item.report.stations).toHaveLength(2);
    expect(item.report.areas).toHaveLength(0);
    expect(item.report.comments).toEqual([
      "この地震による津波の心配はありません。",
    ]);
  });

  test("551: 震源が無いときの -200・-1 は無いものとして扱う", () => {
    const v = json("p2p/spec-551.json");
    const eq = v.earthquake as Record<string, unknown>;
    eq.hypocenter = {
      name: "",
      latitude: -200,
      longitude: -200,
      depth: -1,
      magnitude: -1,
    };
    eq.maxScale = 45;
    (v.issue as Record<string, unknown>).type = "ScalePrompt";
    v.points = [
      { addr: "沖縄本島地方", isArea: true, pref: "沖縄県", scale: 46 },
    ];
    const [item] = parseP2p(v);
    if (item?.type !== "quake") throw new Error("quake ではない");
    expect(item.report.kind).toBe("scale");
    expect(item.report.hypocenter).toBeUndefined();
    expect(item.report.magnitude).toBeUndefined();
    expect(item.report.areas).toEqual([
      { name: "沖縄本島地方", pref: "沖縄県", int: "5-?" },
    ]);
  });

  test("552 津波予報: 区分と到達予想", () => {
    const [item] = parseP2p(json("p2p/spec-552.json"));
    if (item?.type !== "tsunami") throw new Error("tsunami ではない");
    expect(item.report.areas).toEqual([
      {
        name: "福島県",
        grade: "warning",
        kindName: "津波警報",
        immediate: true,
        arrivalTime: undefined,
        condition: "津波到達中と推測",
        maxHeightText: "３ｍ",
      },
      {
        name: "青森県太平洋沿岸",
        grade: "watch",
        kindName: "津波注意報",
        immediate: undefined,
        arrivalTime: "2019-06-18T22:40:00+09:00",
        condition: undefined,
        maxHeightText: "１ｍ",
      },
    ]);
  });

  test("552 の解除 (cancelled) は空の予報区", () => {
    const [item] = parseP2p({ ...json("p2p/spec-552.json"), cancelled: true });
    if (item?.type !== "tsunami") throw new Error("tsunami ではない");
    expect(item.report.areas).toEqual([]);
  });

  test("556 緊急地震速報 (警報): 予測震度を持ち、到達予測時刻は持たない", () => {
    const [item] = parseP2p(json("p2p/spec-556.json"));
    if (item?.type !== "eew") throw new Error("eew ではない");
    expect(item.report).toEqual({
      source: "p2p",
      eventId: "20220811005302",
      serial: 1,
      issuedAt: "2022-08-11T00:53:24+09:00",
      kind: "warning",
      final: false,
      cancelled: false,
      status: "normal",
      assumed: false,
      originTime: "2022-08-11T00:53:00+09:00",
      hypocenter: { name: "宗谷地方北部", lat: 44.9, lon: 142.1, depthKm: 10 },
      magnitude: 5.5,
      warnAreas: ["上川地方北部"],
      // scaleFrom・scaleTo がどちらも 45 (震度5弱)。556 に最大予測震度の項目は無く、地域の上限の一番大きいもの
      maxInt: "5-",
      areaInts: [{ name: "上川地方北部", upper: "5-" }],
    });
    expect(JSON.stringify(item.report)).not.toContain("arrival");
  });

  test("556 の予測震度: 下限と上限、99 は「〜程度以上」、-1 (不明)・0 (震度0) は読まない", () => {
    const v = json("p2p/spec-556.json");
    const area = (name: string, scaleFrom: number, scaleTo: number) => ({
      pref: "北海道道北",
      name,
      scaleFrom,
      scaleTo,
      kindCode: "10",
      arrivalTime: null,
    });
    const [item] = parseP2p({
      ...v,
      areas: [
        area("宗谷地方北部", 40, 45),
        area("上川地方北部", 55, 99),
        area("留萌地方中北部", -1, 50),
        area("網走地方", 45, -1),
        area("上川地方中部", 0, 0),
      ],
    });
    if (item?.type !== "eew") throw new Error("eew ではない");
    expect(item.report.areaInts).toEqual([
      { name: "宗谷地方北部", upper: "5-", lower: "4" },
      { name: "上川地方北部", upper: "6-", over: true },
      { name: "留萌地方中北部", upper: "5+" },
    ]);
    // 一番強いのは「6弱程度以上」
    expect(item.report.maxInt).toBe("6-");
    expect(item.report.maxIntOver).toBe(true);
    // 地域の名前は、予測震度が読めなくても警報の地域に入れる (通知の判定は今までどおり)
    expect(item.report.warnAreas).toHaveLength(5);
  });

  test("556 に地域が無ければ予測震度も無い", () => {
    const [item] = parseP2p({ ...json("p2p/spec-556.json"), areas: [] });
    if (item?.type !== "eew") throw new Error("eew ではない");
    expect(item.report.maxInt).toBeUndefined();
    expect(item.report.areaInts).toBeUndefined();
  });

  test("556 の仮定震源要素は M と深さを持たない", () => {
    const v = json("p2p/spec-556.json");
    const earthquake = {
      ...(v.earthquake as Record<string, unknown>),
      condition: "仮定震源要素",
    };
    const [item] = parseP2p({ ...v, earthquake });
    if (item?.type !== "eew") throw new Error("eew ではない");
    expect(item.report.assumed).toBe(true);
    expect(item.report.magnitude).toBeUndefined();
    expect(item.report.hypocenter?.depthKm).toBeUndefined();
    expect(item.report.hypocenter?.name).toBe("宗谷地方北部");
  });

  test("556 の test は試験として扱う", () => {
    const [item] = parseP2p({ ...json("p2p/spec-556.json"), test: true });
    expect(item?.type === "eew" && item.report.status).toBe("test");
  });

  test("扱わない code は捨てる", () => {
    expect(parseP2p({ id: "x", code: 561, area: 250 })).toEqual([]);
    expect(parseP2p({ id: "x", code: 554, type: "Full" })).toEqual([]);
  });
});

describe("Wolfx (作った JSON)", () => {
  test("heartbeat", () => {
    expect(parseWolfx(json("wolfx/made-heartbeat.json"))).toEqual({
      type: "heartbeat",
    });
  });

  test("予報: 最大予測震度を持ち、原文は持たない", () => {
    const m = parseWolfx(json("wolfx/made-forecast.json"));
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.key).toBe("20220811005302-1");
    expect(m.report).toMatchObject({
      kind: "forecast",
      serial: 1,
      issuedAt: "2022-08-11T00:53:20+09:00",
      magnitude: 5.3,
      warnAreas: [],
      status: "normal",
      maxInt: "4",
    });
    // WarnArea が空なので地域ごとの予測震度は無い
    expect(m.report.areaInts).toBeUndefined();
    const text = JSON.stringify(m.report);
    expect(text).not.toContain("OriginalText");
    expect(text).not.toContain("MaxIntensity");
  });

  test("警報: 警報の地域を warnAreas に、予報の地域も含めた全部を areas に、予測震度を areaInts に取る", () => {
    const m = parseWolfx(json("wolfx/made-warning.json"));
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.report.kind).toBe("warning");
    expect(m.report.warnAreas).toEqual(["上川地方北部"]);
    // 予報の地域も取る (通知の「住んでいる地域と現在地」に使う)
    expect(m.report.areas).toEqual(["上川地方北部", "宗谷地方北部"]);
    expect(m.report.maxInt).toBe("5-");
    expect(m.report.maxIntOver).toBeUndefined();
    // Shindo1 が上限、Shindo2 が下限
    expect(m.report.areaInts).toEqual([
      { name: "上川地方北部", upper: "5-", lower: "4" },
      { name: "宗谷地方北部", upper: "4", lower: "3" },
    ]);
    // 到達予測時刻 (Time・Arrive) は持たない
    const text = JSON.stringify(m.report);
    expect(text).not.toContain("005324");
    expect(text).not.toContain("未到達");
  });

  test("予測震度: 「不明」は読まない、上限と下限が同じなら下限を持たない、「以上」は over", () => {
    const m = parseWolfx({
      ...json("wolfx/made-warning.json"),
      MaxIntensity: "６強以上",
      WarnArea: [
        { Chiiki: "A", Shindo1: "6強以上", Shindo2: "6強", Type: "警報" },
        { Chiiki: "B", Shindo1: "5弱", Shindo2: "5弱", Type: "警報" },
        { Chiiki: "C", Shindo1: "4", Shindo2: "不明", Type: "予報" },
        { Chiiki: "D", Shindo1: "不明", Shindo2: "不明", Type: "予報" },
      ],
    });
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.report.maxInt).toBe("6+");
    expect(m.report.maxIntOver).toBe(true);
    expect(m.report.areaInts).toEqual([
      { name: "A", upper: "6+", over: true },
      { name: "B", upper: "5-" },
      { name: "C", upper: "4" },
    ]);
    expect(m.report.areas).toEqual(["A", "B", "C", "D"]);
    const unknown = parseWolfx({
      ...json("wolfx/made-forecast.json"),
      MaxIntensity: "不明",
    });
    if (unknown.type !== "eew") throw new Error("eew ではない");
    expect(unknown.report.maxInt).toBeUndefined();
  });

  test("英語の文書の古い書き方 (Warning・Forecast) も読む", () => {
    const warning = json("wolfx/made-warning.json");
    const m = parseWolfx({
      ...warning,
      WarnArea: (warning.WarnArea as Record<string, unknown>[]).map((a) => ({
        ...a,
        Type: a.Type === "警報" ? "Warning" : "Forecast",
      })),
    });
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.report.warnAreas).toEqual(["上川地方北部"]);
    expect(m.report.areas).toEqual(["上川地方北部", "宗谷地方北部"]);
  });

  test("予報の地域: WarnArea の予報の地域も取る", () => {
    const m = parseWolfx({
      ...json("wolfx/made-forecast.json"),
      WarnArea: [
        {
          Chiiki: "宗谷地方北部",
          Shindo1: "4",
          Shindo2: "3",
          Type: "予報",
        },
      ],
    });
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.report.warnAreas).toEqual([]);
    expect(m.report.areas).toEqual(["宗谷地方北部"]);
  });

  test("レベル法は仮定震源とし、M (0) と深さ (10 km) を持たない", () => {
    const m = parseWolfx({
      ...json("wolfx/made-forecast.json"),
      CodeType: "最大予測震度のみの緊急地震速報",
      Hypocenter: "九州地方",
      Magnitude: 0,
      Magunitude: 0,
      Depth: 10,
      isAssumption: false,
    });
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.report.assumed).toBe(true);
    expect(m.report.magnitude).toBeUndefined();
    expect(m.report.hypocenter).toMatchObject({ name: "九州地方" });
    expect(m.report.hypocenter?.depthKm).toBeUndefined();
  });

  test("仮定震源要素の M (1.0) と深さ (10 km) は持たない。M が 0 (値が無い) のときも", () => {
    const base = json("wolfx/made-forecast.json");
    for (const over of [
      { isAssumption: true, Magnitude: 1.0, Magunitude: 1.0 },
      { Magnitude: 0, Magunitude: 0 },
    ]) {
      const m = parseWolfx({ ...base, ...over });
      if (m.type !== "eew") throw new Error("eew ではない");
      expect(m.report.magnitude).toBeUndefined();
      expect(m.report.hypocenter?.depthKm).toBeUndefined();
    }
    // ふつうの速報は M と深さを持つ
    const m = parseWolfx(base);
    expect(m.type === "eew" && m.report.magnitude).toBe(5.3);
    expect(m.type === "eew" && m.report.hypocenter?.depthKm).toBe(10);
  });

  test("訓練と取消", () => {
    const m = parseWolfx({
      ...json("wolfx/made-warning.json"),
      isTraining: true,
      isCancel: true,
    });
    if (m.type !== "eew") throw new Error("eew ではない");
    expect(m.report.status).toBe("training");
    expect(m.report.cancelled).toBe(true);
    expect(m.key).toBe("20220811005302-2-cancel");
  });

  test("ほかのチャンネルの電文は捨てる", () => {
    expect(parseWolfx({ type: "sc_eew", ID: 1 }).type).toBe("unknown");
  });
});

describe("Wolfx の地震情報の一覧 (作った JSON)", () => {
  const AT = "2008-06-14T08:55:00.000Z";

  test("古い順に、震源・M・最大震度・付加文を読む。報の時刻は受けた時刻", () => {
    const [scale, detail] = parseWolfxEqlist(
      json("wolfx/made-eqlist.json"),
      AT,
    );
    expect(detail?.item).toEqual({
      type: "quake",
      eventId: "20080614084350",
      status: "normal",
      report: {
        kind: "detail",
        source: "wolfx",
        infoType: "発表",
        reportedAt: AT,
        originTime: "2008-06-14T08:43:00+09:00",
        hypocenter: {
          name: "岩手県内陸南部",
          lat: 39,
          lon: 140.9,
          depthKm: 10,
        },
        magnitude: 7,
        maxInt: "6+",
        areas: [],
        stations: [],
        comments: ["この地震による津波の心配はありません。"],
      },
    });
    // 震度速報: 震源も M も無い
    expect(scale?.item.report).toMatchObject({
      kind: "scale",
      maxInt: "3",
      comments: [],
    });
    expect(scale?.item.report.hypocenter).toBeUndefined();
    expect(scale?.item.report.magnitude).toBeUndefined();
  });

  test("鍵は中身が同じなら同じ、続報で中身が変われば別", () => {
    const v = json("wolfx/made-eqlist.json");
    const a = parseWolfxEqlist(v, AT).map((x) => x.key);
    const b = parseWolfxEqlist(v, "2008-06-14T09:00:00.000Z").map((x) => x.key);
    expect(b).toEqual(a);
    const no1 = { ...(v.No1 as object), magnitude: "7.2" };
    const c = parseWolfxEqlist({ ...v, No1: no1 }, AT).map((x) => x.key);
    expect(c[0]).toBe(a[0] as string);
    expect(c[1]).not.toBe(a[1] as string);
    expect(a[1]).toStartWith("eqlist-20080614084350-");
  });

  test("震度の書き方の揺れ (5弱・５－・6強) を気象庁の書き方にする", () => {
    expect(wolfxShindo("5弱")).toBe("5-");
    expect(wolfxShindo("５－")).toBe("5-");
    expect(wolfxShindo("6強")).toBe("6+");
    expect(wolfxShindo("5+")).toBe("5+");
    expect(wolfxShindo("不明")).toBeUndefined();
    expect(wolfxShindo("")).toBeUndefined();
  });

  test("時刻の読めない行は捨てる", () => {
    expect(
      parseWolfxEqlist({ type: "jma_eqlist", No1: { Title: "震度速報" } }, AT),
    ).toEqual([]);
  });
});

describe("Wolfx の南海トラフ地震臨時情報など (作った JSON)", () => {
  test("種別ごとの報をお知らせにする。id は気象庁 XML と同じ形。ほかの種別は捨てる", () => {
    const got = parseWolfxSpecialEq(json("wolfx/made-special-eq.json"));
    expect(got.map((g) => g.item.advisory.id)).toEqual([
      "VYSE50-20200512162000",
      "VYSE52-20200511170000",
    ]);
    expect(got[0]?.item.advisory).toMatchObject({
      code: "VYSE50",
      source: "wolfx",
      title: "南海トラフ地震臨時情報（調査中）",
      serialName: "調査中",
      status: "normal",
      infoType: "発表",
      reportedAt: "2020-05-12T07:20:00.000Z",
      headline: "",
    });
    expect(got[1]?.item.advisory).toMatchObject({
      serialName: "定例解説",
      next: "次の定例の発表は●月●日の予定です。",
    });
    // 参考解説 (appendices) は読まない
    expect(JSON.stringify(got)).not.toContain("（参考）");
  });

  test("訂正・取消と、表題に訓練とある報", () => {
    const v = json("wolfx/made-special-eq.json");
    const [r] = v.reports as Record<string, unknown>[];
    const one = (over: Record<string, unknown>) =>
      parseWolfxSpecialEq({ reports: [{ ...r, ...over }] })[0];
    const cancelled = one({
      status: "cancelled",
      notice: "先ほどの情報を取り消します。",
    });
    expect(cancelled?.item.advisory.infoType).toBe("取消");
    expect(cancelled?.item.advisory.text).toEndWith(
      "先ほどの情報を取り消します。",
    );
    expect(cancelled?.key).not.toBe(one({})?.key);
    expect(one({ status: "corrected" })?.item.advisory.infoType).toBe("訂正");
    expect(
      one({ title: "南海トラフ地震臨時情報（訓練）" })?.item.advisory.status,
    ).toBe("training");
    // 時刻の読めない報は捨てる
    expect(one({ time: null })).toBeUndefined();
  });
});

describe("Wolfx の津波 (作った JSON)", () => {
  test("予報区の公式の分類と高さの文だけを読む。Wolfx 独自の値は読まない", () => {
    const [t] = parseWolfxTsunami(json("wolfx/made-tsunami.json"));
    expect(t?.item.report).toMatchObject({
      code: "VTSE41",
      source: "wolfx",
      eventIds: ["20110311144640"],
      status: "normal",
      infoType: "発表",
      reportedAt: "2011-03-11T05:49:00.000Z",
      observations: [],
    });
    expect(t?.item.report.areas).toEqual([
      {
        code: "210",
        name: "岩手県",
        grade: "major",
        kindName: "大津波警報：発表",
        immediate: undefined,
        arrivalTime: undefined,
        condition: "津波到達中と推測",
        maxHeightText: "巨大",
      },
      {
        code: "220",
        name: "宮城県",
        grade: "major",
        kindName: "大津波警報：発表",
        immediate: undefined,
        arrivalTime: "2011-03-11T06:00:00.000Z",
        condition: undefined,
        maxHeightText: "巨大",
      },
      {
        code: "101",
        name: "北海道太平洋沿岸中部",
        grade: "warning",
        kindName: "津波警報",
        immediate: undefined,
        arrivalTime: "2011-03-11T06:30:00.000Z",
        condition: undefined,
        maxHeightText: "高い",
      },
      {
        code: "100",
        name: "北海道太平洋沿岸東部",
        grade: "watch",
        kindName: "津波注意報",
        immediate: undefined,
        arrivalTime: "2011-03-11T06:30:00.000Z",
        condition: undefined,
        maxHeightText: undefined,
      },
    ]);
    const text = JSON.stringify(t);
    for (const s of [
      "trusted",
      "validUntil",
      "lastKnown",
      "読まない",
      "expired",
    ])
      expect(text).not.toContain(s);
  });

  test("Wolfx の状態 (status・trusted・validUntil) が変わっても、報と予報区が同じなら同じ鍵", () => {
    const v = json("wolfx/made-tsunami.json");
    const a = parseWolfxTsunami(v)[0];
    const b = parseWolfxTsunami({
      ...v,
      status: "unknown",
      trusted: false,
      validUntil: "2011-03-11T05:52:29.000Z",
      md5: "other",
    })[0];
    expect(b?.key).toBe(a?.key);
    expect(b?.item).toEqual(a?.item);
  });

  test("予報区の空の発表 (有効期限の過ぎた報) は捨て、取消は予報区を空にして読む", () => {
    const v = json("wolfx/made-tsunami.json");
    expect(parseWolfxTsunami({ ...v, status: "expired", areas: [] })).toEqual(
      [],
    );
    const report = v.report as Record<string, unknown>;
    const [c] = parseWolfxTsunami({
      ...v,
      report: {
        ...report,
        status: "cancelled",
        time: "2011-03-11T05:55:00.000Z",
      },
      areas: [],
    });
    expect(c?.item.report.infoType).toBe("取消");
    expect(c?.item.report.areas).toEqual([]);
    // VTSE41 でない報と、報の無いものは捨てる
    expect(
      parseWolfxTsunami({ ...v, report: { ...report, product: "VTSE51" } }),
    ).toEqual([]);
    expect(
      parseWolfxTsunami({ status: "uninitialized", report: null, areas: [] }),
    ).toEqual([]);
  });

  test("知らないコードは level の名前で分け、表題に訓練とあれば訓練", () => {
    const v = json("wolfx/made-tsunami.json");
    const [t] = parseWolfxTsunami({
      ...v,
      report: { ...(v.report as object), title: "津波予報（訓練）" },
      areas: [
        {
          code: "100",
          name: "北海道太平洋沿岸東部",
          level: "forecast",
          kind: "99",
        },
      ],
    });
    expect(t?.item.report.status).toBe("training");
    expect(t?.item.report.areas?.[0]).toMatchObject({
      grade: "forecast",
      kindName: "津波予報",
    });
  });
});
