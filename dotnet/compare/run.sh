#!/bin/sh
# Bun 版 (A) と .NET 版 (B) のイメージを並べて起動し、compare.ts で応答を突き合わせる。
# どちらも外へはつながず、それぞれの配信元のまね (mitmproxy + upstream.py) を HTTPS_PROXY にする。
# 全部を専用の網 (10.231.153.0/24) に置き、ログインは信頼するネットワーク (その網) で通す。compare.ts も Bun のコンテナで動かす。
#
#   B_IMAGE=sonae-dotnet dotnet/compare/run.sh
#
# DOCKER で docker 互換の CLI を変えられる (手元は DOCKER=wslc)。
# COMPARE_DIR はこのディレクトリをコンテナに見せるときのパス (Windows の wslc では D:/... の形)
set -eu
D=${DOCKER:-docker}
A_IMAGE=${A_IMAGE:-ghcr.io/danything/sonae:ae3dd93695b8b519b205d0335cb6b6dfa5506d97}
: "${B_IMAGE:?B_IMAGE を指定する}"
MITM_IMAGE=${MITM_IMAGE:-mitmproxy/mitmproxy:12.3.2}
BUN_IMAGE=${BUN_IMAGE:-oven/bun:1.5.0-slim}
# B はチャートと同じく、ルートを読み取り専用にして権限を落として動かす (wslc はこれらを受けないので B_FLAGS= で外す)
B_FLAGS=${B_FLAGS---read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges}
dir=${COMPARE_DIR:-$(cd "$(dirname "$0")" && pwd)}
id=$$
net="sonae-compare-$id"
ca="sonae-compare-ca-$id"
pa="sonae-compare-pa-$id"
pb="sonae-compare-pb-$id"
va="sonae-a-$id"
vb="sonae-b-$id"
cleanup() {
  $D rm -f "$va" "$vb" "$pa" "$pb" >/dev/null 2>&1 || true
  $D volume rm "$ca" >/dev/null 2>&1 || true
  $D network rm "$net" >/dev/null 2>&1 || true
}
trap cleanup EXIT

$D network create --subnet 10.231.153.0/24 "$net" >/dev/null
$D volume create "$ca" >/dev/null
# まねの CA は 1 つ目の mitmdump が作り、2 つ目も同じものを使う。A と B はそれを信じる (Bun は NODE_EXTRA_CA_CERTS、.NET は SSL_CERT_FILE)
proxy() {
  $D run -d --name "$1" --network "$net" -v "$ca:/home/mitmproxy/.mitmproxy" -v "$dir:/compare:ro" \
    "$MITM_IMAGE" mitmdump -q --set block_global=false -s /compare/upstream.py >/dev/null
}
proxy "$pa"
i=0
until $D exec "$pa" test -s /home/mitmproxy/.mitmproxy/mitmproxy-ca-cert.pem 2>/dev/null; do
  i=$((i + 1)); [ "$i" -gt 60 ] && { echo "まねの CA ができません"; exit 1; }; sleep 1
done
proxy "$pb"

envs="-e TRUSTED_NETWORKS=10.231.153.0/24 -e SONAE_RECEIVE=off -e NO_PROXY="
# shellcheck disable=SC2086
$D run -d --name "$va" --network "$net" -v "$ca:/ca:ro" $envs \
  -e "HTTPS_PROXY=http://$pa:8080" -e NODE_EXTRA_CA_CERTS=/ca/mitmproxy-ca-cert.pem "$A_IMAGE" >/dev/null
# shellcheck disable=SC2086
$D run -d --name "$vb" --network "$net" -v "$ca:/ca:ro" $envs \
  -e "HTTPS_PROXY=http://$pb:8080" -e SSL_CERT_FILE=/ca/mitmproxy-ca-cert.pem \
  $B_FLAGS "$B_IMAGE" >/dev/null

status=0
$D run --rm --network "$net" -v "$dir:/compare:ro" "$BUN_IMAGE" \
  bun /compare/compare.ts "http://$va:3000" "http://$vb:3000" "http://$pa:8080" "http://$pb:8080" || status=$?
if [ "$status" -ne 0 ] || [ -n "${SHOW_LOGS:-}" ]; then
  echo "--- A のログ" && $D logs "$va" 2>&1 | tail -30
  echo "--- B のログ" && $D logs "$vb" 2>&1 | tail -30
fi
# 大きさとメモリ (応答を全部返した後。docker のときだけ)
[ "$D" = docker ] && for c in "$va" "$vb"; do
  img=$($D inspect -f '{{.Config.Image}}' "$c")
  echo "$c: $($D image inspect -f '{{.Size}}' "$img" | awk '{printf "%.1fMB", $1/1000/1000}') / $($D stats --no-stream --format '{{.MemUsage}}' "$c")"
done
exit "$status"
