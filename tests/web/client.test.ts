import { afterEach, expect, test } from "bun:test";

import type { Home } from "#lib/push.ts";

import { clientUrl, nameOutlooks } from "../../src/web/page/client.ts";
import { alerter } from "../../src/web/state/alerter.ts";

import { useDom } from "./dom.ts";

useDom();

const place = (code: string, name: string, label?: string): Home => ({
  code,
  name,
  quake: null,
  office: `${code.slice(0, 2)}0000`,
  ichiji: `${code.slice(0, 2)}0010`,
  ...(label ? { label } : {}),
});
const before = alerter.prefs;
afterEach(() => {
  alerter.prefs = before;
});

test("地域はコードだけを送り、付けた名前は画面で当てる", () => {
  alerter.prefs = {
    ...before,
    home: place("1310100", "東京都千代田区"),
    places: [place("3920100", "高知県高知市", "実家")],
  };
  const q = clientUrl(new URL("http://localhost/")).searchParams;
  expect(q.get("home")).toBe("1310100,130000,130010");
  expect(q.getAll("place")).toEqual(["3920100,390000,390010"]);

  const line = (key: string, label: string) => ({ key, label });
  expect(
    nameOutlooks([
      line("130000,130010", "住んでいる地域の警報級の可能性"),
      line("390000,390010", "登録した地域の警報級の可能性"),
    ])?.map((o) => o.label),
  ).toEqual([
    "住んでいる地域の警報級の可能性",
    "実家 (高知県高知市)の警報級の可能性",
  ]);
});
