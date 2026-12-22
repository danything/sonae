import { describe, expect, test } from "bun:test";

import { DEFAULT_PREFS, normalizePrefs, type PushPrefs } from "#lib/push.ts";
import {
  decide,
  differences,
  type Memory,
  readMemory,
  readServer,
  type ServerShared,
  type Shared,
} from "#lib/sync.ts";

const home = (code: string, name: string, tsunami?: []) => ({
  code,
  name,
  quake: null,
  office: null,
  ichiji: null,
  ...(tsunami ? { tsunami } : {}),
});
const tokyo = home("1310100", "東京都千代田区");
const maebashi = home("1020100", "群馬県前橋市");
const shared = (
  over: Partial<PushPrefs> = {},
  only: Shared["only"] = null,
): Shared => ({
  prefs: normalizePrefs({ ...DEFAULT_PREFS, ...over }),
  only,
});
const server = (s: Shared): ServerShared => ({ ...s, rev: 1 });
const kind = (l: Shared, s: Shared | null, m: Memory | null = null) =>
  decide(l, s && server(s), m, "me", 1000).kind;

describe("初めてそろえる", () => {
  test("どちらも未設定なら待ち、端末だけなら作る", () => {
    expect(kind(shared(), null)).toBe("idle");
    expect(kind(shared({ home: tokyo }), null)).toBe("create");
    expect(kind(shared({}, "quake"), null)).toBe("create");
  });

  test("違えば聞く。地域・範囲・一覧の種類のどれでも", () => {
    expect(kind(shared({ home: tokyo }), shared({ home: maebashi }))).toBe(
      "ask",
    );
    // 地域を選んでいなくても、範囲を選んであるなら黙って替えない
    expect(kind(shared({ eew: "off" }), shared({ home: maebashi }))).toBe(
      "ask",
    );
    expect(kind(shared({}, "quake"), shared({}, "weather"))).toBe("ask");
  });

  test("端末が未設定なら、聞かずにサーバーの設定にする", () => {
    const d = decide(
      shared(),
      server(shared({ home: tokyo }, "quake")),
      null,
      "me",
      1000,
    );
    if (d.kind !== "synced") throw new Error(d.kind);
    expect(d.settings).toEqual(shared({ home: tokyo }, "quake"));
    expect(d.memory).toMatchObject({ who: "me", at: {}, attach: true });
  });

  test("同じなら聞かない。同じ市町村で津波予報区の有無だけが違うのも同じ", () => {
    expect(kind(shared({ home: tokyo }), shared({ home: tokyo }))).toBe(
      "synced",
    );
    expect(
      kind(
        shared({ home: tokyo }),
        shared({ home: home("1310100", "東京都千代田区", []) }),
      ),
    ).toBe("synced");
  });

  test("一覧の種類を端末だけが選んでいれば、それを送る", () => {
    const d = decide(
      shared({ home: tokyo }, "quake"),
      server(shared({ home: tokyo })),
      null,
      "me",
      1000,
    );
    if (d.kind !== "synced") throw new Error(d.kind);
    expect(d.settings.only).toBe("quake");
    expect(d.memory.at).toEqual({ only: 1000 });
  });
});

describe("そろえた後", () => {
  const base = shared({ home: tokyo });
  const joined = (at = {}): Memory => ({ who: "me", base, at });

  test("サーバーで替わったものにし、まだ送れていない項目だけは端末のものを残す", () => {
    const d = decide(
      shared({ home: tokyo, eew: "off" }),
      server(shared({ home: maebashi }, "quake")),
      joined({ scopes: 5 }),
      "me",
      1000,
    );
    if (d.kind !== "synced") throw new Error(d.kind);
    expect(d.settings).toEqual(shared({ home: maebashi, eew: "off" }, "quake"));
    expect(d.memory.at).toEqual({ scopes: 5 });
  });

  test("サーバーから消えたら、作り直さずにこの端末だけにする", () => {
    expect(kind(base, null, joined())).toBe("off");
    expect(kind(base, base, { who: "me", off: true })).toBe("off");
  });

  test("前の版に戻していた間に替えたもの (時刻の控えが無い) は、初めてと同じに聞く", () => {
    expect(kind(shared({ home: maebashi }), base, joined())).toBe("ask");
  });

  test("別の人がログインしたら、初めてと同じに扱う", () => {
    const other: Memory = { who: "you", base, at: { home: 1 } };
    expect(kind(base, shared({ home: maebashi }), other)).toBe("ask");
    expect(kind(base, null, { who: "you", off: true })).toBe("create");
  });
});

test("覚えた様子とサーバーの設定を読む。読めなければ初めてと同じ", () => {
  expect(readMemory(null)).toBeNull();
  expect(readMemory("{")).toBeNull();
  expect(readMemory('{"who":"me"}')).toBeNull();
  const m: Memory = {
    who: "me",
    base: shared({ home: tokyo }, "eew"),
    at: { home: 3 },
    attach: true,
  };
  expect(readMemory(JSON.stringify(m))).toEqual(m);
  expect(readServer(null)).toBeNull();
  // 知らない種類は「すべて」、前の形の段は読み替える
  expect(readServer({ prefs: { eew: "warning" }, only: "xx", rev: 2 })).toEqual(
    { ...shared(), rev: 2 },
  );
});

test("違う項目だけを並べる", () => {
  expect(
    differences(
      shared({ home: tokyo, quake: "nearby" }),
      shared({ quakeMin: "5-" }, "foreign"),
    ),
  ).toEqual([
    ["住んでいる地域", "東京都千代田区", "選んでいない"],
    [
      "地震",
      "住んでいる地域と現在地のものだけ (震度3以上)",
      "全国のものを知らせる (震度5弱以上)",
    ],
    ["一覧に出す種類", "すべて", "海外"],
  ]);
});
