FROM oven/bun:1.5.0-slim@sha256:87bb0c95059d336a4f0eeb75385e4035a6027e7323ac0d91587c2fa83e44123d AS base
WORKDIR /usr/src/app

# 手元の開発 (compose.yml)。型の検査 (tools/typecheck.ts) は .svelte の変換に本物の node が要る
# (oven/bun の node は bun の別名)。配信用のイメージには入らない
FROM base AS dev
COPY --from=node:26.15.1-trixie-slim@sha256:733cc443cf6497f7bbaa3e522c0367f36a806b53713eae68cbc28bfbc5e8849b /usr/local/bin/node /usr/local/bin/node
RUN apt-get update && apt-get install -y --no-install-recommends libatomic1 && rm -rf /var/lib/apt/lists/*

FROM base AS builder
ENV NODE_ENV=production
COPY package.json bun.lock ./
RUN bun i --frozen-lockfile
COPY . .
RUN bun run build

# 配信用の distroless にはシェルが無いので、ボリューム (PVC) を重ねる /data はここで作り、持ち主ごと写す
FROM base AS rootfs
RUN mkdir -p /rootfs/data && chown 1000:1000 /rootfs/data

# 実行時の依存は無い。dependencies を空にしてあり、画面もサーバーも Vite が build/ に束ねる。
# node_modules をイメージに載せない (新しく足す依存も devDependencies に。dependencies に入れると
# 束ねられず、本番で見つからない)。
#
# 配信用は Bun の distroless (シェルもパッケージマネージャも無い)。uid 1000 で動かす。
# アプリ (package.json・build/) は root の持ち物のまま写し、動かすユーザーには書かせない。書けるのは /data だけ
FROM oven/bun:1.5.0-distroless@sha256:68cb4fac8a13b70a8f4921ef471fef7978959debf5b7381210665a873b354df2
WORKDIR /usr/src/app
ENV NODE_ENV=production SONAE_DATA=/data TZ=Asia/Tokyo
COPY --from=rootfs /rootfs/ /
COPY --from=builder /usr/src/app/package.json ./package.json
COPY --from=builder /usr/src/app/build ./build
USER 1000:1000
VOLUME /data
EXPOSE 3000
# HEALTHCHECK は書かない (シェルも curl も無い)。死活の確認は k8s のプローブ (/health) でする。
# ENTRYPOINT は bun そのもの (ベースのイメージと同じ)。CMD は引数だけにする
# (`CMD ["bun", "./build"]` だと `bun bun ./build` = `bun build` になって起動しない)
ENTRYPOINT ["/usr/local/bin/bun"]
CMD ["./build"]
