#!/bin/sh
# 気象庁の予報区等 GIS データ (シェープファイル) から、地図に重ねる GeoJSON を作る。
# 依存はホストに入れず、コンテナの中で動かす:
#   wslc run --rm -v "$PWD:/w" -w /w oven/bun:1.4.5-slim sh tools/areas/build.sh <zip を置いた所>
#
# 元: https://www.data.jma.go.jp/developer/gis.html
#   - *_AreaForecastLocalE_GIS.zip … 地震情報／細分区域 (面)
#   - *_AreaTsunami_GIS.zip        … 津波予報区 (線)
# 利用条件は気象庁ホームページの利用規約。出典は docs/map.md。いま使っているものは tools/areas/sources.txt。
# 新しいものが出たら tools/areas/update.sh が zip を取ってこれを流す (手で流してもよい)
#
# 出力 (static/areas/):
#   - quake-areas.geojson   … 細分区域の面 (code・name)。震度の色と、緊急地震速報の警報の地域を塗る
#   - quake-points.json     … 細分区域の中の 1 点 (code → [経度, 緯度])。震度のラベルを置く
#   - tsunami-areas.geojson … 津波予報区の線 (code・name)。警報・注意報の色を塗る
#
# 簡略化は 300m (docs/map.md の「区域の簡略化」で測って決めた)。
set -eu
SRC=${1:?zip を置いたディレクトリ}
DIR=$(dirname "$0")
OUT=$DIR/../../static/areas
MAPSHAPER="bunx mapshaper@0.7.101"
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# zip の中の名前は Shift_JIS (津波予報区は区切りが \)。中身の名前は使わないので、拡張子だけ残して付け直す。
# bun の slim には unzip が無いので、tools/areas/zip.ts で開く
for name in AreaForecastLocalE AreaTsunami; do
  bun "$DIR/zip.ts" "$(ls "$SRC"/*_"$name"_GIS.zip)" "$WORK/$name" area
done

# 属性 (dbf) は UTF-8
$MAPSHAPER -i "$WORK/AreaForecastLocalE/area.shp" encoding=utf8 \
  -filter-fields code,name \
  -simplify interval=300 weighted keep-shapes \
  -clean \
  -o "$OUT/quake-areas.geojson" format=geojson precision=0.001 force

$MAPSHAPER -i "$WORK/AreaForecastLocalE/area.shp" encoding=utf8 \
  -filter-fields code \
  -points inner \
  -o "$WORK/points.json" format=geojson precision=0.001 force
bun -e '
  const fc = JSON.parse(await Bun.file(process.argv[1]).text());
  const out = Object.fromEntries(fc.features.map((f) => [f.properties.code, f.geometry.coordinates]));
  await Bun.write(process.argv[2], JSON.stringify(out));
' "$WORK/points.json" "$OUT/quake-points.json"

$MAPSHAPER -i "$WORK/AreaTsunami/area.shp" encoding=utf8 \
  -filter-fields code,name \
  -simplify interval=300 weighted \
  -o "$OUT/tsunami-areas.geojson" format=geojson precision=0.001 force

ls -la "$OUT"
