#!/bin/sh
# 画面の突き合わせ。受信を入れた A に tests/fixtures の電文を受けさせて DB を作り (settle.ts)、それを写した A と B を
# 受信を切って並べ、Playwright の公式のコンテナの Chromium で比べる (ui.ts)。外へはつながない (配信元はまね、画面からの外の要求は断る)。
# ログインは信頼するネットワーク (専用の網) で通す。
#
#   B_IMAGE=sonae-dotnet dotnet/compare/ui/run.sh      # A と A を比べるなら B_IMAGE は省く
#
# DOCKER・COMPARE_DIR は ../run.sh と同じ。OUT は結果 (summary.txt と、違う場合の画像と文) を書くディレクトリ。
# ONLY で場合の名前を絞れる (例: ONLY=desktop-light)。MASK (カンマ区切りの CSS セレクタ) で塗りつぶすものを足せる。
# 続けて SSE の更新を比べる (受信を入れた A だけ・B だけを順に起こし、開いた後に地震を 1 通流す。summary-sse.txt)。SSE=0 で飛ばす
set -euf
D=${DOCKER:-docker}
A_IMAGE=${A_IMAGE:-ghcr.io/danything/sonae:ae3dd93695b8b519b205d0335cb6b6dfa5506d97}
B_IMAGE=${B_IMAGE:-$A_IMAGE}
MITM_IMAGE=${MITM_IMAGE:-mitmproxy/mitmproxy:12.3.2}
BUN_IMAGE=${BUN_IMAGE:-oven/bun:1.5.0-slim}
PW_VERSION=${PW_VERSION:-1.66.1}
PW_IMAGE=${PW_IMAGE:-mcr.microsoft.com/playwright:v$PW_VERSION-resolute}
# wslc の run は --read-only と --security-opt を受け付けない (渡すと B が起きない) ので、受け付けるものだけにする
case "$(basename "$D")" in
  wslc*) B_FLAGS=${B_FLAGS---tmpfs /tmp --cap-drop ALL} ;;
  *) B_FLAGS=${B_FLAGS---read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges} ;;
esac
# Git Bash では wslc に渡せる D:/… の形 (pwd -W) にする
dir=${COMPARE_DIR:-$(cd "$(dirname "$0")/.." && (pwd -W 2>/dev/null || pwd))}
fix=${dir%/dotnet/compare}/tests/fixtures
OUT=${OUT:-$dir/ui/out}
mkdir -p "$OUT" 2>/dev/null || true
id=$$
net="sonae-ui-$id"
ca="sonae-ui-ca-$id"
px="sonae-ui-px-$id"
ws="sonae-ui-ws-$id"
src="sonae-ui-src-$id"
va="sonae-ui-a-$id"
vb="sonae-ui-b-$id"
sa="sonae-ui-sa-$id"
sb="sonae-ui-sb-$id"
# Playwright と画像の比べの npm の包みは、版ごとのボリュームに 1 度だけ入れる (package.json には足さない)
deps="sonae-ui-npm-$PW_VERSION"
cleanup() {
  $D rm -f "$src" "$va" "$vb" "$sa" "$sb" "$px" "$ws" >/dev/null 2>&1 || true
  for v in "$ca" "$src" "$va" "$vb"; do $D volume rm "$v" >/dev/null 2>&1 || true; done
  $D network rm "$net" >/dev/null 2>&1 || true
}
# KEEP=1 なら、終わっても A と B と網を残す (ui.ts を直して試すとき)
if [ -z "${KEEP:-}" ]; then trap cleanup EXIT; fi

if ! $D run --rm --memory 512m -v "$deps:/w" "$PW_IMAGE" sh -c "test -d /w/node_modules/pixelmatch && grep -q module /w/package.json" >/dev/null 2>&1; then
  echo "--- Playwright $PW_VERSION と pixelmatch を入れる"
  $D run --rm --memory 2g -v "$deps:/w" -w /w "$PW_IMAGE" \
    sh -c "npm init -y >/dev/null && npm pkg set type=module && npm i --no-audit --no-fund playwright@$PW_VERSION pixelmatch@8.0.0 pngjs@7.0.0 >/dev/null"
fi

# ../run.sh と同時に走れるよう、網は別 (SUBNET)。A の WebSocket の配信元をまねに向ける hosts も、その網に合わせて作る
sub=${SUBNET:-10.231.161}
sed "s/10\.231\.153\./$sub./" "$dir/hosts" >"$OUT/hosts"
# shellcheck disable=SC2086
$D network create ${NET_FLAGS---internal} --subnet $sub.0/24 "$net" >/dev/null
for v in "$ca" "$src" "$va" "$vb"; do $D volume create "$v" >/dev/null; done
$D run -d --memory 1g --name "$px" --network "$net" --ip $sub.250 -v "$ca:/home/mitmproxy/.mitmproxy" \
  -v "$dir:/compare:ro" -v "$fix:/fixtures:ro" -e SONAE_WS=$sub.252 "$MITM_IMAGE" \
  mitmdump -q --mode regular --mode reverse:https://api.p2pquake.net@443 --set block_global=false \
  --set connection_strategy=lazy --set keep_host_header=true -s /compare/upstream.py >/dev/null
i=0
until $D exec "$px" test -s /home/mitmproxy/.mitmproxy/mitmproxy-ca-cert.pem 2>/dev/null; do
  i=$((i + 1)); [ "$i" -gt 60 ] && { echo "まねの CA ができません"; exit 1; }; sleep 1
done
proxyenv="-e HTTPS_PROXY=http://$sub.250:8080 -e NO_PROXY= -e TRUSTED_NETWORKS=$sub.0/24"

echo "--- 受信して DB を作る"
$D run -d --memory 1g --name "$ws" --network "$net" --ip $sub.252 -v "$dir:/compare:ro" -v "$fix:/fixtures:ro" \
  "$BUN_IMAGE" bun /compare/ws.ts /fixtures >/dev/null
# shellcheck disable=SC2086
$D run -d --memory 1g --name "$src" --network "$net" -v "$ca:/ca:ro" -v "$src:/data" -v "$OUT/hosts:/etc/hosts:ro" \
  $proxyenv -e NODE_EXTRA_CA_CERTS=/ca/mitmproxy-ca-cert.pem \
  -e SONAE_TREM=off -e SONAE_SEISJS=off -e SONAE_TIDE_PROBE=off -e SONAE_ROAD_DISCOVER=off "$A_IMAGE" >/dev/null
$D run --rm --memory 1g --network "$net" -v "$dir:/compare:ro" "$BUN_IMAGE" \
  bun /compare/ui/settle.ts "http://$src:3000" "http://$px:8080"
$D stop "$src" >/dev/null
$D rm -f "$ws" >/dev/null
$D run --rm --memory 1g -v "$dir:/compare:ro" -v "$src:/src" -v "$va:/a" -v "$vb:/b" -v "$OUT:/out" "$BUN_IMAGE" \
  bun /compare/ui/prepare.ts /out/cases.json

echo "--- 受信を切った A と B を起こして比べる"
# shellcheck disable=SC2086
$D run -d --memory 1g --name "$va" --network "$net" -v "$ca:/ca:ro" -v "$va:/data" $proxyenv \
  -e NODE_EXTRA_CA_CERTS=/ca/mitmproxy-ca-cert.pem -e SONAE_RECEIVE=off "$A_IMAGE" >/dev/null
# B が A と同じイメージなら、B の流儀 (SSL_CERT_FILE・読み取り専用) でなく A と同じに起こす
if [ "$B_IMAGE" = "$A_IMAGE" ]; then
  bflags="-e NODE_EXTRA_CA_CERTS=/ca/mitmproxy-ca-cert.pem"
else
  bflags="-e SSL_CERT_FILE=/ca/mitmproxy-ca-cert.pem $B_FLAGS"
fi
# shellcheck disable=SC2086
$D run -d --memory 1g --name "$vb" --network "$net" -v "$ca:/ca:ro" -v "$vb:/data" $proxyenv \
  $bflags -e SONAE_RECEIVE=off "$B_IMAGE" >/dev/null

# A と B が /health に答えるまで待つ。起きなければ (落ちた・起こし方を受け付けなかった) 比べずに失敗にする
if ! $D run --rm --memory 512m --network "$net" "$BUN_IMAGE" bun -e '
  const ok = async (u) => { try { return (await fetch(u + "/health")).ok; } catch { return false; } };
  for (let i = 0; i < 120; i++) {
    if ((await ok(process.argv[1])) && (await ok(process.argv[2]))) process.exit(0);
    await Bun.sleep(1000);
  }
  process.exit(1);' "http://$va:3000" "http://$vb:3000"; then
  echo "A か B が起きません"
  echo "--- A のログ" && $D logs "$va" 2>&1 | tail -20
  echo "--- B のログ" && $D logs "$vb" 2>&1 | tail -20
  exit 1
fi

status=0
$D run --rm --memory 3g --network "$net" -v "$deps:/w" -v "$dir/ui:/w/ui:ro" -v "$OUT:/out" \
  -e ONLY="${ONLY:-}" -e MASK="${MASK:-}" -e SAVE="${SAVE:-}" "$PW_IMAGE" \
  timeout 3000 node /w/ui/ui.ts "http://$va:3000" "http://$vb:3000" /out/cases.json /out || status=$?
if [ "$status" -ne 0 ] || [ -n "${SHOW_LOGS:-}" ]; then
  echo "--- A のログ" && $D logs "$va" 2>&1 | tail -20
  echo "--- B のログ" && $D logs "$vb" 2>&1 | tail -20
fi
[ "${SSE:-1}" = 0 ] && exit "$status"

echo "--- SSE の更新: 受信を入れた A だけ・B だけを起こし、開いた後に地震を 1 通流す"
$D rm -f "$va" "$vb" >/dev/null
$D run -d --memory 1g --name "$ws" --network "$net" --ip $sub.252 -v "$dir:/compare:ro" -v "$fix:/fixtures:ro" \
  -e WS_HOLD=1 "$BUN_IMAGE" bun /compare/ws.ts /fixtures >/dev/null
recv="-e SONAE_TREM=off -e SONAE_SEISJS=off -e SONAE_TIDE_PROBE=off -e SONAE_ROAD_DISCOVER=off"
for side in a b; do
  if [ "$side" = a ]; then
    name=$sa
    # shellcheck disable=SC2086
    $D run -d --memory 1g --name "$sa" --network "$net" -v "$ca:/ca:ro" -v "$va:/data" -v "$OUT/hosts:/etc/hosts:ro" \
      $proxyenv -e NODE_EXTRA_CA_CERTS=/ca/mitmproxy-ca-cert.pem $recv "$A_IMAGE" >/dev/null
  else
    name=$sb
    # shellcheck disable=SC2086
    $D run -d --memory 1g --name "$sb" --network "$net" -v "$ca:/ca:ro" -v "$vb:/data" $proxyenv $bflags $recv "$B_IMAGE" >/dev/null
  fi
  s=0
  $D run --rm --memory 3g --network "$net" -v "$deps:/w" -v "$dir/ui:/w/ui:ro" -v "$OUT:/out" \
    -e SSE_SIDE=$side -e SSE_SEND="http://$sub.252:8765" -e MASK="${MASK:-}" -e SAVE="${SAVE:-}" "$PW_IMAGE" \
    timeout 1200 node /w/ui/ui.ts "http://$name:3000" "http://$name:3000" /out/cases.json /out || s=$?
  if [ "$s" -ne 0 ]; then
    status=$s
    echo "--- $side のログ" && $D logs "$name" 2>&1 | tail -20
  fi
  $D rm -f "$name" >/dev/null
done
exit "$status"
