FROM oven/bun:1.5.0-slim@sha256:87bb0c95059d336a4f0eeb75385e4035a6027e7323ac0d91587c2fa83e44123d AS base
WORKDIR /usr/src/app

# 手元の開発 (compose.yml)。型の検査 (bun check) は .svelte の変換に本物の node が要る
# (oven/bun の node は bun の別名)。配信用のイメージには入らない
FROM base AS dev
COPY --from=node:26.15.1-trixie-slim@sha256:733cc443cf6497f7bbaa3e522c0367f36a806b53713eae68cbc28bfbc5e8849b /usr/local/bin/node /usr/local/bin/node
RUN apt-get update && apt-get install -y --no-install-recommends libatomic1 && rm -rf /var/lib/apt/lists/*

FROM base AS builder
ENV NODE_ENV=production
COPY package.json bun.lock ./
RUN bun i --frozen-lockfile
COPY . .
RUN COMPILE=1 bun run build

# 配信用の distroless にはシェルが無いので、ボリューム (PVC) を重ねる /data はここで作り、持ち主ごと写す
FROM base AS rootfs
RUN mkdir -p /rootfs/data && chown 1000:1000 /rootfs/data

# 配信用は 1 つの実行ファイル (`bun build --compile --trim`。画面のファイルも中に埋め込む) と
# glibc だけの distroless。Bun の実行環境も node_modules も載せない。新しく足す依存も devDependencies に。
# uid 1000 で動かし、書けるのは /data だけ
FROM gcr.io/distroless/base-nossl-debian13:latest@sha256:aab9cf53da97798026be648b5437aedac7ea65ef03cdc43b2a5f362e07f4f603
ENV NODE_ENV=production SONAE_DATA=/data TZ=Asia/Tokyo
COPY --from=rootfs /rootfs/ /
COPY --from=builder /usr/src/app/build/server /usr/local/bin/sonae
USER 1000:1000
VOLUME /data
EXPOSE 3000
# HEALTHCHECK は書かない (シェルも curl も無い)。死活の確認は k8s のプローブ (/health) でする。
ENTRYPOINT ["/usr/local/bin/sonae"]
