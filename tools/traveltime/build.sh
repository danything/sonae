#!/bin/sh
# 緊急地震速報の P 波・S 波の広がりの円 (docs/map.md の「緊急地震速報の揺れの広がり」) に使う、
# JMA2001 走時表 (static/traveltime/jma2001.json) を作る。
# 依存はホストに入れず、コンテナの中で動かす:
#
#   wslc run --rm -v "$PWD:/w" -w /w oven/bun:1.5.0-slim sh tools/traveltime/build.sh
#
# 元: 気象庁「走時表・射出角表・速度構造データファイル」の JMA2001 走時表
#   https://www.data.jma.go.jp/eqev/data/bulletin/catalog/appendix/trtime/trt_j.html (tjma2001.zip)
#   利用条件は気象庁ホームページの利用規約 (公共データ利用規約 第 1.0 版)。出典の書き方は static/traveltime/README.md
#
# 出力: 深さ (km)・震央距離 (km) の格子と、P 波・S 波の走時 (秒。0.1 秒に丸める)。値は変えず、並べ替えて丸めるだけ。
# 2005 年から変わっていないので、取り込み直すのは気象庁が走時表を出し直したときだけ (手で流す)
set -eu
URL=https://www.data.jma.go.jp/eqev/data/bulletin/catalog/appendix/trtime/tjma2001.zip
# 取ったファイルの SHA-256 (2026-12-21)。違えば止める (気象庁が出し直したら、中身を見てから書き換える)
SHA256=4ac62bab410de9d130756db9d63a96a0df99dcbbb8ba262bd060cc666fe4a146
DIR=$(dirname "$0")
OUT=$DIR/../../static/traveltime/jma2001.json
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# 取るのは tools/areas/fetch.ts (1 回 60 秒・10 MB まで。試し直し方もそこに書いてある)
bun "$DIR/../areas/fetch.ts" "$URL" "$WORK/tjma2001.zip" 60 10
bun "$DIR/build.ts" "$WORK/tjma2001.zip" "$SHA256" "$OUT"
ls -la "$OUT"
