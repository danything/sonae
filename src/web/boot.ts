/**
 * サーバーが本文に埋め込んだ最初のデータ (`<script type="application/json" id="boot">`) を読む。
 * 中身は Bun 版の +layout.server.ts と +page.server.ts の load と同じ (`PageData`)。選び直しと取り直しは
 * `/api/page?<同じ query>` が同じ形で返す (`fetchPage`)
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

import type { Snapshot } from "./state/live.ts";

export interface User {
  subject: string;
  name: string;
}

/** +layout.server.ts と +page.server.ts の load を合わせたもの */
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
}

/** 埋め込んだ JSON を読む。無い・読めなければ投げる */
export function readBoot<T = PageData>(
  id = "boot",
  doc: Document = document,
): T {
  const el = doc.getElementById(id);
  if (!el?.textContent) throw new Error(`#${id} がありません`);
  return JSON.parse(el.textContent) as T;
}

/** 同じ query の `/api/page` を読む */
export async function fetchPage(
  url: URL,
  fetcher: typeof fetch = fetch,
): Promise<PageData> {
  const res = await fetcher(`/api/page${url.search}`, {
    headers: { accept: "application/json" },
  });
  if (!res.ok) throw new Error(`/api/page: ${res.status}`);
  return (await res.json()) as PageData;
}
