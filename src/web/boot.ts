/**
 * サーバーが本文に埋め込んだ最初のデータ (`<script type="application/json" id="boot">`) を読む。
 * 中身は `PageData` (src/Sonae/PageRoutes.cs)。選び直しと取り直しは `/api/page?<同じ query>` が同じ形で返す (`fetchPage`)
 */
import type {
  Advisory,
  Eew,
  ForeignQuake,
  LiftedOffice,
  LongPeriod,
  Quake,
  Tsunami,
  Volcano,
  WeatherInfo,
} from "#lib/model.ts";

import type { Values } from "./bind.ts";
import type { Snapshot } from "./state/live.ts";

export interface User {
  subject: string;
  name: string;
}

/** 公開モードの切り替え (管理画面で替える。src/Sonae/Admin/SiteControls.cs の SiteView)。rev は替わるたびに増える */
export interface Site {
  rev: number;
  /** お知らせの帯の文 */
  notice: string | null;
  /** 緊急地震速報を出すか */
  eew: boolean;
  /** 通知を送るか (no-eew は緊急地震速報だけ送らない) */
  push: "on" | "no-eew" | "off";
}

/** 画面のデータ (ログインした人・いまの姿と、URL で選んだもの) */
export interface PageData {
  user: User | null;
  snapshot: Snapshot;
  training: boolean;
  eewHistory: Eew[];
  quake: Quake | null;
  longPeriod: LongPeriod | null;
  tsunami: Tsunami | null;
  volcano: Volcano | null;
  advisory: Advisory | null;
  liftedOffice: LiftedOffice | null;
  weatherInfo: WeatherInfo | null;
  foreign: ForeignQuake | null;
  eew: Eew | null;
  /** 公開モードの切り替え (家族用には無い) */
  site?: Site;
  /** 画面の値 (`view=1` で読んだときだけ)。字は整形済みで、bind.ts で Razor が描いた入れ物を埋める */
  view?: PageView;
  /** 詳しい内容の HTML (`view=1` で読んだときだけ。Razor の Slices/Detail が描く) */
  detail?: string;
}

/** 画面の値 (src/Sonae/Views.cs の PageView と同じ形) */
export interface PageView extends Values {
  /** 日ごとの箱 (見出しの id・label と、その日の行の並び rows) */
  timeline: Values[];
  /** 種類ごとの数と、すべて (all) */
  counts: Record<string, number>;
  // ---- 一覧の列 (Views.List.cs・Slices/List.cshtml) ----
  /** 一覧の箱の aria-label (選んでいれば「詳しい内容」) */
  paneLabel: string;
  /** 何も選んでいない (一覧を出す) なら true */
  listing?: true;
  /** 「出典と注意」を開くリンク */
  aboutHref: string;
  /** 登録した地域の警報級の可能性 (key・label・text・href)。無ければ無い */
  outlooks?: Values[];
  /** 種類で絞るチップ (key・label・count・pressed・testid) */
  chips: Values[];
  /** 一覧の先頭に貼るもの (tpl: eew・tsunami・special・volcano・info)。無ければ無い */
  pinned?: Values[];
  /** スマホの形の dock に、何も選んでいないときに貼るもの (pinFirst) */
  dockPin?: { href: string; label: string; red?: true };
  /** 一覧が空なら true と、そのときの文 */
  empty?: true;
  emptyTitle?: string;
  emptyNote?: string;
  // ---- ヘッダー・dock・下のタブ・「出典と注意」(Views.Header.cs) ----
  /** 初めのタブ (選んだもので開いたら list) */
  tab?: "map" | "list";
  /** 情報源か中継が取れていない (SSE が切れているかは TS が足す) */
  trouble?: true;
  /** 一覧の先頭の、受けられていない情報源の 1 行 (文全体) */
  receiveGapLine?: string;
  /**
   * 受信の状態の行 (data-list="statusRows"。tpl が relay は中継の源、none は「受信を開始していません」)。
   * 画面への配信の行 (sseText・sseClass) と読み上げの声の出典 (voiceCredit) は TS が足す
   */
  statusRows?: Values[];
  /** AXIS を受ける設定か */
  axisOn?: true;
  /** いちばん近い有効期限 (過ぎたら読み直す) */
  expires?: number;
}

/** 埋め込んだ JSON を読む。無い・読めなければ投げる */
export function readBoot(): PageData {
  const el = document.getElementById("boot");
  if (!el?.textContent) throw new Error("#boot がありません");
  return JSON.parse(el.textContent) as PageData;
}

/** 同じ query の `/api/page` を読む。view なら画面の値と詳しい内容の HTML も (`view=1`) */
export async function fetchPage(
  url: URL,
  fetcher: typeof fetch = fetch,
  view = false,
): Promise<PageData> {
  const q = view ? `${url.search}${url.search ? "&" : "?"}view=1` : url.search;
  return await read<PageData>(`/api/page${q}`, fetcher);
}

async function read<T>(path: string, fetcher: typeof fetch): Promise<T> {
  const res = await fetcher(path, { headers: { accept: "application/json" } });
  if (!res.ok) throw new Error(`${path}: ${res.status}`);
  return (await res.json()) as T;
}

/**
 * 公開モードの読み手。誰が見ても同じ分は `/api/snapshot` から読む (CDN が覚えて、大勢に返す)。
 * `/api/page` は番号だけを返すので、前に読んだものより新しいときだけ読む
 */
export function publicReader(
  first: Snapshot,
  fetcher: typeof fetch = fetch,
  site = 0,
): (url: URL) => Promise<PageData> {
  let common = first;
  let rev = site;
  return async (url) => {
    const page = await fetchPage(url, fetcher, true);
    const { lastSeq, statuses, relay } = page.snapshot;
    // 切り替えが替わったら (緊急地震速報を止めた・再開した)、番号が同じでも読み直す
    const next = page.site?.rev ?? rev;
    if (lastSeq > common.lastSeq || next !== rev)
      common = await read<Snapshot>(
        `/api/snapshot?seq=${lastSeq}${next ? `&site=${next}` : ""}`,
        fetcher,
      );
    rev = next;
    return { ...page, snapshot: { ...common, statuses, relay } };
  };
}
