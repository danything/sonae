#!/usr/bin/env bash
# Mac と Windows でそのまま動かす sonae 本体の配布物を組む (bundles.yml が呼ぶ。release.yml と installers.yml がそれを使う)。
#
#   .github/bundle.sh <darwin-arm64|darwin-x64|windows-x64> <タグ (v1.2.3。CI は dev)> <publish の出力> <画面の出力> <出す先のフォルダ>
#
# publish の出力は、その OS のランナーで組んだ Native AOT の `dotnet publish -r <osx-arm64|osx-x64|win-x64>`、
# 画面の出力は `bun src/web/build.ts` (どの OS でも同じ)。中身:
#
# | 置き場                       | 中身                                                                                             |
# | ---------------------------- | ------------------------------------------------------------------------------------------------ |
# | `bin/sonae` / `bin/sonae.exe` | 本体 (.NET の実行環境は要らない) と SQLite のライブラリ (`libe_sqlite3.dylib` / `e_sqlite3.dll`) |
# | `share/sonae/`               | 画面のファイル (本体は実行ファイルの隣の `../share/sonae` を読む。イメージと同じ)                 |
# | `lib/voicevox/`              | 読み上げの声に使うもの (src/voicevox/fetch.sh が並べる。ライセンスもこの中)                        |
# | `licenses/`                  | sonae・.NET と NuGet のパッケージ (`nuget/`)・画面に入った npm のパッケージ (`npm/`) のライセンス |
set -euo pipefail

target=$1 tag=$2 publish=$3 web=$4 out=$5
case "$target" in
  darwin-arm64) rid=osx-arm64 exe=Sonae lib='*.dylib' name=sonae ;;
  darwin-x64) rid=osx-x64 exe=Sonae lib='*.dylib' name=sonae ;;
  windows-x64) rid=win-x64 exe=Sonae.exe lib='*.dll' name=sonae.exe ;;
  *) echo "知らない target: $target" >&2; exit 2 ;;
esac

test -f "$publish/$exe" || { echo "$publish/$exe がありません (先に dotnet publish -r $rid)" >&2; exit 1; }
test -f "$web/assets.json" || { echo "$web/assets.json がありません (先に bun src/web/build.ts)" >&2; exit 1; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
d="$work/sonae"
mkdir -p "$d/bin" "$d/share" "$d/licenses/nuget"

cp "$publish/$exe" "$d/bin/$name"
# shellcheck disable=SC2086
cp "$publish"/$lib "$d/bin/"
chmod 755 "$d/bin/$name"
cp -R "$web" "$d/share/sonae"
# 画面のライセンスは licenses/ にまとめる (イメージでは share/sonae/licenses のまま)
mv "$d/share/sonae/licenses" "$d/licenses/npm"
cp LICENSE "$d/licenses/sonae-LICENSE"

# NuGet のパッケージ (.NET の実行環境と ASP.NET Core は AOT で本体に入るパック) のライセンスの文と一覧。
# 同じ rid で restore して、project.assets.json に載ったパッケージと、AOT が取るパック (downloadDependencies) を見る
dotnet restore src/Sonae/Sonae.csproj -r "$rid" > /dev/null
assets=src/Sonae/obj/project.assets.json
packages=$(jq -r '.packageFolders | keys[0]' "$assets")
{
  jq -r '.libraries[] | select(.type == "package") | .path' "$assets"
  # version は "[11.0.1]" か "[11.0.1, 11.0.1]" の形
  jq -r '.project.frameworks[].downloadDependencies[]? | "\(.name | ascii_downcase)/\(.version | ltrimstr("[") | rtrimstr("]") | split(",")[0] | gsub(" "; ""))"' "$assets"
} | sort -u | while read -r path; do
  dir="$packages$path"
  # downloadDependencies には、この rid で取らないパックも載る
  [ -d "$dir" ] || continue
  pkg=${path%/*} version=${path#*/}
  license=$(sed -nE 's#.*<license type="expression">([^<]*)</license>.*#\1#p' "$dir"/*.nuspec | head -1)
  echo "$pkg $version ${license:-(nuspec に無い。文を見る)}" >> "$d/licenses/nuget/nuget.txt"
  find "$dir" -maxdepth 1 -type f \( -iname 'license*' -o -iname 'third-party-notices*' -o -iname 'thirdpartynotices*' -o -iname 'notice*' \) |
    while read -r f; do
      mkdir -p "$d/licenses/nuget/$pkg"
      cp "$f" "$d/licenses/nuget/$pkg/"
    done
done
cat "$d/licenses/nuget/nuget.txt"
# 本体に入る .NET・ASP.NET Core のパックと AOT のコンパイラのものが載ったか (取りこぼしても restore は通るので、ここで見る)
for want in microsoft.netcore.app.runtime microsoft.aspnetcore.app.runtime runtime.$rid.microsoft.dotnet.ilcompiler; do
  grep -q "^$want" "$d/licenses/nuget/nuget.txt" || { echo "nuget.txt に $want がありません" >&2; exit 1; }
done

src/voicevox/fetch.sh "$rid" "$d/lib/voicevox"

for f in "bin/$name" share/sonae/assets.json lib/voicevox/4.vvm licenses/sonae-LICENSE licenses/npm/npm.txt licenses/nuget/nuget.txt; do
  test -f "$d/$f" || { echo "$f がありません" >&2; exit 1; }
done

# fetch.sh は、名前の変わったライブラリを黙って飛ばす。CORE と ONNX Runtime の 2 つがそろったかを見る
[ "$(find "$d/lib/voicevox" -maxdepth 1 -name '*voicevox_core.*' -o -name '*voicevox_onnxruntime.*' | wc -l)" -eq 2 ] || { echo "lib/voicevox に CORE と ONNX Runtime がそろっていません" >&2; exit 1; }

mkdir -p "$out"
case "$target" in
  windows-*)
    asset="sonae-${tag#v}-$target.zip"
    (cd "$d" && zip -qr9 "$work/$asset" .)
    ;;
  *)
    asset="sonae-${tag#v}-$target.tar.gz"
    tar -czf "$work/$asset" -C "$d" .
    ;;
esac
mv "$work/$asset" "$out/$asset"
(cd "$out" && sha256sum "$asset" > "$asset.sha256")
ls -la "$out/$asset"
