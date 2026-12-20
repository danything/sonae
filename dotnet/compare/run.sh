#!/bin/sh
# Bun 版 (A) と .NET 版 (B) のイメージを並べて起動し、compare.ts で応答を突き合わせる。
# どちらも外へはつながず、それぞれの配信元のまね (mitmproxy + upstream.py) を HTTPS_PROXY にする。
# 全部を専用の網 (10.231.153.0/24) に置き、ログインは信頼するネットワーク (その網) で通す。compare.ts も Bun のコンテナで動かす。
#
#   docker build -t sonae-dotnet -f dotnet/Dockerfile . && B_IMAGE=sonae-dotnet dotnet/compare/run.sh
#
# DOCKER で docker 互換の CLI を変えられる (手元は DOCKER=wslc)。
# COMPARE_DIR はこのディレクトリをコンテナに見せるときのパス (Windows の wslc では D:/... の形)
#
# 続けて、受信を入れた A と B を起こし直し、tests/fixtures の電文を受けさせて /api/stream を突き合わせる (receive.ts)。
# WebSocket のまね (ws.ts) とまねの mitmdump は固定のアドレスに置く (A は hosts で WebSocket の配信元をそこに向ける)
set -euf
D=${DOCKER:-docker}
A_IMAGE=${A_IMAGE:-ghcr.io/danything/sonae:ae3dd93695b8b519b205d0335cb6b6dfa5506d97}
: "${B_IMAGE:?B_IMAGE を指定する}"
MITM_IMAGE=${MITM_IMAGE:-mitmproxy/mitmproxy:12.3.2}
BUN_IMAGE=${BUN_IMAGE:-oven/bun:1.5.0-slim}
# B はチャートと同じく、ルートを読み取り専用にして権限を落として動かす (wslc はこれらを受けないので B_FLAGS= で外す)
B_FLAGS=${B_FLAGS---read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges}
dir=${COMPARE_DIR:-$(cd "$(dirname "$0")" && pwd)}
fix=${dir%/dotnet/compare}/tests/fixtures
id=$$
net="sonae-compare-$id"
ca="sonae-compare-ca-$id"
pa="sonae-compare-pa-$id"
pb="sonae-compare-pb-$id"
va="sonae-a-$id"
ws="sonae-compare-ws-$id"
vb="sonae-b-$id"
cleanup() {
  $D rm -f "$va" "$vb" "$pa" "$pb" "$ws" >/dev/null 2>&1 || true
  $D volume rm "$ca" >/dev/null 2>&1 || true
  $D network rm "$net" >/dev/null 2>&1 || true
}
trap cleanup EXIT

# 外へ出られない網 (--internal)。手元の wslc では --internal の網を作れなかった (E_UNEXPECTED) ので NET_FLAGS= で外す
# (外しても、まねの mitmdump は外へつながず、A の WebSocket は hosts でまねに向く)
# shellcheck disable=SC2086
$D network create ${NET_FLAGS---internal} --subnet 10.231.153.0/24 "$net" >/dev/null
$D volume create "$ca" >/dev/null
# まねの CA は 1 つ目の mitmdump が作り、2 つ目も同じものを使う。A と B はそれを信じる (Bun は NODE_EXTRA_CA_CERTS、.NET は SSL_CERT_FILE)。
# 443 は A の WebSocket の口 (reverse。行き先は upstream.py が ws.ts に変える)。lazy: 答えを作る前に配信元へつながない
proxy() {
  $D run -d --memory 1g --name "$1" --network "$net" --ip "$2" -v "$ca:/home/mitmproxy/.mitmproxy" -v "$dir:/compare:ro" \
    -v "$fix:/fixtures:ro" -e SONAE_WS=10.231.153.252 "$MITM_IMAGE" \
    mitmdump -q --mode regular --mode reverse:https://api.p2pquake.net@443 --set block_global=false \
    --set connection_strategy=lazy --set keep_host_header=true -s /compare/upstream.py >/dev/null
}
proxy "$pa" 10.231.153.250
i=0
until $D exec "$pa" test -s /home/mitmproxy/.mitmproxy/mitmproxy-ca-cert.pem 2>/dev/null; do
  i=$((i + 1)); [ "$i" -gt 60 ] && { echo "まねの CA ができません"; exit 1; }; sleep 1
done
proxy "$pb" 10.231.153.251

# A と B を起こす。$1 は足す環境変数
start() {
  # shellcheck disable=SC2086
  $D run -d --memory 1g --name "$va" --network "$net" -v "$ca:/ca:ro" $1 \
    -e "HTTPS_PROXY=http://10.231.153.250:8080" -e NODE_EXTRA_CA_CERTS=/ca/mitmproxy-ca-cert.pem ${2-} "$A_IMAGE" >/dev/null
  # shellcheck disable=SC2086
  $D run -d --memory 1g --name "$vb" --network "$net" -v "$ca:/ca:ro" $1 \
    -e "HTTPS_PROXY=http://10.231.153.251:8080" -e SSL_CERT_FILE=/ca/mitmproxy-ca-cert.pem \
    $B_FLAGS "$B_IMAGE" >/dev/null
}
logs() {
  echo "--- A のログ" && $D logs "$va" 2>&1 | tail -"$1"
  echo "--- B のログ" && $D logs "$vb" 2>&1 | tail -"$1"
}
# 大きさとメモリ (wslc の stats は --no-stream を受けないので、少し流して最後の行を出す)
sizes() {
  if [ "$D" != docker ]; then
    timeout 15 $D stats 2>/dev/null | grep -E "$va|$vb" | tail -2 || true
    return 0
  fi
  for c in "$va" "$vb"; do
    img=$($D inspect -f "{{.Config.Image}}" "$c")
    echo "$c: $($D image inspect -f "{{.Size}}" "$img" | awk "{printf \"%.1fMB\", \$1/1000/1000}") / $($D stats --no-stream --format "{{.MemUsage}}" "$c")"
  done
}
envs="-e TRUSTED_NETWORKS=10.231.153.0/24 -e NO_PROXY="
start "$envs -e SONAE_RECEIVE=off"

status=0
$D run --rm --memory 1g --network "$net" -v "$dir:/compare:ro" "$BUN_IMAGE" \
  bun /compare/compare.ts "http://$va:3000" "http://$vb:3000" "http://$pa:8080" "http://$pb:8080" || status=$?
if [ "$status" -ne 0 ] || [ -n "${SHOW_LOGS:-}" ]; then logs 30; fi
sizes

# 試しの VAPID の鍵 (この突き合わせの間だけ使う。出さない)
vapid=$($D run --rm --memory 1g "$BUN_IMAGE" bun -e 'const k = await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, true, ["sign"]); console.log(JSON.stringify(await crypto.subtle.exportKey("jwk", k.privateKey)))')
push="-e VAPID_PRIVATE_JWK=$vapid -e VAPID_SUBJECT=mailto:compare@example.com"
reset() {
  for p in "$pa" "$pb"; do
    $D run --rm --memory 1g --network "$net" "$BUN_IMAGE" bun -e "await fetch('http://counts.test/', { method: 'DELETE', proxy: 'http://$p:8080' })"
  done
}

# 鍵と設定を入れた突き合わせ (keys.ts)。ログインは OIDC (まねの IdP) で通す。信頼するネットワークは入れない
echo "--- 鍵あり"
$D rm -f "$va" "$vb" >/dev/null
reset
start "-e NO_PROXY= -e SONAE_RECEIVE=off $push -e OIDC_ISSUER=https://idp.test/ -e OIDC_CLIENT_ID=sonae -e OIDC_CLIENT_SECRET=compare-secret -e VOICEVOX_URL=https://voicevox.test -e MSIL_API_KEY=compare -e PUBLIC_URL=https://sonae.test"
$D run --rm --memory 1g --network "$net" -v "$dir:/compare:ro" "$BUN_IMAGE" \
  bun /compare/keys.ts "http://$va:3000" "http://$vb:3000" "http://$pa:8080" "http://$pb:8080" || status=$?
if [ "$status" -ne 0 ] || [ -n "${SHOW_LOGS:-}" ]; then logs 40; fi

# 受信を入れた突き合わせ。鍵の要る情報源 (CWA・AXIS・海しる・YouTube) は鍵を渡さず off、まねの無いものも off にする。
# 受けた報を Broker が Web Push と Webhook へ送る (receive.ts が購読と Webhook を足す)
echo "--- 受信"
$D rm -f "$va" "$vb" >/dev/null
reset
$D run -d --memory 1g --name "$ws" --network "$net" --ip 10.231.153.252 -v "$dir:/compare:ro" -v "$fix:/fixtures:ro" \
  "$BUN_IMAGE" bun /compare/ws.ts /fixtures >/dev/null
start "$envs $push -e SONAE_TREM=off -e SONAE_SEISJS=off -e SONAE_TIDE_PROBE=off -e SONAE_ROAD_DISCOVER=off" \
  "-v $dir/hosts:/etc/hosts:ro"
$D run --rm --memory 1g --network "$net" -v "$dir:/compare:ro" "$BUN_IMAGE" \
  bun /compare/receive.ts "http://$va:3000" "http://$vb:3000" "http://$pa:8080" "http://$pb:8080" || status=$?
if [ "$status" -ne 0 ] || [ -n "${SHOW_LOGS:-}" ]; then logs 60; fi
sizes
exit "$status"
