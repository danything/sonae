/**
 * 画面に出す注意文と出典 (docs/design.md の 5 章「法と表示」)。文言を変えるときは設計書も直す
 */
import { KMONI_TERMS_URL, LMONI_URL } from "#lib/kmoni.ts";
import { VOLCAM_PAGE } from "#lib/map/cameras.ts";
import { GOOGLE_PRIVACY, YOUTUBE_TERMS } from "#lib/map/livecams.ts";
import { MSIL_DISCLAIMER, MSIL_SITE } from "#lib/map/marine.ts";
import { NOWC_PAGE, RASRF_PAGE } from "#lib/map/nowc.ts";
import { RAIN_PAGE } from "#lib/map/rain.ts";
import { RISK_PAGE } from "#lib/map/risk.ts";
import { MLIT_ROAD_DISASTER, ROAD_LINKS } from "#lib/map/roads.ts";
import { SNOW_PAGE } from "#lib/map/snow.ts";

export const NOTICE =
  "このアプリは気象庁の公式のものではありません。情報は遅れたり欠けたりすることがあります。身の安全に関わる判断は、気象庁・自治体・テレビやラジオの公式の情報を優先してください。";

/** 緊急地震速報の画面に足す注意文。どちらの情報源も非公式で無保証 */
export const EEW_NOTICE =
  "緊急地震速報は、Wolfx Project と P2P地震情報が中継したものを表示しています。どちらも気象庁の公式の配信ではなく、無保証です。遅れたり届かなかったりすることがあります。到達予測時刻は表示しません。";

/** AXIS のサイト (出典のリンク) */
export const AXIS_SITE = "https://axis.prioris.jp/";

/**
 * 家庭が AXIS のトークンを設定している間だけ (つながっていない間も)、緊急地震速報の注意文に足す文。
 * AXIS が実験のためのサービスであることと、届くこと・遅れないことの保証が無いことを、見る人に分かるように書く
 * (2026-11-30 にプリオリスから確かめた使い方の条件。docs/design.md の 5 章)
 */
export const AXIS_EEW_NOTICE =
  "この sonae は、AXIS (合同会社プリオリス) から受けた緊急地震速報も表示しています。AXIS は、災害・気象の情報を処理して伝える仕組みを試すための、実験のためのサービスです。届くことも、遅れずに届くことも保証されていません。";

/**
 * AXIS のトークンを設定している間、`AXIS_EEW_NOTICE` に続けて「出典と注意」に足す文。地震情報の電文 (`jmx-seismology`) は、
 * 気象庁のフィードより先に AXIS から届いたものを出す (docs/design.md の 2.1)
 */
export const AXIS_JMX_NOTICE =
  "震度速報、震源に関する情報、震源・震度に関する情報などの地震情報も、気象庁のフィードより先に AXIS から届いたときは、AXIS が中継した気象庁の電文を表示します。";

/** 予測震度の横に添える注意文 (`EEW_JMA_URL` へのリンクと並べる) */
export const EEW_INT_NOTE =
  "予測震度は気象庁の発表の値です。±1 程度の誤差があり、続報で変わることがあります。";

/** 気象庁の「緊急地震速報 (警報) 及び (予報) について」(予測震度の誤差と、伝え方の説明) */
export const EEW_JMA_URL =
  "https://www.jma.go.jp/jma/kishou/know/jishin/eew/shikumi/shousai.html";

/**
 * 「強震モニタ」の窓で、画像のすぐ下に出す注意文。強震モニタの利用条件が「お願い」として書く、色の変化に生活振動やノイズも
 * 含まれることと、気象庁の震度とは一致しないこと (docs/design.md 1 章の「入れない」)
 */
export const KMONI_NOTE =
  "色の変化には、地震のほか生活振動やノイズも含まれます。気象庁が発表する震度とは一致しません。";

/** 出典の文の 1 片。URL を持つ片は、窓でその URL へのリンクにする (字はそのまま出す) */
type CreditPart = string | { text: string; href: string };

/** 出典の 1 項目: 何の出典か (見出し) と、規約の例のとおりの文 */
export interface Credit {
  label: string;
  parts: CreditPart[];
}

const JMA_FEED = "https://xml.kishou.go.jp/xmlpull.html";
const JMA_GIS = "https://www.data.jma.go.jp/developer/gis.html";
const JMA_STATIONS = "https://www.jma.go.jp/jma/kishou/know/jishin/intens-st/";
const JMA_TEC = "https://xml.kishou.go.jp/tec_material.html";
const GSI_TILES = "https://maps.gsi.go.jp/development/ichiran.html";
const GSI_SHELTERS = "https://www.gsi.go.jp/bousaichiri/hinanbasho.html";
const GSI_AFM = "https://www.gsi.go.jp/bousaichiri/active_fault.html";
const GSI_VECTOR = "https://github.com/gsi-cyberjapan/optimal_bvmap";
const GSI_MAPS = "https://maps.gsi.go.jp/";
const GIBS = "https://nasa-gibs.github.io/gibs-api-docs/";
const CSIS_GEOCODE = "https://geocode.csis.u-tokyo.ac.jp/";
const EXPTECH = "https://exptech.dev";
const PB2002 = "https://github.com/fraxen/tectonicplates";
const ODC_BY = "https://opendatacommons.org/licenses/by/1-0/";
const DISAPORTAL =
  "https://disaportal.gsi.go.jp/hazardmap/copyright/opendata.html";
const JSHIS_SITE = "https://www.j-shis.bosai.go.jp/";
const BOSAI_WARNING_PAGE = "https://www.jma.go.jp/bosai/warning/";
const BOSAI_INFORMATION_PAGE = "https://www.jma.go.jp/bosai/information/";
const BOSAI_TSUNAMI_PAGE =
  "https://www.jma.go.jp/bosai/map.html#contents=tsunami";
const BOSAI_VOLCANO_PAGE = "https://www.jma.go.jp/bosai/volcano/";

/** 気象庁ホームページの JSON (気象 XML・地震火山 XML の予備) から受けた報の、詳しい内容に添える文 */
export const BOSAI_NOTE =
  "気象庁 XML が取れなかった間に、気象庁ホームページの JSON から受けた情報です (気象庁 XML の予備)。気象庁 XML の同じ報が届いたら、そちらに置き換えます。";
const JSHIS_Z_RULES =
  "https://www.j-shis.bosai.go.jp/map/JSHIS2/data/DOC/DataFileRule/Z-RULES.pdf";

/**
 * 出典。「出典と注意」の窓にいつも全部出す。文は各機関の規約の例に合わせる (docs/design.md の 5 章):
 * 気象庁は「出典：気象庁ホームページ（URL）」と「気象庁「名称」（URL）を加工して作成」、国土地理院は
 * 「国土地理院」または「地理院タイル」と地理院タイル一覧へのリンク・加工したものは「地理院タイルに○○を追記して掲載」、
 * ハザードマップポータルサイトは「出典：「ハザードマップポータルサイト」」と「「ハザードマップポータルサイト」を加工して作成」
 */
export const CREDITS: Credit[] = [
  {
    label: "地震・津波・火山・気象の情報",
    parts: [
      "出典：気象庁ホームページ（",
      { text: JMA_FEED, href: JMA_FEED },
      "）。気象庁「防災情報XML」を加工して作成。編集の責任は sonae の運営者にあります。sonae は気象庁の発表を中継するだけで、予報や警報を自分で出しません",
    ],
  },
  {
    label: "区域の面と境界",
    parts: [
      "気象庁「予報区等GISデータ」（",
      { text: JMA_GIS, href: JMA_GIS },
      "）を加工して作成",
    ],
  },
  {
    label: "震度観測点の位置",
    parts: [
      "気象庁「震度観測点」（",
      { text: JMA_STATIONS, href: JMA_STATIONS },
      "）と、気象庁「地震火山関連コード表」（",
      { text: JMA_TEC, href: JMA_TEC },
      "）を加工して作成。コード表の観測点のコード・名前と、震度観測点の一覧の緯度・経度を、名前で結び付けています。結び付かない観測点の一部は、気象庁ホームページの地震情報で観測点のコードを確かめて補っています。位置が分からない観測点は地図に出しません。観測点の間の震度を補ったり、観測点の無い所の震度を推し量ったりはしていません",
    ],
  },
  {
    label: "火山の位置・国際津波関連情報",
    parts: [
      "気象庁「活火山の一覧」（",
      {
        text: "https://www.jma.go.jp/bosai/volcano/",
        href: "https://www.jma.go.jp/bosai/volcano/",
      },
      "）・気象庁「北西太平洋津波情報」（",
      {
        text: "https://www.jma.go.jp/bosai/",
        href: "https://www.jma.go.jp/bosai/",
      },
      "）を加工して作成",
    ],
  },
  {
    label: "火山の監視カメラ",
    parts: [
      "出典：気象庁ホームページ（",
      { text: VOLCAM_PAGE, href: VOLCAM_PAGE },
      "）。気象庁「監視カメラ画像」のカメラの位置を加工して作成 (地図の印)。画像は、印を押したときに sonae のサーバーが気象庁ホームページから取って中継し、そのまま出します (10 分だけ覚えて家の中の端末で使い回し、保存も配布もしません)。火山の防災は、気象庁の噴火警報などの情報と、地元の自治体のお知らせや指示に従ってください",
    ],
  },
  {
    label: "YouTube のライブカメラ",
    parts: [
      "出典： 国土交通省九州地方整備局 Youtube・杉並区河川ライブカメラ Youtube・東京都港湾局提供 (伊豆・小笠原諸島港湾ライブカメラ)。印を押したときに、ブラウザが YouTube の埋め込みのプレーヤー (プライバシー強化モード) を読み、配信元のライブ配信をそのまま再生します。sonae は映像を保存も配布もしません。見る人は YouTube の利用規約（",
      { text: YOUTUBE_TERMS, href: YOUTUBE_TERMS },
      "）に従います。プレーヤーを読むと、YouTube (Google) が Cookie などで情報を集めることがあります（Google のプライバシーポリシー: ",
      { text: GOOGLE_PRIVACY, href: GOOGLE_PRIVACY },
      "）。参考の映像で、遅れたり止まったりします",
    ],
  },
  {
    label: "雨雲",
    parts: [
      "出典：気象庁ホームページ（",
      { text: RAIN_PAGE, href: RAIN_PAGE },
      "）。気象庁「高解像度降水ナウキャスト」を加工して作成 (透かして地図に重ねて表示)。地図の右下で「雨雲 (いま)」か「雨雲 (いま→予測)」を選んだときに、観測から作ったいまの降水強度を重ねます。高解像度降水ナウキャストの 1 時間先までの予測は出さず、sonae が先の雨を予想することもしません。タイルは、sonae のサーバーが気象庁ホームページから取って中継します (色も値も変えません)",
    ],
  },
  {
    label: "今後の雨",
    parts: [
      "出典：気象庁ホームページ（",
      { text: RASRF_PAGE, href: RASRF_PAGE },
      "）。気象庁「降水短時間予報」(今後の雨) の 1 時間降水量を加工して作成 (透かして地図に重ねて表示)。地図の右下で「今後の雨 (予測)」か「雨雲 (いま→予測)」(3 時間先まで) を選んだときに、気象庁の予測を色も値も変えずに重ねます。sonae が先の雨を予想することはしません。タイルは、sonae のサーバーが気象庁ホームページから取って中継します (色も値も変えません)",
    ],
  },
  {
    label: "今後の雪",
    parts: [
      "出典：気象庁ホームページ（",
      { text: SNOW_PAGE, href: SNOW_PAGE },
      "）。気象庁「今後の雪（降雪短時間予報）」を加工して作成 (積雪の深さと、3〜72 時間の降雪量。透かして地図に重ねて表示)。地図の右下で選んだときに、気象庁の解析と 6 時間先までの予測を色も値も変えずに重ねます。sonae が先の雪を予想することはしません。気象庁は冬の間だけ配信するので、配信の無い時期は「重ねる」の選択肢に「今後の雪」を出しません。タイルは、sonae のサーバーが気象庁ホームページから取って中継します (色も値も変えません)",
    ],
  },
  {
    label: "雷・竜巻・線状降水帯",
    parts: [
      "出典：気象庁ホームページ（",
      { text: NOWC_PAGE, href: NOWC_PAGE },
      "）。気象庁「雷ナウキャスト」「竜巻発生確度ナウキャスト」と線状降水帯の雨域を加工して作成 (透かして地図に重ねて表示)。雷と竜巻は地図の右下で選んだときに、線状降水帯の雨域は気象庁が解析している間だけ、いまの解析を重ねます。タイルと雨域は、sonae のサーバーが気象庁ホームページから取って中継します",
    ],
  },
  {
    label: "キキクル",
    parts: [
      "出典：気象庁ホームページ（",
      { text: RISK_PAGE, href: RISK_PAGE },
      "）。気象庁「キキクル（危険度分布）」の土砂キキクル・大雨キキクル・浸水キキクル・洪水キキクルを加工して作成 (透かして地図に重ねて表示)。地図の右下で選んだときに、気象庁が判定した危険度の色をそのまま重ねます (洪水は川の線と指定河川の洪水予報の区間)。sonae が危険度を判定し直したり、色を変えたりはしません。タイルと川の線は、sonae のサーバーが気象庁ホームページから取って中継します",
    ],
  },
  {
    label: "地図",
    parts: [
      "出典：国土地理院（",
      { text: "地理院タイル", href: GSI_TILES },
      "・",
      { text: "国土地理院最適化ベクトルタイル", href: GSI_VECTOR },
      "）。地理院タイルに震度・警報等の区域・避難場所・ハザード情報等を追記して掲載。国土地理院最適化ベクトルタイルを加工して作成",
    ],
  },
  {
    label: "写真",
    parts: [
      "地理院タイル「写真」(シームレス空中写真。国土地理院。ズーム 9 から)・Landsat8画像（GSI, TSIC, GEO Grid/AIST）・Landsat8画像（courtesy of the U.S. Geological Survey）・海底地形（GEBCO）・GRUS画像（© Axelspace）",
    ],
  },
  {
    // NASA Earth Observatory の依頼 (Blue Marble を使う人は「NASA Earth Observatory」と書く) と、GIBS の謝辞の文のまま
    label: "引いたときの衛星画像",
    parts: [
      "Blue Marble: Next Generation (2004 年 8 月、陰影つき。NASA Earth Observatory。日本全体を見るような引いた縮尺 (ズーム 8 まで) で写真の代わりに出します)。We acknowledge the use of imagery provided by services from NASA's ",
      { text: "Global Imagery Browse Services (GIBS)", href: GIBS },
      ", part of NASA's Earth Science Data and Information System (ESDIS).",
    ],
  },
  {
    label: "活断層",
    parts: [
      "地理院タイル「活断層図（都市圏活断層図）」(国土地理院。地図の右下の「重ねる」の見出し「地震の備え」で「活断層」を選んだときに重ねます)。調査者は図ごとに異なり、国土地理院の「",
      { text: "活断層図（都市圏活断層図）について", href: GSI_AFM },
      "」の各図に明記されています (例: 岡田篤正・廣内大助・松多信尚・宮内崇裕(2017):1:25,000都市圏活断層図「中津川」，国土地理院．)",
    ],
  },
  {
    // ODC Attribution License 1.0 の 4.3 の文のまま (データの名前と、ライセンスへのリンク)
    label: "プレート境界",
    parts: [
      "Contains information from ",
      { text: "PB2002", href: PB2002 },
      " (Bird, 2003; Hugo Ahlenius, Nordpil) which is made available under the ",
      { text: "ODC Attribution License", href: ODC_BY },
      "。2003 年の研究の模型の線で、どの機関の公式の線でもありません。簡略化して表示しています",
    ],
  },
  {
    label: "場所の検索",
    parts: [
      "市町村は気象庁の予報区等 GIS データから作った手元の表で探します。住所・地名は「",
      { text: "地理院地図", href: GSI_MAPS },
      "の地名検索APIを利用」して、sonae のサーバーの中継を通して問い合わせます (住所は「",
      { text: "CSISシンプルジオコーディング実験", href: CSIS_GEOCODE },
      "（街区レベル位置参照情報）」による)。検索結果は sonae で加工しています (市町村と重なるものを除き、数を絞って並べています)。送るのは打った文字だけで、sonae のサーバーは打った文字を覚えず、記録にも残しません",
    ],
  },
  {
    label: "指定緊急避難場所・指定避難所",
    parts: [
      "出典：国土地理院「",
      { text: "指定緊急避難場所・指定避難所データ", href: GSI_SHELTERS },
      "」(指定緊急避難場所・指定避難所 (一般)・指定避難所 (福祉))。最新でない場合や載っていない場合があるので、最新の状況は市町村で確かめてください",
    ],
  },
  {
    label: "ハザードマップ",
    parts: [
      "出典：「",
      { text: "ハザードマップポータルサイト", href: DISAPORTAL },
      "」。「ハザードマップポータルサイト」を加工して作成 (透かして重ねて表示)。元のデータ: 洪水浸水想定区域（想定最大規模）・浸水継続時間（想定最大規模）・家屋倒壊等氾濫想定区域は国土交通省各地方整備局等・都道府県、内水（雨水出水）浸水想定区域は市町村（流域下水道、一部事務組合を含む）、高潮浸水想定区域は都道府県、土砂災害警戒区域は国土数値情報（土砂災害警戒区域）をもとに国土地理院が加工、津波浸水想定は都道府県",
    ],
  },
  {
    // J-SHIS 利用規約の 4 条 (出典元が J-SHIS であることを明示する。地震動予測地図データを転載したらその旨を書く)
    label: "地震の揺れの確率・地盤の揺れやすさ",
    parts: [
      "出典：防災科学技術研究所「",
      { text: "J-SHIS 地震ハザードステーション", href: JSHIS_SITE },
      "」の WMS の地図画像 (確率論的地震動予測地図 2024 年版の「30 年間で震度 6 弱以上となる確率」(平均ケース・全ての地震)・表層地盤 V4 の「地盤増幅率」)。地図の右下で選んだときに、ブラウザから J-SHIS へ直接読みに行き、透かして地図に重ねます。sonae は地図画像を保存も配布もしません。表層地盤のデータの参考文献は J-SHIS の「",
      { text: "表層地盤データ記述ファイル規約", href: JSHIS_Z_RULES },
      "」にあります",
    ],
  },
  {
    // 強震モニタの利用条件 (出典を書く。複製したものの転載・改変・送信・再配布はお断り。色から値を取り出した情報の公開は控える)。
    // 画像はブラウザが防災科研から直接読み、そのまま出すだけ (docs/design.md 1 章の「入れない」)
    label: "強震モニタ (リアルタイム震度)",
    parts: [
      "出典：防災科学技術研究所「",
      // 強震モニタ本体は HTTP だけなので、出典のリンクは HTTPS の説明のページ (利用条件もここ) にする
      { text: "強震モニタ", href: KMONI_TERMS_URL },
      "」「",
      { text: "長周期地震動モニタ", href: LMONI_URL },
      "」(K-NET・KiK-net)。「強震モニタ」の窓か地図の左下の小さな枠を出している間だけ、ブラウザが長周期地震動モニタから地表のリアルタイム震度の画像を直接読み、公式のページと同じく背景の地図と凡例に重ねて、そのまま出します。sonae のサーバーは画像を取得も保存も配布もせず、色から値を読み取ることもしません。",
      KMONI_NOTE,
    ],
  },
  {
    // 海しる API 利用規約の 5 条の文 (文のまま) と、出典の書き方「出典：海洋状況表示システム（URL）」
    label: "海底地殻変動観測点・海域火山・海上保安部署・潮汐推算",
    parts: [
      "出典：海洋状況表示システム（",
      { text: MSIL_SITE, href: MSIL_SITE },
      "）。海しるの「海底地殻変動観測点」「海域火山DB」「海上保安部署等」「潮汐推算」を加工して作成 (点の属性を選んで並べ、表示用に整えています。点はサーバーが 1 日 1 回取ります。潮汐推算の値は地点を押したときにサーバーが取り、満潮・干潮の時刻と高さを値の並びから読み取って 1 日の図にしています)。潮汐推算は月と太陽の動きから計算した推算の潮位で、津波や高潮の観測ではありません。航海には海上保安庁の「潮汐表」を使ってください。",
      `${MSIL_DISCLAIMER}。`,
      "海しるの API のキーがあるサーバーでだけ出します",
    ],
  },
  {
    // 公共データ利用規約 1.0 の出典の書き方 (出典と、加工したこと)
    label: "災害時の通行止め・通れた道 (目安)",
    parts: [
      "出典：国土交通省「",
      { text: "通れるマップ", href: MLIT_ROAD_DISASTER },
      "」(災害ごとのページ。道路規制情報・ETC2.0速度データ)。国土交通省のデータを加工して作成 (全面通行止めで解除されていない区間と、平均速度の区分を選んで表示)。国土交通省 道路局のページで見つけた災害 (と、サーバーの管理者が登録した URL) の分を出します。ここに無くても通れるとは限りません",
    ],
  },
  {
    // 有料か転載が禁じられているので、データは取らずにリンクだけを置く (docs/design.md の 2.12)
    label: "渋滞・通行規制 (外のサイト)",
    parts: ROAD_LINKS.flatMap((l, i) => [
      ...(i > 0 ? ["・"] : []),
      { text: l.text, href: l.href },
    ]).concat(["。sonae には取り込んでいません"]),
  },
  {
    label: "緊急地震速報",
    parts: ["Wolfx Project・P2P地震情報"],
  },
  {
    label: "地震情報・津波予報の速報",
    parts: ["P2P地震情報"],
  },
  {
    label: "地震情報の速報 (P2P地震情報の予備)",
    parts: ["Wolfx Project"],
  },
  {
    // 中身は気象庁の情報なので、Wolfx の規約の五条で気象庁の条件 (出典と、加工したこと) に従う
    label: "津波予報の速報 (P2P地震情報の予備)",
    parts: [
      "Wolfx Project が中継した気象庁の情報。気象庁「防災情報XML」の津波警報・注意報・予報を加工して作成 (予報区の種類・第 1 波の時刻・予想の高さの文だけを使い、Wolfx が独自に決めた状態は使いません)。気象庁 XML が届いたら、そちらに置き換えます",
    ],
  },
  {
    // 中身は気象庁の情報なので、Wolfx の規約の五条で気象庁の条件 (出典と、加工したこと) に従う
    label: "南海トラフ地震臨時情報など (気象庁 XML の予備)",
    parts: [
      "Wolfx Project が中継した気象庁の情報。気象庁「防災情報XML」の南海トラフ地震臨時情報・南海トラフ地震関連解説情報・北海道・三陸沖後発地震注意情報を加工して作成。気象庁 XML の同じ報が届いたら、そちらに置き換えます",
    ],
  },
  {
    // 気象 XML のフィードが取れない間だけ取る (docs/design.md の 2.8 の「予備」)
    label: "気象警報・注意報と気象防災速報 (気象庁 XML の予備)",
    parts: [
      "出典：気象庁ホームページ（",
      { text: BOSAI_WARNING_PAGE, href: BOSAI_WARNING_PAGE },
      "・",
      { text: BOSAI_INFORMATION_PAGE, href: BOSAI_INFORMATION_PAGE },
      "）。気象庁 XML (気象) が取れない間だけ、気象庁ホームページの「気象警報・注意報」「気象情報」の JSON を加工して作成 (種類のコードに、電文と同じ種類の名前を当てています)。気象庁 XML の同じ報が届いたら、そちらに置き換えます",
    ],
  },
  {
    // 地震火山の XML のフィードが取れない間だけ取る (docs/design.md の 2.1 の「予備の源」)
    label: "津波と噴火警報・噴火速報 (気象庁 XML の予備)",
    parts: [
      "出典：気象庁ホームページ（",
      { text: BOSAI_TSUNAMI_PAGE, href: BOSAI_TSUNAMI_PAGE },
      "・",
      { text: BOSAI_VOLCANO_PAGE, href: BOSAI_VOLCANO_PAGE },
      "）。気象庁 XML (地震火山) が取れない間だけ、気象庁ホームページの「津波警報・注意報・予報」「噴火警報・予報」「噴火速報」の JSON を加工して作成 (電文の形に組み直して読んでいます)。気象庁 XML の同じ報が届いたら、そちらに置き換えます",
    ],
  },
  {
    label: "海外の地震",
    parts: [
      "Earthquake data courtesy of the U.S. Geological Survey・EMSC-CSEM SeismicPortal, ",
      {
        text: "https://www.seismicportal.eu",
        href: "https://www.seismicportal.eu",
      },
      " (CC BY 4.0、M4.5 以上を選んで表示)",
    ],
  },
  {
    label: "ニュージーランドの地震",
    parts: [
      "We acknowledge the New Zealand GeoNet programme and its sponsors NHC, Earth Sciences NZ, LINZ, NEMA and MBIE for providing data (CC BY 3.0 NZ)",
    ],
  },
  {
    label: "台湾付近の地震",
    parts: ["交通部中央氣象署 (政府資料開放授權條款 第 1 版)"],
  },
  {
    // ExpTech の授權頁 (https://exptech.dev/docs/api/start/license/) の RTS の書き方のまま。続けて日本語で断る
    label: "台湾の観測点の揺れ",
    parts: [
      "資料來源：ExpTech Studio TREM（",
      { text: "exptech.dev", href: EXPTECH },
      "）・非商業使用・非官方資訊，以中央氣象署發布為準。ExpTech の観測網 TREM-net の観測点の、いまの揺れ (計測震度) を地図の点の色で出しています。中央氣象署の発表ではない非公式の値で、遅れたり誤ったりすることがあります。中央氣象署の発表を優先してください。sonae はこの値を地図に出すだけで、一覧・音・読み上げ・通知では知らせません。避難などの判断の唯一の根拠にしないでください",
    ],
  },
  {
    // 出典の書き方は Wolfx に確かめた (2026-11-17)
    label: "有志の観測点の揺れ",
    parts: [
      {
        text: "Wolfx Project (SeisJS)",
        href: "https://seis.wolfx.jp/",
      },
      "。SeisJS に参加している有志の観測点が計算した、いまの揺れ (計測震度) を地図の点の色で出しています。気象庁や各国の機関の発表ではない非公式の値で、遅れたり誤ったりすることがあります。公式の発表を優先してください。sonae はこの値を地図に出すだけで、一覧・音・読み上げ・通知では知らせません",
    ],
  },
  {
    label: "太平洋の津波の参考情報",
    parts: [
      "NOAA/NWS Pacific Tsunami Warning Center (PTWC)。米国の政府の情報で、気象庁の発表ではありません",
    ],
  },
];

/** 出典の文の字だけ (テストで文を照らす) */
export const creditText = (c: Credit) =>
  `${c.label}: ${c.parts.map((p) => (typeof p === "string" ? p : p.text)).join("")}`;

/** 一覧の下に出す短い出典 (全文は「出典と注意」の窓。地図の隅は `mapCredit`) */
export const SHORT_CREDIT = "出典: 気象庁ホームページ・国土地理院 ほか";

/**
 * 地図の隅に、いつも見えるように出す短い出典 (国土地理院の出典の記載
 * https://www.gsi.go.jp/LAW/2930-meizi.html の「表示されている間は、常に見えるように」)。
 * ハザードマップ・地震の備えの図がいまのズームで重なっているとき (`hazard` はその出典の名前。ハザードマップポータルサイト・
 * 都市圏活断層図・J-SHIS (防災科研)。重なっていなければ空) と、GRUS 画像の範囲 (沖ノ鳥島のあたり) を映しているときはそれも足す。
 * 台湾の観測点 (TREM-RTS) を映しているとき (`trem`) は、ExpTech の出典と非商用・非公式の旨を足す
 * (ExpTech の 2026-11-29 の返事の条件「地図等の画面に出典と、非商業利用・非公式情報 (中央氣象署の発表が基準) の旨」。docs/design.md の 2.9)。
 * 有志の観測点 (Wolfx SeisJS) を映しているとき (`seis`) は「Wolfx Project (SeisJS)・非公式」を足す (Wolfx の 2026-11-17 の返事の出典。2.10)。
 * どの出典を隅に出し、どれを「出典と注意」の窓だけにするかは docs/map.md の「出典の出し方」
 */
export function mapCredit(opts: {
  hazard: string;
  grus: boolean;
  trem?: boolean;
  seis?: boolean;
}): string {
  const parts = ["国土地理院", "気象庁"];
  if (opts.hazard) parts.push(opts.hazard);
  if (opts.grus) parts.push("GRUS画像（© Axelspace）");
  // 有志の観測点も非公式の値なので、TREM と同じく「ほか」の後ろに分けて出す
  const tail = [
    ...(opts.trem ? [TREM_MAP_CREDIT] : []),
    ...(opts.seis ? [SEIS_MAP_CREDIT] : []),
  ];
  const base = `出典: ${parts.join("・")} ほか`;
  return tail.length ? `${base} ／ ${tail.join(" ／ ")}` : base;
}

/** 地図の隅に足す TREM-RTS の出典 (授權頁の書き方を日本語にしたもの。全文は CREDITS) */
export const TREM_MAP_CREDIT =
  "ExpTech Studio TREM (exptech.dev)・非商用・非公式 (中央氣象署の発表が基準)";

/** 地図の隅に足す Wolfx SeisJS の出典 (Wolfx から返事をもらった書き方。全文は CREDITS) */
export const SEIS_MAP_CREDIT = "Wolfx Project (SeisJS)・非公式";

/**
 * 見ている範囲 [西, 南, 東, 北] に、観測点 [経度, 緯度] が 1 つでも入っているか。
 * 台湾の観測点 (TREM-RTS)・有志の観測点 (Wolfx SeisJS) を映しているときだけ、地図の隅に出典を足すのに使う
 */
export const showsStations = (
  [w, s, e, n]: [number, number, number, number],
  stations: readonly (readonly [number, number])[],
) => stations.some(([x, y]) => x >= w && x <= e && y >= s && y <= n);

/**
 * GRUS 画像の範囲 (地理院タイル一覧の「写真」の備考: 北緯 20°24′28″〜20°27′21″、東経 136°03′58″〜136°08′25″)
 * [西, 南, 東, 北]
 */
const GRUS_BOX: [number, number, number, number] = [
  136 + 3 / 60 + 58 / 3600,
  20 + 24 / 60 + 28 / 3600,
  136 + 8 / 60 + 25 / 3600,
  20 + 27 / 60 + 21 / 3600,
];

/**
 * GRUS 画像を含む写真のタイルを映しているか。GRUS 画像は「写真」(ズーム 14〜18 のシームレス空中写真) の一部なので、
 * そのタイルを読み始める少し手前 (ズーム 13) から、見ている範囲 [西, 南, 東, 北] が GRUS 画像の範囲にかかるときだけ
 */
export const showsGrus = (
  [w, s, e, n]: [number, number, number, number],
  zoom: number,
) =>
  zoom >= 13 &&
  w <= GRUS_BOX[2] &&
  e >= GRUS_BOX[0] &&
  s <= GRUS_BOX[3] &&
  n >= GRUS_BOX[1];
