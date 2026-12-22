import { expect, test } from "bun:test";

import {
  depthText,
  eewMaxIntLine,
  eewMaxIntText,
  jst,
  jstSeconds,
  jstTime,
  magnitudeText,
  predictedText,
  quakeName,
} from "#lib/format.ts";
import { type Tsunami, tsunamiTop } from "#lib/model.ts";

test("地震の名前: 震源が無ければ最初の地域で「など」、地域も無ければ調査中", () => {
  const h = { name: "島根県西部", lat: 35.2, lon: 132.6 };
  expect(quakeName({ hypocenter: h, areas: [] })).toBe("島根県西部");
  expect(quakeName({ areas: [{ name: "熊本県熊本地方", int: "3" }] })).toBe(
    "熊本県熊本地方 など",
  );
  expect(quakeName({ areas: [] })).toBe("震源は調査中");
});

test("一覧の時刻・深さ・M の書き方", () => {
  expect(jstTime("2026-11-13T15:03:45Z")).toBe("00:03");
  expect(jstTime(undefined)).toBe("—");
  expect(depthText({ name: "x", depthKm: 0 })).toBe("ごく浅い");
  expect(depthText({ name: "x" })).toBe("不明");
  expect(magnitudeText({ magnitude: 3.5 })).toBe("M3.5");
  expect(magnitudeText({ magnitude: 7 })).toBe("M7.0");
  expect(magnitudeText({ magnitudeText: "Ｍ不明" })).toBe("Ｍ不明");
  expect(
    magnitudeText({ magnitude: null, magnitudeText: "Ｍ８を超える巨大地震" }),
  ).toBe("Ｍ８を超える巨大地震");
});

test("津波のいちばん強い区分 (解除・なしだけなら none)", () => {
  const t = (...grades: Tsunami["areas"][number]["grade"][]) => ({
    areas: grades.map((grade) => ({ name: "", kindName: "", grade })),
  });
  expect(tsunamiTop(t("watch", "warning", "none"))).toBe("warning");
  expect(tsunamiTop(t("none"))).toBe("none");
});

test("受信の状態の時刻だけ秒まで出す (一覧の時刻は秒を出さない)", () => {
  const at = "2026-11-21T01:00:23Z";
  expect(jstSeconds(at)).toBe("11/21 10:00:23");
  expect(jst(at)).toBe("11/21 10:00");
  expect(jstSeconds(undefined)).toBe("—");
});

test("緊急地震速報の予測震度は気象庁の書き方: 「程度」「から」「程度以上」", () => {
  expect(predictedText({ upper: "5-" })).toBe("震度5弱程度");
  expect(predictedText({ upper: "5-", lower: "5-" })).toBe("震度5弱程度");
  expect(predictedText({ upper: "5-", lower: "4" })).toBe("震度4から5弱程度");
  expect(predictedText({ upper: "6+", over: true })).toBe("震度6強程度以上");
  expect(eewMaxIntText({ maxInt: "5-" })).toBe("5弱程度");
  expect(eewMaxIntText({ maxInt: "6-", maxIntOver: true })).toBe("6弱程度以上");
  expect(eewMaxIntText({})).toBe("");
  expect(eewMaxIntLine({ maxInt: "5+" })).toBe("最大予測震度 5強程度");
  expect(eewMaxIntLine({})).toBe("");
});
