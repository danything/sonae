// 受信を入れた A に tests/fixtures の電文を受けさせ、落ち着くまで待つ (画面の突き合わせの DB を作るため)。
// 落ち着いた: 気象庁のフィードを 2 回 (条件つき GET まで) 取り、/api/stream のイベントの数が 3 回続けて変わらない
//
//   bun settle.ts <A の URL> <まねの URL>
import { counts, waitProxy, waitReady } from "../lib.ts";

const [base, proxy] = process.argv.slice(2);
if (!base || !proxy) {
  console.error("usage: bun settle.ts <A> <proxy>");
  process.exit(2);
}
await waitProxy(proxy);
await waitReady(base);

/** 埋め直しのイベントの数 (最初の status で閉じる) */
async function events(): Promise<number> {
  const res = await fetch(`${base}/api/stream?after=0`);
  if (!res.ok || !res.body) throw new Error(`${base}: ${res.status}`);
  const reader = res.body.getReader();
  const dec = new TextDecoder();
  let buf = "";
  let n = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) throw new Error(`${base}: status の前に閉じた`);
    buf += dec.decode(value, { stream: true });
    let i: number;
    while ((i = buf.indexOf("\n\n")) >= 0) {
      const frame = buf.slice(0, i);
      buf = buf.slice(i + 2);
      if (/^event: ?resync$/m.test(frame)) throw new Error("resync (多すぎる)");
      if (/^event: ?status$/m.test(frame)) {
        await reader.cancel().catch(() => {});
        return n;
      }
      if (/^id:/m.test(frame)) n++;
    }
  }
}

let prev = -1;
let same = 0;
for (const deadline = Date.now() + 240_000; ;) {
  await Bun.sleep(3_000);
  let n: number;
  try {
    n = await events();
  } catch (e) {
    if (Date.now() > deadline) throw e;
    continue;
  }
  const polled = (await counts(proxy)).some(
    (c) => c.includes("eqvol.xml") && c.includes('"inm":"\\"feed1\\""'),
  );
  same = n === prev ? same + 1 : 0;
  prev = n;
  if (polled && same >= 2) {
    console.log(`受信が落ち着きました (イベント ${n} 件)`);
    break;
  }
  if (Date.now() > deadline) {
    console.log(
      `落ち着きませんでした (イベント ${n} 件、2 回目のフィード ${polled})`,
    );
    break;
  }
}
