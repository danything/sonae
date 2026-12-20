// 受信を終えた A の DB (/src) を、画面の突き合わせの A と B の置き場 (/a・/b) へ写し、開く URL の id と止める時刻を決める。
// 写しは VACUUM INTO (WAL の中身も入った 1 つのファイル)。持ち主は実行イメージと同じ 1000:1000
//
//   bun prepare.ts <出力の JSON>
import { Database } from "bun:sqlite";
import { chownSync, rmSync } from "node:fs";

const out = process.argv[2];
if (!out) {
  console.error("usage: bun prepare.ts <cases.json>");
  process.exit(2);
}
const db = new Database("/src/sonae.db");
// tests/fixtures に訓練の緊急地震速報が無いので、新しい報を写して訓練の報を 1 つ作る (Store と同じ鍵 `<id>-training`)。
// id は通常の報と重ならないものにする (通常の報があると、リンクはそちらを開く)
db.run(
  `INSERT OR IGNORE INTO eews (event_id, status, issued_at, data)
   SELECT '19990101000000-training', 'training', issued_at,
     json_set(data, '$.eventId', '19990101000000', '$.status', 'training')
   FROM eews WHERE status = 'normal' ORDER BY datetime(issued_at) DESC LIMIT 1`,
);
for (const dir of ["/a", "/b"]) {
  rmSync(`${dir}/sonae.db`, { force: true });
  db.run(`VACUUM INTO '${dir}/sonae.db'`);
  chownSync(dir, 1000, 1000);
  chownSync(`${dir}/sonae.db`, 1000, 1000);
}

const one = (sql: string) =>
  (db.query(sql).get() as { v: string | null } | null)?.v ?? null;
const ids = {
  q: one(
    "SELECT id AS v FROM quakes ORDER BY datetime(updated_at) DESC LIMIT 1",
  ),
  t: one(
    "SELECT id AS v FROM tsunamis WHERE status = 'normal' ORDER BY datetime(issued_at) DESC LIMIT 1",
  ),
  e: one(
    "SELECT json_extract(data, '$.eventId') AS v FROM eews WHERE status = 'normal' ORDER BY datetime(issued_at) DESC LIMIT 1",
  ),
  // 訓練の緊急地震速報 (一覧には出ないが、リンクで開けば先頭に「訓練」と出す)
  eTraining: one(
    "SELECT json_extract(data, '$.eventId') AS v FROM eews WHERE status <> 'normal' ORDER BY datetime(issued_at) DESC LIMIT 1",
  ),
  v: one(
    "SELECT id AS v FROM volcanoes ORDER BY datetime(reported_at) DESC LIMIT 1",
  ),
  wOffice: one(
    "SELECT 'office-' || office AS v FROM weather_warnings ORDER BY datetime(reported_at) DESC LIMIT 1",
  ),
  w: one(
    "SELECT id AS v FROM weather_infos ORDER BY datetime(reported_at) DESC LIMIT 1",
  ),
  i: one(
    "SELECT id AS v FROM advisories ORDER BY datetime(reported_at) DESC LIMIT 1",
  ),
  f: one(
    "SELECT id AS v FROM foreign_quakes ORDER BY datetime(updated_at) DESC LIMIT 1",
  ),
};
// 止める時刻: いちばん新しいイベントの 5 分後 (分にそろえる)。ws.ts の「今の地震」も入るので、受けた日の時刻になる
const last = Date.parse(
  one("SELECT max(at) AS v FROM events") ?? "2026-01-01T00:00:00Z",
);
const now = new Date(
  Math.floor((last + 300_000) / 60_000) * 60_000,
).toISOString();
db.close();
await Bun.write(out, JSON.stringify({ now, ids }, null, 2));
console.log(JSON.stringify({ now, ids }));
