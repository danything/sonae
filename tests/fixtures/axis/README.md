# AXIS (合同会社プリオリス) の `eew` チャンネルの JSON

**どれも sonae が自分で作ったもの (`made-`) です。** AXIS から受けた本物のメッセージは入れていません。

- 外側の形 (`channel` と `message`) と、接続の後の `hello`・上限を超えたときの `error: Connection limit exceeded. max=2` は、AXIS の文書
  (https://axis.prioris.jp/docs/message/format/ と https://axis.prioris.jp/docs/stream/subscriber/) のとおり
- `message` の中身の形 (`Title`・`OriginDateTime`・`ReportDateTime`・`EventID`・`Serial`・`Hypocenter` (`Code`・`Name`・`Coordinate` (経度・緯度の並び)・`Depth`・`Description`)・
  `Intensity`・`Magnitude`・`Flag` (`is_final`・`is_cancel`・`is_training`)・`Forecast[]` (`Code`・`Name`・`Intensity` の `From`・`To`・`Description`)・`Text`) は、
  AXIS の形の文書がログインの後ろにあって読めないので、公開されている受信の例 (Kiriyashiki/WebQuake の `test/samples/AXIS-EEW.json`。MIT で、
  README に「自由に使ってよく、クレジットも要らない」とある) の形に合わせた。項目の並びと値の書き方 (「5-」「5弱」「40km」) だけを合わせ、値は作り物
- 警報の電文の報数が予報と別の数え方になる (予報の第 5 報と同じ時刻に、警報の第 1 報が来る) のも、同じ例で確かめた
- `made-forecast.json`・`made-warning.json`・`made-forecast-after.json`・`made-cancel.json` は 1 つの地震の流れ (予報 → 警報 → 続きの予報 → 取消)。
  地震識別番号・時刻・震源・予測震度は作り物
- 仮定震源 (PLUM 法・レベル法) を示す項目が例に無いので、M 1.0・深さ 10km の組を仮定震源とみなしている (`axis-json.ts`)。本物の速報の形と照らして確かめたら、この決め方と試験を見直す
