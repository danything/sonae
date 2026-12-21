# JMA2001 走時表

`jma2001.json` は、sonae の地図に緊急地震速報の P 波・S 波の広がりの円を描くのに使う走時表です。
[`tools/traveltime/build.sh`](https://github.com/danything/sonae/blob/main/tools/traveltime/build.sh) で、気象庁の JMA2001 走時表を並べ替え、走時を 0.1 秒に丸めて作りました。

- 出典：気象庁ホームページ（[走時表・射出角表・速度構造データファイル](https://www.data.jma.go.jp/eqev/data/bulletin/catalog/appendix/trtime/trt_j.html)）。気象庁「JMA2001走時表」(`tjma2001.zip`) を加工して作成
- 利用条件: [気象庁ホームページの利用規約](https://www.jma.go.jp/jma/kishou/info/coment.html) (公共データ利用規約 第 1.0 版。CC BY 4.0 と互換)
- 形: `depths` (深さ km、0〜700)・`dists` (震央距離 km、0〜2000) の格子と、`p`・`s` (`[深さの番号][距離の番号]` の走時、秒)

sonae はこの表で円の半径だけを求めます。地点ごとの到達時刻や猶予の秒数は求めません (docs/design.md の 5 章)。
このファイルは上の利用規約のまま使えます。sonae のコードのライセンス (AGPL-3.0) はこのファイルには及びません。
