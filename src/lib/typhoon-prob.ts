/**
 * 台風の暴風域に入る確率 (VPTA50〜55。docs/design.md の 2.8)。住んでいる地域の分は、
 * 詳しい内容を描くサーバー (src/Sonae/DetailViews.cs の ProbabilityOf) が取り出す
 */

/** 詳しい内容を開いている間に読み直す間隔 (確率は台風解析・予報情報と同じく 3〜6 時間ごとに出る) */
export const TYPHOON_PROBABILITY_REFRESH_MS = 10 * 60_000;
