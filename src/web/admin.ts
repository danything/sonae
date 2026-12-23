/**
 * 公開モードの管理画面 (Slices/Admin.cshtml)。5 秒ごとに同じ画面を読み、data-live の節だけを差し替える。
 * 字も線もサーバーが描く。ここは差し替えと、グラフの値の吹き出しと、止める前の確認だけ
 */
const EVERY_MS = 5000;

/** 節ごとの、前に読んだ HTML (替わっていなければ触らない) */
const last = new Map<string, string>();
const sections = (doc: ParentNode) =>
  doc.querySelectorAll<HTMLElement>("[data-live]");
for (const el of sections(document))
  last.set(el.dataset.live ?? "", el.innerHTML);

const stale = (text: string) => {
  const el = document.querySelector("[data-stale]");
  if (el) el.textContent = text;
};

async function refresh(): Promise<void> {
  if (document.visibilityState !== "visible") return;
  try {
    const res = await fetch("/admin", {
      headers: { accept: "text/html" },
      redirect: "manual",
    });
    // ログインが切れたら、読み直してログインへ
    if (res.type === "opaqueredirect" || res.status === 401) {
      location.reload();
      return;
    }
    if (!res.ok) throw new Error(String(res.status));
    const next = new DOMParser().parseFromString(await res.text(), "text/html");
    for (const el of sections(next)) {
      const name = el.dataset.live ?? "";
      const now = document.querySelector<HTMLElement>(
        `[data-live="${CSS.escape(name)}"]`,
      );
      if (!now || last.get(name) === el.innerHTML) continue;
      // 押しかけのボタンや、開いた表を取り上げない
      if (now.matches(":active, :focus-within")) continue;
      const opened = [...now.querySelectorAll("details")].map((d) => d.open);
      last.set(name, el.innerHTML);
      now.innerHTML = el.innerHTML;
      for (const [i, d] of now.querySelectorAll("details").entries())
        d.open = opened[i] ?? false;
    }
    stale("");
  } catch {
    stale("。更新できていません");
  }
}
setInterval(() => void refresh(), EVERY_MS);
document.addEventListener("visibilitychange", () => void refresh());

document.addEventListener("submit", (e) => {
  const text = (e.target as HTMLElement).dataset.confirm;
  if (text && !confirm(text)) e.preventDefault();
});

// グラフの値の吹き出し
const time = new Intl.DateTimeFormat("ja-JP", {
  timeZone: "Asia/Tokyo",
  month: "numeric",
  day: "numeric",
  hour: "numeric",
  minute: "2-digit",
});
document.addEventListener("pointermove", (e) => {
  const area = (e.target as Element).closest?.<HTMLElement>(".area");
  for (const el of document.querySelectorAll<HTMLElement>(
    ".hair:not([hidden]), .dot:not([hidden]), .tip:not([hidden])",
  ))
    if (!area?.contains(el)) el.hidden = true;
  const plot = area?.parentElement;
  if (!area || !plot?.dataset.chart) return;
  const [head = "", body = ""] = plot.dataset.chart.split(";");
  const [from = 0, step = 0] = head.split(",").map(Number);
  const values = body.split(",");
  const box = area.getBoundingClientRect();
  const at = Math.min(1, Math.max(0, (e.clientX - box.left) / box.width));
  const i = Math.round(at * (values.length - 1));
  const left = i / (values.length - 1);
  const value = values[i];
  const part = (name: string) => area.querySelector<HTMLElement>(name);
  const [hair, dot, tip] = [part(".hair"), part(".dot"), part(".tip")];
  if (!hair || !dot || !tip) return;
  hair.hidden = tip.hidden = false;
  hair.style.left = dot.style.left = `${left * 100}%`;
  dot.hidden = !value;
  dot.style.top = `${100 - (Number(value) / Number(plot.dataset.top)) * 100}%`;
  tip.textContent = `${time.format(from + i * step)} から  ${value ? `最大 ${value}` : "記録なし"}`;
  // 端では内側に寄せる
  tip.style.left = `${left * 100}%`;
  tip.style.translate = `${-left * 100}% 0`;
});
