# AXIS (合同会社プリオリス) の `eew` と `jmx-*` チャンネルの JSON

**どれも sonae が自分で作ったもの (`made-`) です。** AXIS から受けた本物のメッセージは入れていません。

- 外側の形 (`channel` と `message`) と、接続の後の `hello`・上限を超えたときの `error: Connection limit exceeded. max=2` は、AXIS の文書
  (https://axis.prioris.jp/docs/message/format/ と https://axis.prioris.jp/docs/stream/subscriber/) のとおり
- `message` の中身の形 (`Title`・`OriginDateTime`・`ReportDateTime`・`EventID`・`Serial`・`Hypocenter` (`Code`・`Name`・`Coordinate` (経度・緯度の並び)・`Depth`・`Description`)・
  `Intensity`・`Magnitude`・`Flag` (`is_final`・`is_cancel`・`is_training`)・`Forecast[]` (`Code`・`Name`・`Intensity` の `From`・`To`・`Description`)・`Text`) は、
  AXIS の形の文書がログインの後ろにあって読めないので、公開されている受信の例の `AXIS-EEW.json` の形に合わせた。
  受信の例は Kiriyashiki/WebQuake (https://github.com/Kiriyashiki/WebQuake/tree/main/test/samples、リポジトリは MIT) にあり、
  そのフォルダの README に「これらのサンプルは自由に使用でき、クレジット表示も不要です」とある。項目の並びと値の書き方 (「5-」「5弱」「40km」) だけを合わせ、値は作り物
- 警報の電文の報数が予報と別の数え方になる (予報の第 5 報と同じ時刻に、警報の第 1 報が来る) のも、同じ例で確かめた
- `made-forecast.json`・`made-warning.json`・`made-forecast-after.json`・`made-cancel.json` は 1 つの地震の流れ (予報 → 警報 → 続きの予報 → 取消)。
  地震識別番号・時刻・震源・予測震度は作り物
- 仮定震源 (PLUM 法・レベル法) を示す項目が例に無いので、M 1.0・深さ 10km の組を仮定震源とみなしている (`axis-json.ts`)。本物の速報の形と照らして確かめたら、この決め方と試験を見直す
- `made-jmx-VXSE52.json` は `jmx-seismology` の作り物。中身は気象庁のサンプル電文 `tests/fixtures/jma/32-35_06_01_240613_VXSE52.xml` と同じ電文を、
  AXIS の形にしたもの。形 (`uuid_` が気象庁のフィードの電文のファイル名・属性は先頭が小文字のキーで `type` は `type_`・属性のある要素の文字は `valueOf_`・
  名前空間の前置きが無い・幾つも来うる要素はいつも並び (`Earthquake`・`Magnitude`・`Coordinate`・`Headline/Information`)・`Control/DateTime` が `+00:00`・
  空の報数が `""`) は、AXIS の文書 (https://axis.prioris.jp/docs/message/format/) の例と、同じ受信の例にある `jmx-seismology` の JSON (`VXSE51`・`VXSE52`・`VXSE53`・`VXSE61`・`VXSE62`) と、同じ電文の気象庁の XML の組に合わせた
- 公開の受信の例の JSON そのものは入れていない (AXIS から受けたものなので)。組で確かめた結果は docs/design.md の 2.1 に書いた
