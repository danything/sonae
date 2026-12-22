import { expect, test } from "bun:test";

import {
  CREDITS,
  creditText,
  mapCredit,
  SEIS_MAP_CREDIT,
  showsGrus,
  showsStations,
  TREM_MAP_CREDIT,
} from "#lib/notice.ts";

const all = CREDITS.map(creditText).join("\n");
const links = CREDITS.flatMap((c) =>
  c.parts.flatMap((p) => (typeof p === "string" ? [] : [p.href])),
);

test("出典: 各機関が規約で例に挙げる文言", () => {
  // 気象庁ホームページの利用規約
  expect(all).toContain("出典：気象庁ホームページ（https://");
  expect(all).toContain("気象庁「予報区等GISデータ」（");
  expect(all).toMatch(/）を加工して作成/);
  // 国土地理院: 「国土地理院」「地理院タイル」と一覧へのリンク、追記して掲載
  expect(all).toContain("出典：国土地理院");
  expect(all).toContain("地理院タイルに");
  expect(all).toContain("を追記して掲載");
  expect(links).toContain("https://maps.gsi.go.jp/development/ichiran.html");
  // 写真の備考 (GRUS) と都市圏活断層図の調査者
  expect(all).toContain("GRUS画像（© Axelspace）");
  expect(all).toContain("調査者");
  // ハザードマップポータルサイトの出典の記載方法
  expect(all).toContain("出典：「ハザードマップポータルサイト」");
  expect(all).toContain("「ハザードマップポータルサイト」を加工して作成");
  // 引いたときの Blue Marble: NASA Earth Observatory が求める出典の文と GIBS の謝辞の文
  expect(all).toContain("NASA Earth Observatory");
  expect(all).toContain(
    "We acknowledge the use of imagery provided by services from NASA's Global Imagery Browse Services (GIBS), part of NASA's Earth Science Data and Information System (ESDIS).",
  );
  // 写真の 8 以下 (世界衛星モザイク) は出さないので、その出典も書かない
  expect(all).not.toContain("世界衛星モザイク");
  // USGS・EMSC
  expect(all).toContain("courtesy of the U.S. Geological Survey");
  expect(all).toContain(
    "EMSC-CSEM SeismicPortal, https://www.seismicportal.eu",
  );
});

test("出典のリンクはどれも https", () => {
  for (const h of links) expect(h).toStartWith("https://");
});

test("地図の隅の短い出典: 映している層に合わせる", () => {
  expect(mapCredit({ hazard: "", grus: false })).toBe(
    "出典: 国土地理院・気象庁 ほか",
  );
  expect(
    mapCredit({ hazard: "ハザードマップポータルサイト", grus: true }),
  ).toBe(
    "出典: 国土地理院・気象庁・ハザードマップポータルサイト・GRUS画像（© Axelspace） ほか",
  );
  // 活断層図は、選んで映しているときだけ足す
  expect(mapCredit({ hazard: "都市圏活断層図", grus: false })).toBe(
    "出典: 国土地理院・気象庁・都市圏活断層図 ほか",
  );
});

test("地図の隅の短い出典: 台湾の観測点 (TREM-RTS) を映しているときは ExpTech の出典と非商用・非公式の旨", () => {
  // ExpTech が 2026-11-29 の返事で示した条件: 地図の画面に出典と、非商業利用・非公式情報 (中央氣象署の発表が基準) の旨
  expect(mapCredit({ hazard: "", grus: false, trem: true })).toBe(
    `出典: 国土地理院・気象庁 ほか ／ ${TREM_MAP_CREDIT}`,
  );
  expect(TREM_MAP_CREDIT).toContain("ExpTech");
  expect(TREM_MAP_CREDIT).toContain("非商用");
  expect(TREM_MAP_CREDIT).toContain("非公式");
  expect(TREM_MAP_CREDIT).toContain("中央氣象署");
  const taipei: [number, number] = [121.5, 25.03];
  // 台湾を含む範囲 (日本全体を引いたところ)
  expect(showsStations([118, 20, 154, 46], [taipei])).toBe(true);
  // 本州だけ
  expect(showsStations([139.7, 35.6, 139.8, 35.7], [taipei])).toBe(false);
  // 観測点の表がまだ届いていない
  expect(showsStations([118, 20, 154, 46], [])).toBe(false);
});

test("地図の隅の短い出典: 有志の観測点 (Wolfx SeisJS) を映しているときは Wolfx の出典", () => {
  // Wolfx が 2026-11-17 の返事で示した出典「Wolfx Project (SeisJS)」
  expect(SEIS_MAP_CREDIT).toContain("Wolfx Project (SeisJS)");
  expect(mapCredit({ hazard: "", grus: false, seis: true })).toBe(
    `出典: 国土地理院・気象庁 ほか ／ ${SEIS_MAP_CREDIT}`,
  );
  // 両方を映しているときは TREM が先
  expect(mapCredit({ hazard: "", grus: false, trem: true, seis: true })).toBe(
    `出典: 国土地理院・気象庁 ほか ／ ${TREM_MAP_CREDIT} ／ ${SEIS_MAP_CREDIT}`,
  );
});

test("GRUS 画像の範囲 (沖ノ鳥島のあたり) を映しているか", () => {
  // 沖ノ鳥島に寄せたところ (写真のタイル)
  expect(showsGrus([136.07, 20.42, 136.09, 20.43], 15)).toBe(true);
  // 日本全体は範囲を含むが、写真のタイル (ズーム 14〜) ではなく Blue Marble
  expect(showsGrus([122, 20, 154, 46], 4)).toBe(false);
  // 寄せていても本州だけ
  expect(showsGrus([139.7, 35.6, 139.8, 35.7], 15)).toBe(false);
});

test("出典: プレート境界は ODC Attribution License の 4.3 の文とライセンスへのリンク", () => {
  expect(all).toContain(
    "プレート境界: Contains information from PB2002 (Bird, 2003; Hugo Ahlenius, Nordpil) which is made available under the ODC Attribution License",
  );
  expect(links).toContain("https://opendatacommons.org/licenses/by/1-0/");
  // 研究の模型で、公式の線ではないことも添える
  expect(all).toContain("公式の線でもありません");
});

test("出典の全文は、サーバーが描く「出典と注意」の窓と同じ", async () => {
  const cshtml = await Bun.file("src/Sonae/Slices/About.cshtml").text();
  const plain = (s: string) => s.replaceAll(/\s+/g, "");
  const shown = plain(
    cshtml
      // 公開モードでだけ替える文は、家族用のほうを比べる
      .replaceAll(
        /@if \(full\) \{<text>(.*?)<\/text>\}( else \{.*?<\/text>\})?/g,
        "$1",
      )
      .replaceAll(/@\(full \? "(.*?)" : ""\)/g, "$1")
      .replaceAll(/@\*[\s\S]*?\*@|<[^>]*>/g, "")
      .replaceAll("&amp;", "&"),
  );
  for (const c of CREDITS) expect(shown).toContain(plain(creditText(c)));
});
