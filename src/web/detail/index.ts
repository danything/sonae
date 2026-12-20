/**
 * 詳しい内容の部品 (src/lib/components/detail/*.svelte を写したもの)。どれも「読むたびにいまの props を返す関数」を受けて
 * 要素を返す。いまの持ち主 (root・effect) の中で呼び、持ち主が止まると中の effect も止まる。選んだ種類で出し分けるのは呼ぶ側
 */
export { advisoryDetail, type AdvisoryDetailProps } from "./advisory.ts";
export { detailBar, type DetailBarProps } from "./bar.ts";
export { eewDetail, type EewDetailProps } from "./eew.ts";
export { foreignDetail, type ForeignDetailProps } from "./foreign.ts";
export {
  outlookDetail,
  type OutlookDetailProps,
  outlookSection,
  type OutlookSectionProps,
} from "./outlook.ts";
export { quakeDetail, type QuakeDetailProps } from "./quake.ts";
export { tsunamiDetail, type TsunamiDetailProps } from "./tsunami.ts";
export { typhoonSection, type TyphoonSectionProps } from "./typhoon.ts";
export { volcanoDetail, type VolcanoDetailProps } from "./volcano.ts";
export { warningDetail, type WarningDetailProps } from "./warning.ts";
export { weatherDetail, type WeatherDetailProps } from "./weather.ts";
