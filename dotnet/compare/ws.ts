// WebSocket の配信元のまね (P2P・Wolfx・EMSC)。mitmdump (upstream.py) が行き先をここに変える。
// つながったら tests/fixtures の電文を送り、切らずに置いておく (つなぎ直しで埋め直しを繰り返させない)。
//
//   bun ws.ts <fixtures のディレクトリ>
//
// WS_HOLD=1 なら、つながっても何も送らず持っておく (画面の突き合わせの SSE の更新)。POST /send?n=<番号>&at=<ミリ秒>&v=<続報> で、
// 持っている P2P の口に地震を 1 通送る (551 の例の id と時刻を替えたもの。v が 1 以上なら同じ地震の続報)。GET /clients は持っている口の数
const dir = process.argv[2] ?? "/fixtures";
const json = (p: string) => Bun.file(`${dir}/${p}`).json();

// P2P は id と time の無い例に足す (history は upstream.py が同じ形で返す)
export async function p2pMessages() {
  const [q, t, e] = await Promise.all(
    ["551", "552", "556"].map((c) => json(`p2p/spec-${c}.json`)),
  );
  return [
    q,
    { id: "made-552", time: "2019/06/18 22:24:30.000", ...t },
    { id: "made-556", time: "2022/08/07 07:01:00.000", ...e },
  ];
}

/** P2P の時刻の形 (日本時間の "2019/06/18 22:24:30.000") */
const p2pTime = (ms: number) =>
  new Date(ms + 9 * 3_600_000)
    .toISOString()
    .replace("T", " ")
    .replace("Z", "")
    .replaceAll("-", "/");

/**
 * 今の時刻の地震 (551 の例の時刻と強さを替えたもの)。Broker が Web Push と Webhook へ送る本文を比べるため。
 * 時刻は起きたときに 1 回だけ決め、A と B に同じものを送る
 */
const STARTED = Date.now();
export async function freshQuake() {
  const q = await json("p2p/spec-551.json");
  const at = p2pTime(STARTED - 120_000);
  return {
    ...q,
    id: "made-551-now",
    time: p2pTime(STARTED - 60_000),
    issue: { ...q.issue, time: at.slice(0, 19) },
    earthquake: { ...q.earthquake, time: at.slice(0, 19), maxScale: 50 },
    points: q.points.map((p: { scale: number }, i: number) => ({
      ...p,
      scale: i === 0 ? 50 : p.scale,
    })),
  };
}

const wolfx: Record<string, string> = {
  query_jmaeqlist: "wolfx/made-eqlist.json",
  query_jmaspecialeq: "wolfx/made-special-eq.json",
  query_jmatsunami: "wolfx/made-tsunami.json",
};

// 情報源をまたいで同じ地震をまとめるものは、受けた順で結果が変わる (古い報を捨てる・先に来たほうの id を使う)。
// Wolfx と EMSC は、気象庁の XML・USGS・P2P の最初の分を受け終えた後に送って順を決める
const LATER_MS = 20_000;

type Data = { path: string; at: number };

const HOLD = process.env.WS_HOLD === "1";
/** 持っている P2P の口 (WS_HOLD) */
const held = new Set<{ send: (s: string) => unknown }>();

/** 時刻 at (ミリ秒) の地震。n ごとに id と強さを替える。v (1 以上) は同じ地震の続報で、v 分後に出て強さが替わる */
async function heldQuake(n: number, at: number, v = 0) {
  const q = await json("p2p/spec-551.json");
  const t = p2pTime(at).slice(0, 19);
  return {
    ...q,
    id: `made-551-sse-${n}${v ? `-${v}` : ""}`,
    time: p2pTime(at + 30_000 + v * 60_000),
    issue: { ...q.issue, time: p2pTime(at + v * 60_000).slice(0, 19) },
    earthquake: {
      ...q.earthquake,
      time: t,
      maxScale: 40 + ((n + v) % 3) * 5,
    },
  };
}

const later = (at: number) =>
  Bun.sleep(Math.max(0, at + LATER_MS - Date.now()));

if (import.meta.main)
  Bun.serve<Data, undefined>({
    port: 8765,
    async fetch(req, server) {
      const url = new URL(req.url);
      const path = url.pathname;
      if (HOLD && path === "/clients") return new Response(String(held.size));
      if (HOLD && path === "/send" && req.method === "POST") {
        const q = await heldQuake(
          Number(url.searchParams.get("n") ?? 1),
          Number(url.searchParams.get("at") ?? Date.now()),
          Number(url.searchParams.get("v") ?? 0),
        );
        for (const ws of held) ws.send(JSON.stringify(q));
        return new Response(String(held.size));
      }
      if (server.upgrade(req, { data: { path, at: Date.now() } })) return;
      return new Response("websocket only", { status: 400 });
    },
    websocket: {
      async open(ws) {
        if (HOLD) {
          if (ws.data.path === "/v2/ws") held.add(ws);
          return;
        }
        const send = (v: unknown) =>
          ws.send(typeof v === "string" ? v : JSON.stringify(v));
        switch (ws.data.path) {
          case "/v2/ws": {
            // history で受けたもの (551) も、もう一度来る
            const [q, , e] = await p2pMessages();
            send(e);
            send(q);
            // 今の時刻の地震は、receive.ts が購読と Webhook を足し終えた後に送る
            await Bun.sleep(
              Math.max(0, ws.data.at + LATER_MS + 10_000 - Date.now()),
            );
            send(await freshQuake());
            break;
          }
          case "/all_eew":
            await later(ws.data.at);
            for (const f of ["made-warning", "made-forecast", "made-heartbeat"])
              send(await json(`wolfx/${f}.json`));
            break;
          case "/standing_order/websocket":
            await later(ws.data.at);
            for (const line of (
              await Bun.file(`${dir}/emsc/made-messages.jsonl`).text()
            ).split("\n"))
              if (line.trim()) send(line);
            break;
          default:
            ws.close(1008, "unknown path");
        }
      },
      close(ws) {
        held.delete(ws);
      },
      // Wolfx は問い合わせに答える (ping は捨てる)
      async message(ws, m) {
        if (HOLD) return;
        const f = wolfx[String(m)];
        if (ws.data.path !== "/all_eew" || !f) return;
        await later(ws.data.at);
        ws.send(JSON.stringify(await json(f)));
      },
    },
  });
