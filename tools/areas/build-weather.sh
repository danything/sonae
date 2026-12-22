#!/bin/sh
# 気象警報・注意報を塗る市町村等の面と、市町村等の表を作る。ホストに何も入れず、コンテナの中で動かす:
#   wslc run --rm -v "$PWD:/w" -w /w oven/bun:1.5.0-slim sh tools/areas/build-weather.sh <zip を置いた所>
#
# 元 (どれも気象庁ホームページの利用規約。出典は docs/map.md):
#   いま使っているものは tools/areas/sources.txt。新しいものが出たら tools/areas/update.sh が zip を取ってこれを流す (手で流してもよい)
#   - https://www.data.jma.go.jp/developer/gis.html
#     - *_AreaInformationCity_weather_GIS.zip … 市町村等 (気象警報等) の面。日付の違う zip を同じ所に置かない (1 つだけ置く)
#     - *_AreaForecastLocalE_GIS.zip         … 地震情報／細分区域の面 (市町村等がどの細分区域に入るかを決める)
#   - https://xml.kishou.go.jp/tec_material.html
#     - jmaxml_*_Code.zip                     … コード表 (市町村等の名前と、属する一次細分区域・府県予報区)
#
# 出力 (static/areas/):
#   - warning-areas.geojson … 市町村等の面 (code・name)。警報・注意報の段の色を塗る
#   - cities.json           … 市町村等の名前・府県予報区・一次細分区域・地震の細分区域 (tools/areas/cities.ts) と、
#                             沿岸が入る津波予報区 (tools/areas/tsunami-cities.ts。気象庁の市町村対応表を書き写した tsunami-cities.tsv から)
#   - offices.json          … 府県予報区ごとの市町村等と、その面の外枠 (tools/areas/offices.ts)
set -eu
SRC=${1:?zip を置いたディレクトリ}
DIR=$(dirname "$0")
OUT=$DIR/../../static/areas
MAPSHAPER="bunx mapshaper@0.7.101"
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# zip の中の名前は Shift_JIS なので、拡張子だけ残して付け直す
bun "$DIR/zip.ts" "$(ls "$SRC"/*_AreaInformationCity_weather_GIS.zip)" "$WORK/city" area
bun "$DIR/zip.ts" "$(ls "$SRC"/*_AreaForecastLocalE_GIS.zip)" "$WORK/quake" area

# 属性 (dbf) は UTF-8。コードの無い面 (北方領土・境界の決まっていない土地) は除く。
# 簡略化は 300m (docs/map.md の「区域の簡略化」。600m では海沿いの町が面から外れ、現在地の市町村等を取り違えた)
$MAPSHAPER -i "$WORK/city/area.shp" encoding=utf8 \
  -filter 'regioncode != ""' \
  -rename-fields code=regioncode \
  -filter-fields code,name \
  -simplify interval=300 weighted keep-shapes \
  -clean \
  -o "$OUT/warning-areas.geojson" format=geojson precision=0.001 force

# 市町村等の面の中の 1 点が、どの地震情報／細分区域に入るか
$MAPSHAPER -i "$WORK/quake/area.shp" encoding=utf8 name=quake \
  -rename-fields quake=code \
  -filter-fields quake \
  -i "$WORK/city/area.shp" encoding=utf8 name=city \
  -filter 'regioncode != ""' \
  -rename-fields code=regioncode \
  -filter-fields code \
  -points inner \
  -join quake fields=quake \
  -o "$WORK/points.json" format=geojson precision=0.001 force

bun "$DIR/cities.ts" "$(ls "$SRC"/jmaxml_*_Code.zip)" "$WORK/points.json" "$OUT/cities.json"

# 沿岸の市町村等に津波予報区を足す (7 列目。予報区のコードは tsunami-areas.geojson から引く。build.sh で作ったもの)
bun "$DIR/tsunami-cities.ts"

# 府県予報区ごとの市町村等と面の外枠 (地図で選んだ府県予報区を縁取り、寄せる)
bun "$DIR/offices.ts" "$OUT/warning-areas.geojson" "$OUT/cities.json" "$OUT/offices.json"

# 読み上げに出る地名と、気象庁のふりがな (docs/design.md の 2.4)
bun "$DIR/../readings/names.ts" "$(ls "$SRC"/jmaxml_*_Code.zip)" "$DIR/../readings/names.tsv"

ls -la "$OUT"
