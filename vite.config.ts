import adapter from "@sveltejs/adapter-bun";
import { sveltekit } from "@sveltejs/kit/vite";
import Icons from "unplugin-icons/vite";
import { createLogger, defineConfig } from "vite";

/** ビルドでは警告を出したうえで終了コードを失敗にする */
function strictLogger() {
  const logger = createLogger();
  const { warn, warnOnce } = logger;
  logger.warn = (msg, opts) => {
    warn(msg, opts);
    process.exitCode = 1;
  };
  logger.warnOnce = (msg, opts) => {
    warnOnce(msg, opts);
    process.exitCode = 1;
  };
  return logger;
}

export default defineConfig(({ command }) => ({
  customLogger: command === "build" ? strictLogger() : undefined,
  plugins: [
    sveltekit({
      // COMPILE=1 (Dockerfile) なら、画面のファイルも埋め込んだ 1 つの実行ファイル (build/server) にし、
      // 使わない Bun・Node の API を外す (trim)。インストーラは今までどおり bun と build/index.js
      adapter: adapter(
        process.env.COMPILE === "1"
          ? { buildOptions: { compile: { trim: true } } }
          : {},
      ),
      // Svelte の警告 (a11y など) は logger を通らないので、ここでも落とす
      onwarn(warning, handler) {
        handler(warning);
        if (command === "build") process.exitCode = 1;
      },
    }),
    // `~icons/lucide/map` を Svelte の部品として埋め込む
    Icons({ compiler: "svelte" }),
  ],
  build: {
    // MapLibre GL JS (約 1.1MB) は地図を開いてから読む
    chunkSizeWarningLimit: 1200,
    rolldownOptions: { checks: { pluginTimings: false } },
  },
  // MapLibre の worker は ES モジュール
  worker: { format: "es" },
  server: { host: true },
}));
