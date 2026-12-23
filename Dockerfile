# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183
# サーバー (.NET の Native AOT)。本番のイメージ (docker-publish.yml) はこれで組む。ビルドの文脈はリポジトリの直下。
# 入れないものは .dockerignore
#
#   docker build -t sonae .
#
# 試験は tests/ (fixtures と Sonae.Tests) なので、イメージの外で動かす (CI の dotnet の job)

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0.101-resolute-aot@sha256:547160aa4fcc8db1102b1e06d5765411a8b17ebc889db25da513428ad74b3bb7
ARG BUN_IMAGE=oven/bun:1.5.0-slim@sha256:87bb0c95059d336a4f0eeb75385e4035a6027e7323ac0d91587c2fa83e44123d
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/runtime-deps:11.0.1-resolute-chiseled@sha256:35afbb04b2c3bef1648e794eec329de7124c1bc492fcfd3e600dbd704e5e8f90

# 画面 (src/web) を Bun で組む (TS と CSS を束ねて圧縮・Service Worker・static/)。出力の JS と CSS はどの CPU でも同じ。
# 実行イメージには出力 (/web) だけを入れ、Bun は入れない
FROM --platform=$BUILDPLATFORM ${BUN_IMAGE} AS web
WORKDIR /src
COPY package.json bun.lock ./
RUN bun i --frozen-lockfile
COPY src/app.css src/
COPY src/lib/ src/lib/
COPY src/service-worker/ src/service-worker/
COPY src/web/ src/web/
COPY static/ static/
RUN bun src/web/build.ts /web

# 読み上げの声に使うもの (VOICEVOX CORE・ONNX Runtime・声のモデル・辞書)
FROM --platform=$BUILDPLATFORM ${SDK_IMAGE} AS voicevox
WORKDIR /src
COPY src/voicevox/ ./
ARG TARGETARCH
RUN ./fetch.sh "linux-$(echo "${TARGETARCH:-amd64}" | sed s/amd64/x64/)" /out

# AOT は動かす CPU と同じ CPU で組む
FROM ${SDK_IMAGE} AS build
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Sonae/Sonae.csproj src/Sonae/
ARG TARGETARCH
RUN case "$TARGETARCH" in \
      amd64|"") echo linux-x64 ;; \
      arm64) echo linux-arm64 ;; \
      *) echo "対応していない TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
    esac > /rid \
 && dotnet restore src/Sonae/Sonae.csproj -r "$(cat /rid)"
COPY src/Sonae/ src/Sonae/
# 管理画面に出すバージョン (docker-publish.yml がコミットの sha を渡す)。VERSION という名前だと MSBuild の Version になってしまう
ARG SONAE_VERSION=dev
RUN dotnet publish src/Sonae/Sonae.csproj -c Release --no-restore -r "$(cat /rid)" -p:InformationalVersion="$SONAE_VERSION" -p:CopyOutputSymbolsToPublishDirectory=false -o /out/app
# 実行の段にはシェルが無いので、PVC を被せる /data はここで作って持ち主ごと写す
RUN mkdir -p /out/data

# シェルもパッケージマネージャも無い chiseled。AOT の実行ファイルは .NET の実行環境が要らないので runtime-deps。
# uid は 1000:1000 (前の Bun 版と同じなので、今の PVC をそのまま読み書きできる)。
# DOTNET_GCgen0size: 若い世代の GC の目安を 4MB に (既定は CPU のキャッシュの大きさで決まり、受信の後に 10MB ほど多く持つ)。
# AOT ではこの値をビルドに焼けないので環境変数で渡す
FROM ${RUNTIME_IMAGE}
ENV NODE_ENV=production SONAE_DATA=/data TZ=Asia/Tokyo ASPNETCORE_HTTP_PORTS= DOTNET_GCgen0size=0x400000
COPY --from=build --chown=1000:1000 /out/data /data
# 大きい (190 MB) が、sonae を変えても変わらない層。実行ファイルの隣の ../lib/voicevox を読む
COPY --from=voicevox /out/ /usr/local/lib/voicevox/
COPY --from=build /out/app/Sonae /usr/local/bin/sonae
COPY --from=build /out/app/*.so /usr/local/bin/
# 画面のファイル (実行ファイルの隣の ../share/sonae を読む)
COPY --from=web /web/ /usr/local/share/sonae/
USER 1000:1000
VOLUME /data
EXPOSE 3000
ENTRYPOINT ["/usr/local/bin/sonae"]
