// compare.ts・keys.ts・receive.ts が共通で使う、要求の送り方と応答の比べ方

export interface Req {
  name: string;
  path: string;
  method?: string;
  headers?: Record<string, string>;
  /** 本文 (文字) */
  body?: string;
}

export interface Got {
  status: number;
  headers: [string, string][];
  /** 本文のバイト (base64) */
  body: string;
}

/** 比べないヘッダー (毎回変わる・接続の持ち方) */
const SKIP = new Set(["date", "connection", "keep-alive", "transfer-encoding"]);

/** 残りの秒数 (max-age・retry-after) は A と B に送る時刻がずれるので、10 秒までの差は同じとみなす */
export function closeEnough(x?: string, y?: string) {
  const mx = x?.match(/^(.*?)(\d+)$/);
  const my = y?.match(/^(.*?)(\d+)$/);
  return (
    !!mx &&
    !!my &&
    mx[1] === my[1] &&
    Math.abs(Number(mx[2]) - Number(my[2])) <= 10
  );
}

export async function send(base: string, r: Req): Promise<Got> {
  const headers = new Headers(r.headers);
  // 自分のオリジン (Host はコンテナの名前、PROTOCOL_HEADER が無いので https)
  if (headers.get("origin") === "https://SELF")
    headers.set("origin", `https://${new URL(base).host}`);
  const res = await fetch(base + r.path, {
    method: r.method ?? "GET",
    headers,
    body: r.body,
    redirect: "manual",
    decompress: false,
  } as RequestInit);
  const buf = new Uint8Array(await res.arrayBuffer());
  const hs = [...res.headers.entries()]
    .filter(([k]) => !SKIP.has(k) && k !== "set-cookie")
    .map(([k, v]): [string, string] => [
      k,
      k === "x-relay-fetched-at"
        ? Number.isFinite(Date.parse(v))
          ? "<時刻>"
          : v
        : v,
    ]);
  // Set-Cookie は並びのまま 1 つにまとめる (Map にすると最後の 1 つしか残らない)
  const cookies = res.headers.getSetCookie();
  if (cookies.length > 0) hs.push(["set-cookie", cookies.join("\n")]);
  hs.sort(([x], [y]) => (x < y ? -1 : x > y ? 1 : 0));
  const json = res.headers.get("content-type")?.includes("json");
  return {
    status: res.status,
    headers: hs,
    body: json
      ? Buffer.from(nowless(Buffer.from(buf).toString("utf8"))).toString(
          "base64",
        )
      : Buffer.from(buf).toString("base64"),
  };
}

/** JSON の本文の、今の前後 1 日のエポックのミリ秒 (createdAt など) を <now> にする (バイトの並びはそのまま比べる) */
const nowless = (text: string) =>
  text.replace(/(?<![0-9.])1[0-9]{12}(?![0-9.])/g, (m) =>
    Math.abs(Number(m) - Date.now()) < 86_400_000 ? "<now>" : m,
  );

/** 違いを 1 行ずつ。同じなら空 */
export function diffOf(x: Got, y: Got): string[] {
  const out: string[] = [];
  if (x.status !== y.status) out.push(`  状態: A ${x.status} / B ${y.status}`);
  const hx = new Map(x.headers);
  const hy = new Map(y.headers);
  for (const k of new Set([...hx.keys(), ...hy.keys()]))
    if (hx.get(k) !== hy.get(k) && !closeEnough(hx.get(k), hy.get(k)))
      out.push(
        `  ${k}: A ${JSON.stringify(hx.get(k))} / B ${JSON.stringify(hy.get(k))}`,
      );
  if (x.body !== y.body) {
    const show = (s: string) =>
      Buffer.from(s, "base64").toString("utf8").slice(0, 300);
    out.push(
      `  本文: A ${JSON.stringify(show(x.body))} / B ${JSON.stringify(show(y.body))}`,
    );
  }
  return out;
}

export async function waitReady(base: string) {
  for (let i = 0; i < 120; i++) {
    try {
      if ((await fetch(`${base}/health`)).ok) return;
    } catch {
      // 起きるまで待つ
    }
    await Bun.sleep(500);
  }
  throw new Error(`${base} が起きません`);
}

/** 配信元のまねが受けられるようになるまで待つ (起きる前に送ると、両方とも取れずに比べる意味が無くなる) */
export async function waitProxy(proxy: string) {
  for (let i = 0; i < 120; i++) {
    try {
      if ((await fetch("http://counts.test/", { proxy } as RequestInit)).ok)
        return;
    } catch {
      // 起きるまで待つ
    }
    await Bun.sleep(500);
  }
  throw new Error(`${proxy} が起きません`);
}

/** 配信元のまねが受けた要求 (1 つずつ JSON の文字) */
export const counts = async (proxy: string) =>
  (
    (await (
      await fetch("http://counts.test/", { proxy } as RequestInit)
    ).json()) as Record<string, unknown>[]
  ).map((c) => JSON.stringify(c));

/** 試しの購読の鍵 (まねが復号に使う鍵の公開側) */
export const subscriptionKeys = async (proxy: string) =>
  (await (
    await fetch("http://counts.test/subscription", { proxy } as RequestInit)
  ).json()) as { p256dh: string; auth: string };

/** Web Push の試しの購読。path に gone・fail を入れると、配信サービスのまねが 410・500 を返す */
export const subscription = (
  keys: { p256dh: string; auth: string },
  path: string,
) => ({
  endpoint: `https://fcm.googleapis.com/fcm/send/${path}`,
  expirationTime: null,
  keys,
});
