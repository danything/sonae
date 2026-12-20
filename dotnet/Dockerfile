# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183
# .NET (Native AOT) 版のサーバー。移す間は dotnet/ に置き、本番は今の Bun 版 (リポジトリの直下の Dockerfile) のまま。
# 移し終えたら直下の Dockerfile と差し替える。
#
#   docker build -t sonae-dotnet dotnet
#
# 試験は tests/fixtures (リポジトリの直下) を読むので、イメージの外で動かす (CI の dotnet の job)

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0.101-resolute-aot@sha256:dcff5b9a2df3503e29e1c906b9ae75644083efc2d4ee723070320a59c7d153f9
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/runtime-deps:11.0.1-resolute-chiseled@sha256:35afbb04b2c3bef1648e794eec329de7124c1bc492fcfd3e600dbd704e5e8f90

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
COPY src/ src/
RUN dotnet publish src/Sonae/Sonae.csproj -c Release --no-restore -r "$(cat /rid)" -p:CopyOutputSymbolsToPublishDirectory=false -o /out/app
# 実行の段にはシェルが無いので、PVC を被せる /data はここで作って持ち主ごと写す
RUN mkdir -p /out/data

# シェルもパッケージマネージャも無い chiseled。AOT の実行ファイルは .NET の実行環境が要らないので runtime-deps。
# uid は Bun 版と同じ 1000:1000 (今の PVC をそのまま書ける)。環境変数も Bun 版と同じ名前を読む。
# DOTNET_GCgen0size: 若い世代の GC の目安を 4MB に (既定は CPU のキャッシュの大きさで決まり、受信の後に 10MB ほど多く持つ)。
# AOT ではこの値をビルドに焼けないので環境変数で渡す
FROM ${RUNTIME_IMAGE}
ENV NODE_ENV=production SONAE_DATA=/data TZ=Asia/Tokyo ASPNETCORE_HTTP_PORTS= DOTNET_GCgen0size=0x400000
COPY --from=build --chown=1000:1000 /out/data /data
COPY --from=build /out/app/Sonae /usr/local/bin/sonae
COPY --from=build /out/app/*.so /usr/local/bin/
USER 1000:1000
VOLUME /data
EXPOSE 3000
ENTRYPOINT ["/usr/local/bin/sonae"]
