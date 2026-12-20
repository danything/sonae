/**
 * MapLibre の描き手の worker の URL (Vite の `?worker&url` の代わり)。build.ts が worker のファイルを hash の付いた名前で
 * 出力に写し、その URL をここに埋める。地図の部品は `setWorkerUrl(workerUrl)` に渡す
 */
declare const MAPLIBRE_WORKER_URL: string;

// 束ねずに読む試験では埋まらないので空にする
export const workerUrl: string =
  typeof MAPLIBRE_WORKER_URL === "string" ? MAPLIBRE_WORKER_URL : "";
