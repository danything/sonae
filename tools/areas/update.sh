#!/bin/sh
# 気象庁の予報区等 GIS データとコード表に新しいものが出ていたら、取ってきて static/areas/ を作り直す。
# 週 1 回 GitHub Actions (.github/workflows/jma-gis.yml) が流す。手元ではホストに何も入れず、コンテナの中で動かす:
#   wslc run --rm -v "$PWD:/w" -w /w oven/bun:1.4.5-slim sh tools/areas/update.sh
#
# いま使っているものは tools/areas/sources.txt。次の 2 つのページの一番新しいファイル名と比べる:
#   - https://www.data.jma.go.jp/developer/gis.html … AreaForecastLocalE・AreaTsunami・AreaInformationCity_weather の zip
#   - https://xml.kishou.go.jp/tec_material.html    … コード表 jmaxml_*_Code.zip
# どれも同じなら何もしない (zip も取らない)。新しいものがあれば、要る zip だけ取って作り直す:
#   - AreaForecastLocalE か AreaTsunami … build.sh と build-weather.sh (市町村等が入る細分区域・津波予報区も変わるため)
#   - AreaInformationCity_weather かコード表 … build-weather.sh
# 作り直したら sources.txt と docs/map.md の日付を書き換える。SUMMARY を渡すと、変わったものをそのファイルに書く (PR の本文)。
# ページから zip の名前が取れないとき (ページの構成が変わったとき) と、リンクがページと別のホストを指すときと、
# ページか zip を取れないとき (試し直し方は fetch.ts) は 1 で終わる
set -eu
DIR=$(dirname "$0")
ROOT=$DIR/../..
SOURCES=$DIR/sources.txt
MAP=$ROOT/docs/map.md
GIS_PAGE=https://www.data.jma.go.jp/developer/gis.html
CODE_PAGE=https://xml.kishou.go.jp/tec_material.html
SUMMARY=${SUMMARY:-/dev/null}
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# fetch.ts で取る (<URL> <書く先> <1 回の上限 (秒)> <大きさの上限 (MB)>)
fetch() { bun "$DIR/fetch.ts" "$1" "$2" "$3" "$4"; }

fetch "$GIS_PAGE" "$WORK/gis.html" 60 10
fetch "$CODE_PAGE" "$WORK/code.html" 60 10

# ページのリンク (href) から、名前に合う zip を探す。日付の古いものも並んだまま残るので、一番新しい日付のものを取る
links() { grep -o -E "href=\"[^\"]*$2\"" "$1" | sed -e 's/^href="//' -e 's/"$//' | sort -u; }
latest_link() {
  found=$(links "$1" "$2" | awk -F/ '{ print $NF "\t" $0 }' | sort | tail -n 1 | cut -f 2)
  if [ -z "$found" ]; then
    echo "$1 に $2 のリンクが無い (ページの構成が変わった?)" >&2
    exit 1
  fi
  echo "$found"
}
current() { sed -n "s/^$1 //p" "$SOURCES"; }

KEYS="AreaForecastLocalE AreaTsunami AreaInformationCity_weather Code"
pattern() {
  case $1 in
    Code) echo 'jmaxml_[0-9]{8}_Code\.zip' ;;
    *) echo "[0-9]{8}_$1_GIS\\.zip" ;;
  esac
}
page() { if [ "$1" = Code ]; then echo "$WORK/code.html"; else echo "$WORK/gis.html"; fi; }
base() { if [ "$1" = Code ]; then echo "$CODE_PAGE"; else echo "$GIS_PAGE"; fi; }

quake=false
weather=false
: > "$WORK/summary.md"
for key in $KEYS; do
  link=$(latest_link "$(page "$key")" "$(pattern "$key")")
  new=${link##*/}
  old=$(current "$key")
  echo "$key" "$new" >> "$WORK/sources"
  # 古い日付の zip も並んだまま残る。区域を変える日より前に、変えた後の zip が並ぶこともあるので、2 つ以上あれば PR で使い始める日を確かめてもらう
  count=$(links "$(page "$key")" "$(pattern "$key")" | wc -l)
  if [ "$count" -gt 1 ]; then
    echo "- **${key} の zip が ${count} つ並んでいる** ($(links "$(page "$key")" "$(pattern "$key")" | sed 's|.*/||' | tr '\n' ' ')): 一番新しい \`${new}\` を取った。使い始める日をページで確かめる" >> "$WORK/summary.md"
  fi
  if [ "$new" = "$old" ]; then
    continue
  fi
  # 名前の頭の日付で比べる (jmaxml_ も同じ形)。ページの一番新しいものが記録より古いのは何かがおかしいので止める
  if [ "$(printf '%s\n%s\n' "$old" "$new" | sort | tail -n 1)" != "$new" ]; then
    echo "$key: ページの一番新しい $new が、今の $old より古い" >&2
    exit 1
  fi
  echo "- ${key}: \`${old}\` → \`${new}\`" >> "$WORK/summary.md"
  case $key in
    AreaForecastLocalE | AreaTsunami) quake=true ;;
    *) weather=true ;;
  esac
done

if [ "$quake" = false ] && [ "$weather" = false ]; then
  echo "変化なし: $(tr '\n' ' ' < "$WORK/sources")"
  exit 0
fi
if [ "$quake" = true ]; then
  weather=true
fi

# 作り直すのに要る zip を取る (1 つ 90〜150 MB。コード表は 2 MB ほど)。日付の違う zip が同じ所に並ばないよう、取るのは各 1 つ。
# リンクが絶対 URL でも、ページと同じホストの https でなければ取らない
mkdir "$WORK/zips"
need() {
  if [ "$quake" = true ]; then
    echo AreaForecastLocalE AreaTsunami
  fi
  echo AreaInformationCity_weather Code AreaForecastLocalE
}
for key in $(need | tr ' ' '\n' | sort -u); do
  link=$(latest_link "$(page "$key")" "$(pattern "$key")")
  url=$(bun -e '
    const page = new URL(process.argv[2]);
    const url = new URL(process.argv[1], page);
    if (url.protocol !== "https:" || url.host !== page.host) {
      console.error(`${url.href} はページ (${page.host}) と別のホストか https でないので取らない`);
      process.exit(1);
    }
    console.log(url.href);
  ' "$link" "$(base "$key")")
  echo "取る: $url"
  fetch "$url" "$WORK/zips/${link##*/}" 600 300
done

if [ "$quake" = true ]; then
  sh "$DIR/build.sh" "$WORK/zips"
fi
sh "$DIR/build-weather.sh" "$WORK/zips"

# 記録と docs/map.md の日付を書き換える
{
  sed -n '/^#/p' "$SOURCES"
  cat "$WORK/sources"
} > "$WORK/sources.txt"
cp "$WORK/sources.txt" "$SOURCES"

date_of() { current "$1" | sed -E 's/^(jmaxml_)?([0-9]{4})([0-9]{2})([0-9]{2})_.*/\2-\3-\4/'; }
sed -i -E \
  -e "s/[0-9]{8}_AreaInformationCity_weather_GIS\\.zip/$(current AreaInformationCity_weather)/g" \
  -e "s/[0-9]{8}_AreaForecastLocalE_GIS\\.zip/$(current AreaForecastLocalE)/g" \
  -e "s/「市町村等（気象警報等）」\\([0-9]{4}-[0-9]{2}-[0-9]{2}/「市町村等（気象警報等）」($(date_of AreaInformationCity_weather)/g" \
  -e "s/「地震情報／細分区域」\\([0-9]{4}-[0-9]{2}-[0-9]{2}/「地震情報／細分区域」($(date_of AreaForecastLocalE)/g" \
  -e "s/「津波予報区」\\([0-9]{4}-[0-9]{2}-[0-9]{2}/「津波予報区」($(date_of AreaTsunami)/g" \
  -e "s/コード表 \`jmaxml_\\*_Code\\.zip\` \\([0-9]{4}-[0-9]{2}-[0-9]{2}\\)/コード表 \`jmaxml_*_Code.zip\` ($(date_of Code))/g" \
  "$MAP"

# 更新履歴の新しい 3 行を添える (何が変わったかの説明)。ページの構成が変わって読めなければ、そう書く
history=$(sed -n '/更新履歴/,/<\/table>/p' "$WORK/gis.html" | tr -d '\r' | grep '<tr>' | head -n 3 |
  sed -e 's/<[^>]*>/ /g' -e 's/  */ /g' -e 's/^ */- /' -e 's/ *$//' || true)
{
  echo "変わった zip:"
  echo
  cat "$WORK/summary.md"
  echo
  echo "GIS データのページの更新履歴 (新しい 3 行):"
  echo
  echo "${history:-"- 読めなかった (ページの構成が変わった?)。$GIS_PAGE で確かめる"}"
} > "$SUMMARY"
cat "$WORK/summary.md"
