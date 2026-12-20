/**
 * 画面の中の移動 (SvelteKit のクライアントの router の代わり)。サーバーが描くのは `/` の 1 枚だけで、選び直しは URL の query を替えて
 * データ (`/api/page`) を読み直す。
 *
 * - 同じオリジンの `<a>` を押したら横取りして `goto` する。`data-reload` の付いたリンク (とその中)・`target`・`download`・
 *   修飾キー・ハッシュだけが替わるリンクは横取りしない
 * - `goto(href, { reset, replace })`: `load` を待ってから URL を替える。`reset` (既定 true) なら巻いた位置を先頭へ、フォーカスを
 *   body へ戻す。false なら位置もフォーカスもそのまま (SvelteKit の `reset: false`)。リンクは `data-reset="false"` の中なら false
 * - 戻る・進む (popstate): その履歴で見ていた位置へ帰す (`snapshot` で控えたものも返す)
 * - 移るたびに、読み上げの知らせ (SvelteKit の announcer と同じ形の要素) にページの題を入れる
 */
import { type ReadSignal, signal } from "./signal.ts";

export interface NavOptions {
  /** 巻いた位置とフォーカスを戻す (既定 true) */
  reset?: boolean;
  /** 履歴を足さずに置き換える */
  replace?: boolean;
}

export interface Navigation {
  from: URL;
  to: URL;
  type: "link" | "goto" | "popstate";
}

export interface Snapshot<T> {
  capture: () => T;
  restore: (value: T) => void;
}

export interface Router {
  /** いまの URL */
  readonly url: ReadSignal<URL>;
  goto(href: string, options?: NavOptions): Promise<void>;
  /** 移る直前 (データを読み終えて、URL を替える前) */
  onNavigate(fn: (nav: Navigation) => void): () => void;
  /** 移った後 (URL を替え、位置を直した後) */
  afterNavigate(fn: (nav: Navigation) => void): () => void;
  /** 履歴ごとに控えて、戻る・進むで返す値 (1 つだけ。後から渡したものに替わる) */
  snapshot<T>(s: Snapshot<T>): void;
  stop(): void;
}

const INDEX = "sonae.index";
const STORE = "sonae.scroll";

interface Saved {
  x: number;
  y: number;
  snap?: unknown;
}

/**
 * `load` は移る前に呼ぶ (データを読む)。投げたら移らない (呼んだ側の goto も投げる)。
 * 途中で次の移動が始まったら、前のほうは URL を替えずに終わる
 */
export function createRouter(
  load: (to: URL) => Promise<void> = async () => {},
): Router {
  const url = signal(new URL(location.href));
  const befores = new Set<(n: Navigation) => void>();
  const afters = new Set<(n: Navigation) => void>();
  let snap: Snapshot<unknown> | undefined;
  let saved = new Map<number, Saved>();
  try {
    saved = new Map(
      JSON.parse(sessionStorage.getItem(STORE) ?? "[]") as [number, Saved][],
    );
  } catch {
    // 読めなければ空から
  }
  const stateIndex = (s: unknown): number | undefined => {
    const v = (s as Record<string, unknown> | null)?.[INDEX];
    return typeof v === "number" ? v : undefined;
  };
  let current = stateIndex(history.state) ?? Date.now();
  history.replaceState(
    { ...(history.state as object | null), [INDEX]: current },
    "",
  );
  history.scrollRestoration = "manual";
  let seq = 0;

  const save = () =>
    saved.set(current, { x: scrollX, y: scrollY, snap: snap?.capture() });

  let announcer: HTMLElement | undefined;
  const announce = () => {
    if (!announcer) {
      announcer = document.createElement("div");
      announcer.id = "svelte-announcer";
      announcer.setAttribute("aria-live", "assertive");
      announcer.setAttribute("aria-atomic", "true");
      announcer.setAttribute(
        "style",
        "position: absolute; left: 0; top: 0; clip: rect(0 0 0 0); clip-path: inset(50%); overflow: hidden; white-space: nowrap; width: 1px; height: 1px",
      );
      document.body.append(announcer);
    }
    announcer.textContent = document.title;
  };

  /** フォーカスを body へ戻す (SvelteKit と同じく、いったん tabindex を付けて外す) */
  const resetFocus = () => {
    const body = document.body;
    const had = body.getAttribute("tabindex");
    body.tabIndex = -1;
    body.focus({ preventScroll: true });
    if (had === null) body.removeAttribute("tabindex");
    getSelection()?.removeAllRanges();
  };

  async function navigate(
    to: URL,
    type: Navigation["type"],
    options: NavOptions,
    index?: number,
  ): Promise<void> {
    const mine = ++seq;
    save();
    await load(to);
    if (mine !== seq) return;
    const nav = { from: url.peek(), to, type };
    for (const f of befores) f(nav);
    if (type === "popstate") {
      current = index ?? current;
    } else if (options.replace) {
      history.replaceState({ [INDEX]: current }, "", to.href);
    } else {
      current += 1;
      saved.delete(current);
      history.pushState({ [INDEX]: current }, "", to.href);
    }
    url.value = to;
    if (type === "popstate") {
      const s = saved.get(current);
      if (s?.snap !== undefined) snap?.restore(s.snap);
      scrollTo({ left: s?.x ?? 0, top: s?.y ?? 0, behavior: "instant" });
    } else if (options.reset !== false) {
      const target = to.hash
        ? document.getElementById(decodeURIComponent(to.hash.slice(1)))
        : null;
      if (target) target.scrollIntoView();
      else scrollTo({ left: 0, top: 0, behavior: "instant" });
      resetFocus();
    }
    announce();
    for (const f of afters) f(nav);
  }

  const onclick = (event: MouseEvent) => {
    if (event.defaultPrevented || event.button !== 0) return;
    if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey)
      return;
    const a = (event
      .composedPath()
      .find((n) => n instanceof HTMLAnchorElement) ??
      null) as HTMLAnchorElement | null;
    if (!a || !a.href) return;
    if ((a.target && a.target !== "_self") || a.hasAttribute("download"))
      return;
    if (a.closest("[data-reload]")) return;
    const to = new URL(a.href, location.href);
    if (to.origin !== location.origin) return;
    const here = url.peek();
    if (
      to.pathname === here.pathname &&
      to.search === here.search &&
      to.hash !== ""
    )
      return;
    event.preventDefault();
    const reset = a.closest('[data-reset="false"]') === null;
    void navigate(to, "link", { reset }).catch(() => {
      location.href = to.href;
    });
  };
  const onpop = (event: PopStateEvent) => {
    const index = stateIndex(event.state);
    if (index === undefined) return;
    void navigate(new URL(location.href), "popstate", {}, index).catch(() =>
      location.reload(),
    );
  };
  const onhide = () => {
    save();
    try {
      sessionStorage.setItem(STORE, JSON.stringify([...saved].slice(-50)));
    } catch {
      // 控えられなければ、読み直したときに先頭から
    }
  };
  document.addEventListener("click", onclick);
  addEventListener("popstate", onpop);
  addEventListener("pagehide", onhide);

  return {
    url,
    goto(href, options = {}) {
      const to = new URL(href, location.href);
      if (to.origin !== location.origin) {
        location.href = to.href;
        return Promise.resolve();
      }
      return navigate(to, "goto", options);
    },
    onNavigate(fn) {
      befores.add(fn);
      return () => befores.delete(fn);
    },
    afterNavigate(fn) {
      afters.add(fn);
      return () => afters.delete(fn);
    },
    snapshot(s) {
      snap = s as Snapshot<unknown>;
      const s0 = saved.get(current)?.snap;
      if (s0 !== undefined) s.restore(s0 as never);
    },
    stop() {
      document.removeEventListener("click", onclick);
      removeEventListener("popstate", onpop);
      removeEventListener("pagehide", onhide);
    },
  };
}
