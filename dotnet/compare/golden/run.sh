#!/bin/sh
# Bun 版の読み手で golden を作り直す (リポジトリの直下で動かす。CI はこの後に git diff で古い golden を見つける)
#   sh dotnet/compare/golden/run.sh
set -eu
for f in dotnet/compare/golden/*.ts; do
  case "$(basename "$f")" in write.ts | *-lib.ts) continue ;; esac
  bun "$f"
done
