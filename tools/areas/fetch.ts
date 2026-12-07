/**
 * 気象庁のページか zip を取って、ファイルに書く。update.sh から呼ぶ (bun の slim には curl が無い)。
 *   bun tools/areas/fetch.ts <URL> <書く先> <1 回の上限 (秒)>
 *
 * GitHub Actions のランナーから xml.kishou.go.jp へは、ときどき接続が切れたり応答が返らなかったりする
 * (2026-12-07 に確かめた。31 回中 5 回)。上限を付けずに待つと bun の fetch が 6 分ほど返らないので、
 * 1 回ごとに上限を付け、間を空けて 3 回まで試す。3 回とも取れなければ、URL と理由を出して 1 で終わる。
 */
const [url, out, seconds] = process.argv.slice(2);
const limitMs = Number(seconds) * 1000;
if (!url || !out || !(Number.isFinite(limitMs) && limitMs > 0)) {
  console.error("使い方: bun fetch.ts <URL> <書く先> <1 回の上限 (秒)>");
  process.exit(2);
}
const TRIES = 3;
const WAIT_MS = 15_000;

for (let i = 1; i <= TRIES; i++) {
  const start = performance.now();
  const took = () => `${((performance.now() - start) / 1000).toFixed(1)} 秒`;
  try {
    const res = await fetch(url, {
      headers: { "User-Agent": "sonae (+https://github.com/danything/sonae)" },
      signal: AbortSignal.timeout(limitMs),
    });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const bytes = await Bun.write(out, res);
    console.error(`取った: ${url} (${bytes} バイト、${took()})`);
    process.exit(0);
  } catch (e) {
    const reason = e instanceof Error ? `${e.name}: ${e.message}` : String(e);
    console.error(
      `${url} を取れない (${i}/${TRIES} 回目、${took()}): ${reason}`,
    );
    if (i < TRIES) await Bun.sleep(WAIT_MS);
  }
}
process.exit(1);
