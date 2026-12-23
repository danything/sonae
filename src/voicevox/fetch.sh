#!/usr/bin/env bash
# 読み上げの声に使うもの (VOICEVOX CORE・VOICEVOX ONNX Runtime・声のモデル・Open JTalk の辞書) を取り、sha256 を比べて並べる。
# 取るものは files.txt。Dockerfile・.github/bundle.sh・readings.yml が使う。
#
#   src/voicevox/fetch.sh <linux-x64|linux-arm64|osx-arm64|osx-x64|win-x64> <出す先>
set -euo pipefail

case "$1" in
  linux-x64 | linux-arm64 | osx-arm64) core=$1 ort=$1 ;;
  osx-x64) core=osx-x64 ort=osx-x86_64 ;;
  win-x64) core=windows-x64 ort=win-x64 ;;
  *) echo "知らない rid: $1" >&2; exit 2 ;;
esac
out=$2
list=$(dirname "$0")/files.txt
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$out/licenses"

# files.txt の 1 行を取り、"$work/<2 つめの引数>" に置く
get() {
  local sum repo tag name
  read -r sum repo tag name < <(grep -F " $1" "$list")
  name=${name/'{}'/"${tag##*-}"}
  curl -fsSL --retry 5 --retry-all-errors -o "$work/$2" "https://github.com/$repo/releases/download/$tag/$name"
  echo "$sum  $work/$2" | sha256sum -c - > /dev/null || { echo "$name の sha256 が違います" >&2; exit 1; }
  # 声が変わるもののバージョン。変わったら sonae が読み上げの部品を作り直す
  echo "$repo $tag" >> "$work/version"
}

get "voicevox_core-$core-" core.zip
get "voicevox_onnxruntime-$ort-" ort.tgz
get 4.vvm 4.vvm
get TERMS.txt TERMS.txt
get README.txt README.txt
get open_jtalk_dic dic.tgz

# .NET の SDK のイメージには unzip が無い
if command -v unzip > /dev/null; then
  unzip -q "$work/core.zip" -d "$work/core"
else
  pwsh -NoProfile -Command "Expand-Archive -LiteralPath '$work/core.zip' -DestinationPath '$work/core'"
fi
mkdir "$work/ort" "$work/dic"
tar -xzf "$work/ort.tgz" -C "$work/ort" --strip-components 1
tar -xzf "$work/dic.tgz" -C "$work/dic" --strip-components 1

for lib in "$work"/core/*/lib/*voicevox_core.{so,dylib,dll} "$work"/ort/lib/*voicevox_onnxruntime.{so,dylib,dll}; do
  if [ -f "$lib" ]; then cp -L "$lib" "$out/"; fi
done
mkdir -p "$out/dic"
cp "$work"/dic/* "$out/dic/"
cp "$work/4.vvm" "$out/"
sort -u "$work/version" > "$out/version.txt"

cp "$work"/core/*/LICENSE "$out/licenses/voicevox_core-LICENSE"
cp "$work/ort/TERMS.txt" "$out/licenses/voicevox_onnxruntime-TERMS.txt"
cp "$work/ort/third-party-notices.html" "$out/licenses/voicevox_onnxruntime-third-party-notices.html"
cp "$work/TERMS.txt" "$out/licenses/voicevox_vvm-TERMS.txt"
cp "$work/README.txt" "$out/licenses/voicevox_vvm-README.txt"
cp "$work/dic/COPYING" "$out/licenses/open_jtalk_dic-COPYING"
chmod -R a+rX "$out"
ls -la "$out" "$out/licenses"
