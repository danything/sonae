// 受信を入れた A と B の /api/stream?after=0 を読み、配られたイベントと情報源の状態を突き合わせる。
// 情報源をまたぐ順序は揺れるので、seq の並びではなく (type, data) の集まりで比べる。
// 最後に、配信元のまねが受けた要求 (同じ要求は 1 つにまとめる) も突き合わせる。
//
//   bun receive.ts <A の URL> <B の URL> <A のまねの URL> <B のまねの URL>
const [a, b, proxyA, proxyB] = process.argv.slice(2);
if (!a || !b || !proxyA || !proxyB) {
  console.error("usage: bun receive.ts <A> <B> <proxyA> <proxyB>");
  process.exit(2);
}

import { subscription, subscriptionKeys, waitReady } from "./lib.ts";

// 受けた報を Broker が Web Push と Webhook へ送るよう、起きたらすぐに購読と Webhook を足す
// (ws.ts が今の時刻の地震を後から送る。信頼するネットワークの人として)
{
  const keys = await subscriptionKeys(proxyA);
  await Promise.all(
    [a, b].map(async (base) => {
      await waitReady(base);
      const put = async (path: string, method: string, body: unknown) => {
        const res = await fetch(base + path, {
          method,
          headers: { "content-type": "application/json" },
          body: JSON.stringify(body),
        });
        if (!res.ok)
          throw new Error(`${base}${path}: ${res.status} ${await res.text()}`);
      };
      await put("/api/push", "PUT", {
        subscription: subscription(keys, "receive-1"),
        prefs: { quake: "everywhere", quakeMin: "1", eew: "everywhere" },
        label: "受信",
      });
      await put("/api/webhooks", "POST", {
        url: "https://hook.test/receive",
        prefs: { quake: "everywhere", quakeMin: "1" },
      });
      await put("/api/webhooks", "POST", {
        url: "https://discord.com/api/webhooks/2/receive",
        prefs: { quake: "nearby", home: { pref: "47", name: "沖縄県" } },
      });
    }),
  );
}

interface Got {
  events: { type: string; data: unknown }[];
  status: Record<string, unknown>[];
}

/** 埋め直しを全部と、その後の最初の status を読んで閉じる */
async function stream(base: string): Promise<Got> {
  const res = await fetch(`${base}/api/stream?after=0`);
  if (!res.ok || !res.body) throw new Error(`${base}: ${res.status}`);
  const got: Got = { events: [], status: [] };
  const dec = new TextDecoder();
  let buf = "";
  const reader = res.body.getReader();
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    buf += dec.decode(value, { stream: true });
    let i: number;
    while ((i = buf.indexOf("\n\n")) >= 0) {
      const frame = buf.slice(0, i);
      buf = buf.slice(i + 2);
      const f: Record<string, string> = {};
      for (const line of frame.split("\n")) {
        const c = line.indexOf(":");
        if (c > 0) f[line.slice(0, c)] = line.slice(c + 1).trimStart();
      }
      if (f.event === "resync") throw new Error(`${base}: resync (多すぎる)`);
      if (f.event === "status") {
        got.status = JSON.parse(f.data!);
        await reader.cancel().catch(() => {});
        return got;
      }
      if (f.id && f.event)
        got.events.push({ type: f.event, data: JSON.parse(f.data!) });
    }
  }
  throw new Error(`${base}: status の前に閉じた`);
}

/** 受けた時刻など、今の時刻の入る値を外す (前後 1 日の ISO の時刻と、エポックのミリ秒) */
const started = Date.now();
function norm(v: unknown): unknown {
  if (Array.isArray(v)) return v.map(norm);
  if (v && typeof v === "object")
    return Object.fromEntries(
      Object.entries(v)
        .map(([k, x]) => [k, norm(x)])
        .sort(([x], [y]) => (x! < y! ? -1 : 1)),
    );
  const t =
    typeof v === "string" && /^\d{4}-\d\d-\d\dT/.test(v)
      ? Date.parse(v)
      : typeof v === "number" && v > 1e12
        ? v
        : NaN;
  return Math.abs(t - started) < 86_400_000 ? "<now>" : v;
}

const counts = async (proxy: string) =>
  (
    (await (
      await fetch("http://counts.test/", { proxy } as RequestInit)
    ).json()) as Record<string, unknown>[]
  ).map((c) => JSON.stringify(c));

// 落ち着くまで待つ: 両方の気象庁のフィードを 2 回 (条件つき GET まで) 取り、イベントの数が 3 回続けて変わらない
let prev = "";
let same = 0;
let x: Got | undefined;
let y: Got | undefined;
for (const deadline = Date.now() + 240_000; ;) {
  await Bun.sleep(3_000);
  try {
    [x, y] = await Promise.all([stream(a), stream(b)]);
  } catch (e) {
    if (Date.now() > deadline) throw e;
    continue;
  }
  const polled = (await Promise.all([proxyA, proxyB].map(counts))).every(
    (cs) =>
      cs.some(
        (c) => c.includes("eqvol.xml") && c.includes('"inm":"\\"feed1\\""'),
      ) &&
      // 今の時刻の地震 (ws.ts) を Web Push と Webhook へ送り終えた
      cs.some((c) => c.includes("receive-1")) &&
      cs.some((c) => c.includes("hook.test/receive")),
  );
  const now = `${x.events.length}/${y.events.length}`;
  same = now === prev ? same + 1 : 0;
  prev = now;
  if (polled && same >= 2) break;
  if (Date.now() > deadline) {
    console.log(`落ち着きませんでした (${now}、2 回目のフィード ${polled})`);
    break;
  }
}

let diffs = 0;
const bag = (g: Got) => {
  const m = new Map<string, number>();
  for (const e of g.events) {
    const k = JSON.stringify([e.type, norm(e.data)]);
    m.set(k, (m.get(k) ?? 0) + 1);
  }
  return m;
};
const [ba, bb] = [bag(x!), bag(y!)];
const types = new Map<string, number>();
for (const e of x!.events) types.set(e.type, (types.get(e.type) ?? 0) + 1);
let match = 0;
for (const k of new Set([...ba.keys(), ...bb.keys()])) {
  const [p, q] = [ba.get(k) ?? 0, bb.get(k) ?? 0];
  match += Math.min(p, q);
  if (p === q) continue;
  diffs++;
  console.log(`✗ イベント A ${p} / B ${q}: ${k.slice(0, 600)}`);
}
console.log(
  `イベント: A ${x!.events.length} 件 / B ${y!.events.length} 件、同じもの ${match} 件 (${[...types].map(([t, n]) => `${t} ${n}`).join("・")})`,
);

// 情報源の状態 (id ごと。since などの時刻は外す)
const st = (g: Got) =>
  new Map(g.status.map((s) => [String(s.id), JSON.stringify(norm(s))]));
const [sa, sb] = [st(x!), st(y!)];
for (const id of new Set([...sa.keys(), ...sb.keys()])) {
  if (sa.get(id) === sb.get(id)) continue;
  diffs++;
  console.log(`✗ 状態 ${id}: A ${sa.get(id)} / B ${sb.get(id)}`);
}
console.log(
  `状態: ${[...sa].map(([id, s]) => `${id}=${JSON.parse(s).state}`).join(" ")}`,
);

// 配信元への要求 (時刻で回数が揺れるので、同じものは 1 つにまとめる)
const uniq = async (proxy: string) => [...new Set(await counts(proxy))].sort();
const [ca, cb] = [await uniq(proxyA), await uniq(proxyB)];
const onlyA = ca.filter((c) => !cb.includes(c));
const onlyB = cb.filter((c) => !ca.includes(c));
for (const [who, list] of [
  ["A", onlyA],
  ["B", onlyB],
] as const)
  for (const c of list) {
    diffs++;
    console.log(`✗ 要求 ${who} だけ: ${c}`);
  }
console.log(`配信元への要求: A ${ca.length} 種 / B ${cb.length} 種`);
console.log(`受信: 違い ${diffs} 件`);
process.exit(diffs === 0 ? 0 : 1);
