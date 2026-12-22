import { expect, test } from "bun:test";

import { frameCaption } from "#lib/map/cameras.ts";
import { relayIdOf, relayInTrouble, relayNote } from "#lib/relay-view.ts";
import type { RelayStatus } from "#lib/relay.ts";

// 時刻は日本の時刻で出る (2026-11-28T01:05:00Z は 11/28 10:05)
const at = (hm: string) => `2026-11-28T${hm}:00.000Z`;

test("地図の注は、取れていない源だけに、いつまでに取ったものかを書く", () => {
  const ok: RelayStatus = { id: "jmatile", state: "ok", lastOkAt: at("01:00") };
  expect(relayInTrouble(ok)).toBe(false);
  expect(relayNote(ok)).toBeUndefined();
  expect(relayNote({ id: "jmatile", state: "idle" })).toBeUndefined();
  expect(
    relayNote({
      id: "jmatile",
      state: "failing",
      since: at("01:05"),
      lastOkAt: at("01:00"),
      staleAt: at("01:06"),
    }),
  ).toBe(
    "気象庁から新しい雨雲などの図を取れていません (11/28 10:05 から)。出しているのは 11/28 10:00 までに取ったものです",
  );
  expect(
    relayNote({
      id: "gsi-vector",
      state: "blocked",
      since: at("01:05"),
    }),
  ).toBe(
    "混んでいるため、国土地理院から新しい地図の下地を取れていません (11/28 10:05 から)。出せるものがありません",
  );
  // 古いものを 1 つも返していなければ、出しているとは言わない
  expect(
    relayNote({
      id: "jmatile",
      state: "failing",
      since: at("01:05"),
      lastOkAt: at("01:00"),
    }),
  ).toBe(
    "気象庁から新しい雨雲などの図を取れていません (11/28 10:05 から)。覚えていない所は出せません (最後に取れたのは 11/28 10:00)",
  );
});

test("層のタイルの URL から中継の源を引く", () => {
  expect(
    relayIdOf("https://s.example/relay/jmatile/nowc/a/{z}/{x}/{y}.png"),
  ).toBe("jmatile");
  expect(
    relayIdOf(
      "pmtiles://https://s.example/relay/gsi-vector/optimal_bvmap-v1/optimal_bvmap-v1.pmtiles",
    ),
  ).toBe("gsi-vector");
  expect(relayIdOf("/relay/jshis/pshm/Y2024?SERVICE=WMS")).toBe("jshis");
  expect(relayIdOf("https://www.youtube.com/embed/x")).toBeUndefined();
  expect(relayIdOf("/relay/unknown/a.png")).toBeUndefined();
});

test("火山カメラの説明: 気象庁から新しいページを取れていなければ、いまの様子ではないことがあると書く", () => {
  const frame = {
    url: "/relay/volcam/camera/315_820081B0/20261128100000.jpg",
    takenAt: at("01:00"),
  };
  const now = Date.parse(at("01:05"));
  expect(frameCaption(frame, now)).toBe("11/28 10:00 の画像");
  expect(frameCaption(frame, now, { fetchedAt: Date.parse(at("01:02")) })).toBe(
    "11/28 10:00 の画像。気象庁から新しい画像を取れていないため、いまの様子ではないことがあります (11/28 10:02 に取ったページから)",
  );
  expect(frameCaption(frame, now, {})).toBe(
    "11/28 10:00 の画像。気象庁から新しい画像を取れていないため、いまの様子ではないことがあります",
  );
});
