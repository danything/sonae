#!/bin/sh
# 活火山の位置の表 (static/areas/volcano-points.json) を作る。地図の火山の印を置くのに使う。
# 噴火警報・予報 (VFVO50) には火山の位置が載っているが、噴火速報 (VFVO56) には無いので、この表で補う。
# 依存はホストに入れず、コンテナの中で動かす (bun の slim には curl が無いので、取るのも bun。tools/areas/fetch.ts):
#   wslc run --rm -v "$PWD:/w" -w /w oven/bun:1.4.5-slim sh tools/volcanoes/build.sh
#
# 元: 気象庁ホームページの活火山の一覧 (https://www.jma.go.jp/bosai/volcano/const/volcano_list.json)。
# 気象庁のホームページの表示に使う JSON で、公式の API ではない (形が変わったら直す)。利用条件は気象庁ホームページの
# 利用規約 (公共データ利用規約 第 1.0 版)。コードは気象庁防災情報 XML のコード表「火山名」(PointVolcano) と同じ。
#
# 出力: 火山名のコード → [経度, 緯度, 名前]。いまは 117 か所 (気象庁の言う活火山の数 111 より
# 一覧の項目が多い)。年に何度も変わらない。.github/workflows/map-data.yml が 1 日 1 回流す。
set -eu
OUT=$(dirname "$0")/../../static/areas/volcano-points.json
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
# 取るのは tools/areas/fetch.ts (1 回 60 秒・10 MB まで。試し直し方もそこに書いてある)
bun "$(dirname "$0")/../areas/fetch.ts" \
  https://www.jma.go.jp/bosai/volcano/const/volcano_list.json "$WORK/volcano_list.json" 60 10
bun -e '
  const list = await Bun.file(process.argv[2]).json();
  const out = {};
  for (const v of list) {
    // 「全国の活火山」(900) のような、位置の無いまとめの項目は飛ばす
    if (!Array.isArray(v.latlon)) continue;
    const [lat, lon] = v.latlon.map(Number);
    if (!v.code || !Number.isFinite(lat) || !Number.isFinite(lon)) continue;
    out[v.code] = [lon, lat, v.name_jp];
  }
  await Bun.write(process.argv[1], JSON.stringify(out));
  console.log(`${Object.keys(out).length} 火山`);
' "$OUT" "$WORK/volcano_list.json"
