import { describe, expect, test } from "bun:test";

import type {
  Eew,
  OfficeWarnings,
  Quake,
  Tsunami,
  Volcano,
  WarningOutlook,
  WeatherInfo,
} from "../../src/lib/model.ts";
import {
  detailBar,
  eewDetail,
  outlookDetail,
  quakeDetail,
  tsunamiDetail,
  volcanoDetail,
  warningDetail,
  weatherDetail,
} from "../../src/web/detail/index.ts";
import {
  grade,
  intensity,
  lgClass,
  volcanoLevel,
  warningLevel,
} from "../../src/web/parts/labels.ts";
import { tsunamiSummary } from "../../src/web/parts/tsunami-summary.ts";
import { root, signal } from "../../src/web/signal.ts";

import { useDom } from "./dom.ts";

useDom();

/** 持ち主の枠の中で描き、div に入れて返す */
function render(make: () => Node): { el: HTMLDivElement; stop: () => void } {
  const el = document.createElement("div");
  const stop = root((dispose) => {
    el.append(make());
    return dispose;
  });
  return { el, stop };
}

const ISSUED = "2026-12-20T01:00:00Z"; // 日本時間 10:00

const eew = (over: Partial<Eew> = {}): Eew => ({
  eventId: "e1",
  serial: 1,
  issuedAt: ISSUED,
  kind: "forecast",
  final: false,
  cancelled: false,
  status: "normal",
  assumed: false,
  hypocenter: { name: "石川県能登地方", lat: 37.5, lon: 137.2, depthKm: 10 },
  magnitude: 5.1,
  maxInt: "4",
  warnAreas: [],
  sources: ["wolfx"],
  updatedAt: ISSUED,
  ...over,
});

const tsunami = (over: Partial<Tsunami> = {}): Tsunami =>
  ({
    id: "t1",
    issuedAt: ISSUED,
    status: "normal",
    cancelled: false,
    ended: false,
    areas: [{ name: "石川県能登", grade: "warning" }],
    observations: [],
    sources: ["jma"],
    ...over,
  }) as unknown as Tsunami;

describe("ラベル", () => {
  test("震度は Svelte 版と同じ形 (地と字の色・title・読み上げの字)", () => {
    expect(intensity({ int: "5-", size: "sm" }).outerHTML).toBe(
      '<span class="int sm c-intensity" style="background: rgb(255 230 0); color: #000;" title="震度5弱"><span class="visually-hidden">震度</span>5弱</span>',
    );
    expect(intensity({ int: undefined }).outerHTML).toBe(
      '<span class="int none md c-intensity" title="震度の情報なし">—</span>',
    );
  });

  test("階級 0 は塗らずに「階級1未満」", () => {
    const el = lgClass({ lg: "0" });
    expect(el.className).toBe("lg none c-lg");
    expect(el.textContent).toBe("階級1未満");
  });

  test("火山の段が無ければ灰色、津波と警報は区分の名前", () => {
    expect(
      volcanoLevel({ level: undefined, label: "噴火速報" }).getAttribute(
        "style",
      ),
    ).toBe("background: rgb(200 200 203); color: #000;");
    expect(grade({ grade: "major" }).textContent).toBe("大津波警報");
    expect(warningLevel({ level: 4, label: "大雨警報" }).textContent).toBe(
      "大雨警報",
    );
  });
});

describe("津波の要約", () => {
  test("href があればリンク、無ければ節", () => {
    const a = tsunamiSummary({ tsunami: tsunami(), href: "/?tsunami=t1" });
    expect(a.tagName).toBe("A");
    expect(a.getAttribute("href")).toBe("/?tsunami=t1");
    expect(a.querySelector(".bold")?.textContent).toBe(
      "津波警報。ただちに避難してください",
    );
    expect(a.querySelector(".group")?.textContent).toBe("津波警報 石川県能登");
    expect(tsunamiSummary({ tsunami: tsunami() }).tagName).toBe("SECTION");
  });
});

describe("上の 1 行", () => {
  test("戻る先を追い、地図のボタンで onmap を呼ぶ", () => {
    const back = signal("/");
    let maps = 0;
    const { el } = render(() =>
      detailBar(() => ({ backHref: back.value, onmap: () => maps++ })),
    );
    const a = el.querySelector("a");
    expect(a?.getAttribute("href")).toBe("/");
    back.value = "/?day=2026-12-19";
    expect(a?.getAttribute("href")).toBe("/?day=2026-12-19");
    el.querySelector<HTMLButtonElement>(".to-map")?.click();
    expect(maps).toBe(1);
  });
});

describe("緊急地震速報", () => {
  test("いま出ている間は箱を同じ要素のまま、続報で中身と塗りを替える", () => {
    const e = signal(eew());
    let opened = 0;
    const { el, stop } = render(() =>
      eewDetail(() => ({ e: e.value, active: true, onkmoni: () => opened++ })),
    );
    const box = el.querySelector('[data-testid="eew-now"]');
    expect(box?.className).toBe("eew-now forecast");
    expect(box?.querySelector("h1")?.textContent).toBe("緊急地震速報 (予報)");
    e.value = eew({ serial: 2, kind: "warning", warnAreas: ["石川県能登"] });
    const again = el.querySelector('[data-testid="eew-now"]');
    expect(again).toBe(box);
    expect(again?.className).toBe("eew-now warning");
    expect(again?.querySelector("h1")?.textContent).toBe(
      "緊急地震速報 (警報) 強い揺れに警戒",
    );
    expect(again?.querySelector(".areas")?.textContent).toBe(
      "警報の地域 石川県能登",
    );
    el.querySelector<HTMLButtonElement>('[data-testid="eew-kmoni"]')?.click();
    expect(opened).toBe(1);
    stop();
  });

  test("いま出ていなければ見出しと事実、訓練は先頭に印", () => {
    const { el } = render(() =>
      eewDetail(() => ({
        e: eew({ status: "training", final: true }),
        onkmoni: () => {},
      })),
    );
    expect(el.querySelector('[data-testid="eew-now"]')).toBeNull();
    expect(el.querySelector("header h1")?.textContent).toBe(
      "緊急地震速報 (予報)",
    );
    expect(el.querySelector("header p")?.textContent).toContain(
      "第 1 報 (最終報)",
    );
    expect(el.querySelector('[data-testid="eew-drill"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="eew-fact-max"]')?.textContent).toBe(
      "4程度",
    );
  });
});

describe("地震", () => {
  const q = {
    id: "q1",
    eventId: "q1",
    status: "normal",
    originTime: ISSUED,
    hypocenter: { name: "石川県能登地方", lat: 37.5, lon: 137.2, depthKm: 10 },
    magnitude: 5.1,
    maxInt: "4",
    cancelled: false,
    provisional: true,
    comments: [],
    areas: [
      { name: "石川県能登", int: "4" },
      { name: "富山県東部", int: "3" },
      { name: "石川県加賀", int: "3" },
    ],
    stations: [{ name: "輪島市", int: "4" }],
    reports: [
      {
        source: "jma",
        code: "VXSE51",
        kind: "scale",
        infoType: "発表",
        reportedAt: "2026-12-20T01:01:00Z",
        cancelled: false,
      },
      {
        source: "jma",
        code: "VXSE53",
        kind: "detail",
        infoType: "訂正",
        reportedAt: "2026-12-20T01:05:00Z",
        cancelled: true,
      },
    ],
  } as unknown as Quake;

  test("震度ごとに束ね、発表された情報は新しい順", () => {
    const { el } = render(() =>
      quakeDetail(() => ({ q, unplaced: ["どこか"] })),
    );
    const dds = [...el.querySelectorAll(".ints dd")].map((d) => d.textContent);
    expect(dds).toEqual(["石川県能登", "富山県東部、石川県加賀", "輪島市"]);
    const items = [...el.querySelectorAll(".reports li")];
    expect(items[0]?.className).toBe("gone");
    expect(items[0]?.textContent).toContain("震源・震度に関する情報 (訂正)");
    expect(items[1]?.hasAttribute("class")).toBe(false);
    expect(el.textContent).toContain(
      "地図に出していない観測点 (1 点。位置の表にありません): どこか",
    );
    expect(el.querySelector(".tag.info")?.textContent).toBe(
      "速報 (気象庁の XML はまだ)",
    );
  });
});

describe("津波", () => {
  test("now が替わって予報が終われば、要約を「終わりました」に替える", () => {
    const now = signal(Date.parse(ISSUED) + 60_000);
    const t = tsunami({
      areas: [{ name: "石川県能登", grade: "forecast" }],
    } as Partial<Tsunami>);
    const { el } = render(() => tsunamiDetail(() => ({ t, now: now.value })));
    const h1 = el.querySelector("h1");
    expect(el.querySelector(".c-tsunami-summary")).not.toBeNull();
    now.value = Date.parse(ISSUED) + 7 * 24 * 3600_000;
    expect(el.querySelector(".c-tsunami-summary")).toBeNull();
    expect(el.textContent).toContain("この津波予報は終わりました。");
    expect(el.querySelector("h1")).toBe(h1);
  });
});

describe("火山", () => {
  test("噴火速報は段 5 の色で、見出しは「噴火速報」", () => {
    const v = {
      id: "v1",
      code: "VFVO56",
      title: "噴火速報",
      status: "normal",
      reportedAt: ISSUED,
      cancelled: false,
      volcanoes: [{ code: "506", name: "桜島", kind: "噴火速報" }],
      cities: [],
    } as unknown as Volcano;
    const { el } = render(() => volcanoDetail(() => ({ v })));
    expect(el.querySelector("h1")?.textContent).toBe("噴火速報");
    expect(
      el.querySelector(".volcano .level-label")?.getAttribute("style"),
    ).toContain("rgb(200 0 255)");
  });
});

const outlook = (date: string): WarningOutlook =>
  ({
    id: "VPFD61-170000",
    code: "VPFD61",
    office: { code: "170000", name: "石川県" },
    status: "normal",
    reportedAt: ISSUED,
    title: "石川県気象警報・注意報（警報級の可能性）",
    dates: [date],
    areas: [
      {
        code: "170010",
        name: "加賀",
        kinds: [{ name: "大雨", days: [{ date, rank: "中" }] }],
      },
      {
        code: "170020",
        name: "能登",
        kinds: [{ name: "波", days: [{ date, rank: "高" }] }],
      },
    ],
    updatedAt: ISSUED,
  }) as WarningOutlook;

describe("警報・注意報と早期注意情報", () => {
  test("種類ごとに対象の地域を並べ、早期注意情報があれば最後に出す", () => {
    const o = {
      office: { code: "170000", name: "石川県" },
      reportedAt: ISSUED,
      bosai: false,
      kinds: [
        {
          code: "03",
          name: "大雨警報",
          level: 4,
          areas: [{ name: "輪島市" }, { name: "珠洲市" }],
        },
      ],
      headlines: [],
    } as unknown as OfficeWarnings;
    const { el } = render(() =>
      warningDetail(() => ({ o, outlooks: [outlook("2026-12-20")], now: 0 })),
    );
    expect(el.querySelector("h1")?.textContent).toBe("石川県の警報・注意報");
    expect(el.querySelector(".kind .muted")?.textContent).toBe(
      "輪島市、珠洲市",
    );
    expect(el.querySelector(".c-outlook h2")?.textContent).toBe(
      "警報級の可能性 (早期注意情報)",
    );
  });

  test("警報の出ていない府県予報区は早期注意情報だけ", () => {
    const { el } = render(() =>
      outlookDetail(() => ({
        outlooks: [outlook("2026-12-20")],
        now: Date.parse(ISSUED),
      })),
    );
    expect(el.querySelector("h1")?.textContent).toBe("石川県の警報級の可能性");
    expect(el.querySelector("header p")?.textContent).toBe(
      "いま出ている警報・注意報はありません",
    );
  });

  test("住んでいる地域を先に、日は「今日」から", () => {
    const { el } = render(() =>
      outlookDetail(() => ({
        outlooks: [outlook("2026-12-21")],
        now: Date.parse(ISSUED),
        home: "170020",
      })),
    );
    expect(
      [...el.querySelectorAll(".facts dt")].map((d) => d.textContent),
    ).toEqual(["能登", "加賀"]);
    expect(el.querySelector(".day")?.textContent).toBe("明日 波 高");
  });
});

describe("気象の報と台風", () => {
  test("報が替わっても、同じ台風なら確率を読み直さない", async () => {
    const asked: string[] = [];
    const real = globalThis.fetch;
    globalThis.fetch = (async (u: string) => {
      asked.push(String(u));
      return new Response('{"probability":null}');
    }) as unknown as typeof fetch;
    try {
      const w0 = {
        id: "w1",
        kind: "typhoon",
        series: "TC2601",
        status: "normal",
        cancelled: false,
        reportedAt: ISSUED,
        title: "台風第1号",
        areas: [],
        typhoon: { nameKana: "タイフウ", className: "台風" },
        typhoonForecasts: [
          {
            hours: 24,
            time: ISSUED,
            pressureHpa: 980,
            maxWindMs: 30,
            circle: { axes: [{ km: 100 }] },
          },
        ],
      } as unknown as WeatherInfo;
      const w = signal(w0);
      const { el, stop } = render(() =>
        weatherDetail(() => ({
          w: w.value,
          now: Date.parse(ISSUED),
          home: null,
        })),
      );
      w.value = { ...w0, reportedAt: "2026-12-20T02:00:00Z" };
      await Promise.resolve();
      expect(asked).toEqual(["/api/typhoon-probability?series=TC2601"]);
      expect(
        el.querySelector('[data-testid="typhoon-forecasts"] td.num')
          ?.textContent,
      ).toBe("980");
      expect(
        el.querySelector('[data-testid="typhoon-probability"] p')?.textContent,
      ).toBe(
        "「通知」で住んでいる地域を選ぶと、その地域が暴風域に入る確率を出します。",
      );
      stop();
    } finally {
      globalThis.fetch = real;
    }
  });
});
