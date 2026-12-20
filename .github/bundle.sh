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
# | `voicevox.txt`               | VOICEVOX のエンジンの取り方 (下)                                                                 |
# | `licenses/`                  | sonae・.NET と NuGet のパッケージ (`nuget/`)・画面に入った npm のパッケージ (`npm/`) のライセンス |
#
# **VOICEVOX のエンジンは入れない** (2 GB ほどあり、再配布もしない)。インストーラが利用者の機械に、
# VOICEVOX/voicevox_engine の GitHub のリリースから直に取る。取るもの (vvpp。zip で、大きいものは分けてある) の名前と
# sha256 を voicevox.txt に書く。sha256 は GitHub がリリースの添付に付けている digest で、ダウンロードせずに読める。
# バージョンは compose.prod.yml の voicevox/voicevox_engine のタグ (Renovate が上げる。Linux と同じバージョンにそろう)。
#
#   version 0.26.2
#   part <sha256> voicevox_engine-windows-cpu-0.26.2.vvpp
set -euo pipefail

target=$1 tag=$2 publish=$3 web=$4 out=$5
case "$target" in
  darwin-arm64) rid=osx-arm64 vv=macos-arm64 exe=Sonae lib='*.dylib' name=sonae ;;
  darwin-x64) rid=osx-x64 vv=macos-x64 exe=Sonae lib='*.dylib' name=sonae ;;
  windows-x64) rid=win-x64 vv=windows-cpu exe=Sonae.exe lib='*.dll' name=sonae.exe ;;
  *) echo "知らない target: $target" >&2; exit 2 ;;
esac

test -f "$publish/$exe" || { echo "$publish/$exe がありません (先に dotnet publish -r $rid)" >&2; exit 1; }
test -f "$web/assets.json" || { echo "$web/assets.json がありません (先に bun src/web/build.ts)" >&2; exit 1; }

vv_version=$(sed -nE 's#^ *image: voicevox/voicevox_engine:([0-9][^ ]*)$#\1#p' compose.prod.yml | head -1)
test -n "$vv_version" || { echo "compose.prod.yml に voicevox/voicevox_engine のタグがありません" >&2; exit 1; }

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
dotnet restore dotnet/src/Sonae/Sonae.csproj -r "$rid" > /dev/null
assets=dotnet/src/Sonae/obj/project.assets.json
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

# VOICEVOX の配布物の名前と sha256 (GitHub の API の digest)。1 つのもの (.vvpp) か、分けたもの (.001.vvppp, .002.vvppp …)
api="https://api.github.com/repos/VOICEVOX/voicevox_engine/releases/tags/$vv_version"
auth=()
if [ -n "${GH_TOKEN:-${GITHUB_TOKEN:-}}" ]; then auth=(-H "Authorization: Bearer ${GH_TOKEN:-$GITHUB_TOKEN}"); fi
curl -fsSL --retry 5 --retry-all-errors "${auth[@]}" -H "Accept: application/vnd.github+json" -o "$work/release.json" "$api"
prefix="voicevox_engine-$vv-$vv_version"
jq -r --arg one "$prefix.vvpp" --arg split "^$prefix\\.[0-9]{3}\\.vvppp$" '
  [.assets[] | select(.name == $one or (.name | test($split)))] | sort_by(.name)
  | if length == 0 then error("no vvpp") else . end
  | .[] | "part \(.digest | sub("^sha256:"; "")) \(.name)"' "$work/release.json" > "$work/parts"
# 1 つのものと分けたものの両方があれば、1 つのものだけ使う
if grep -q " $prefix.vvpp$" "$work/parts"; then grep " $prefix.vvpp$" "$work/parts" > "$work/parts.one" && mv "$work/parts.one" "$work/parts"; fi
grep -Eq '^part [0-9a-f]{64} ' "$work/parts" || { echo "VOICEVOX $vv_version の $vv の sha256 が読めません" >&2; cat "$work/parts" >&2; exit 1; }
{ echo "version $vv_version"; cat "$work/parts"; } > "$d/voicevox.txt"
cat "$d/voicevox.txt"

for f in "bin/$name" share/sonae/assets.json voicevox.txt licenses/sonae-LICENSE licenses/npm/npm.txt licenses/nuget/nuget.txt; do
  test -f "$d/$f" || { echo "$f がありません" >&2; exit 1; }
done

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
