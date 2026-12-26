/**
 * 画面の中の移動。サーバーが描くのは `/` の 1 枚だけで、選び直しは URL の query を替えて
 * データ (`/api/page`) を読み直す。ブラウザの Navigation API (`navigation` の navigate) で横取りする。
 *
 * - 同じページ (同じ path) への移動を横取りして `load` を待つ。横取りできないもの (`canIntercept` が偽)・ハッシュだけの移動・
 *   ダウンロード・フォームの送信・`data-reload` の付いたリンク (とその中) から始まった移動は横取りしない
 * - `goto(href, { reset, replace })`: `reset` (既定 true) なら巻いた位置を先頭 (かハッシュの要素) へ、フォーカスを body へ戻す。
 *   false なら位置もフォーカスもそのまま。リンクは `data-reset="false"` の中なら false
 * - 戻る・進む: `snapshot` で控えた値 (履歴の項目の state。巻いた位置) を、読み終えてから返す
 * - 読むのを待つ間、ブラウザの移動は終わらせておく (続けていると、タブに読み込み中の印が出て、読み込み直したように見える)。
 *   reset のときだけは、読んだ後にブラウザが巻くので終わりまで待たせる
 * - 移るたびに、読み上げの知らせ (`aria-live` の見えない要素) にページの題を入れる
 * - Navigation API の無いブラウザでは横取りしない (普通の読み込み。サーバーが全部描くので動く)
 */
import { batch, type ReadSignal, signal } from "./signal.ts";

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
  /** 移っている途中の行き先 (データを読んでいる間。読み終えたら・やめたら null)。地図は押した時に寄せ始める */
  readonly pending: ReadSignal<URL | null>;
  goto(href: string, options?: NavOptions): Promise<void>;
  /** 移る直前 (データを読み終えて、画面の URL を替える前) */
  onNavigate(fn: (nav: Navigation) => void): () => void;
  /** 移った後 (画面の URL を替えた後) */
  afterNavigate(fn: (nav: Navigation) => void): () => void;
  /** 履歴ごとに控えて、戻る・進むで返す値 (1 つだけ。後から渡したものに替わる) */
  snapshot<T>(s: Snapshot<T>): void;
  stop(): void;
}

/** goto が navigate の info に入れるもの */
interface Info {
  sonae: true;
  reset: boolean;
  /** 読み終えて画面を替えるまで (goto が待つ) */
  done?: Promise<void>;
}

/** 履歴の項目の state に控えるもの */
interface State {
  snap?: unknown;
}

const isInfo = (x: unknown): x is Info =>
  typeof x === "object" && x !== null && (x as Info).sonae === true;

/** 履歴の項目に控えた snapshot の値 (無ければ undefined) */
const snapOf = (e: NavigationHistoryEntry | null | undefined): unknown =>
  (e?.getState() as State | undefined)?.snap;

/**
 * `load` は移る前に呼ぶ (データを読む)。投げたら画面は替えない (呼んだ側の goto も投げる)。
 * 途中で次の移動が始まったら、前のほうは画面を替えずに終わる。`nav` は試験で差し替える
 */
export function createRouter(
  load: (to: URL) => Promise<void> = async () => {},
  nav: globalThis.Navigation | undefined = globalThis.navigation,
): Router {
  const url = signal(new URL(location.href));
  const pending = signal<URL | null>(null);
  const befores = new Set<(n: Navigation) => void>();
  const afters = new Set<(n: Navigation) => void>();
  let snap: Snapshot<unknown> | undefined;
  let seq = 0;

  // 始めから空で置いておく (移ったときに題を入れる)
  const announcer = document.createElement("div");
  announcer.id = "route-announcer";
  announcer.setAttribute("aria-live", "assertive");
  announcer.setAttribute("aria-atomic", "true");
  announcer.setAttribute(
    "style",
    "position: absolute; left: 0; top: 0; clip: rect(0 0 0 0); clip-path: inset(50%); overflow: hidden; white-space: nowrap; width: 1px; height: 1px",
  );
  document.body.append(announcer);

  /** いまの履歴の項目に snapshot を控える */
  const save = () => {
    if (!nav || !snap) return;
    try {
      nav.updateCurrentEntry({ state: { snap: snap.capture() } as State });
    } catch {
      // 控えられなければ、戻ったときに返さない
    }
  };

  const onnavigate = (event: NavigateEvent) => {
    // ハッシュだけの移動はブラウザに任せるが、離れる項目の値は控える (後で 2 つ以上戻ったときに返す)
    if (event.hashChange) return save();
    if (
      !event.canIntercept ||
      event.downloadRequest !== null ||
      event.formData
    )
      return;
    const to = new URL(event.destination.url);
    if (to.origin !== location.origin || to.pathname !== location.pathname)
      return;
    if (event.sourceElement?.closest("[data-reload]")) return;
    const info = isInfo(event.info) ? event.info : undefined;
    const type: Navigation["type"] =
      event.navigationType === "traverse" ? "popstate" : info ? "goto" : "link";
    // reload は読み込み直す (横取りしない)
    if (event.navigationType === "reload") return;
    const reset =
      type === "popstate"
        ? false
        : (info?.reset ??
          event.sourceElement?.closest('[data-reset="false"]') == null);
    save();
    const mine = ++seq;
    const from = url.peek();
    const move = async () => {
      pending.value = to;
      try {
        await load(to);
      } catch (e) {
        if (mine === seq) pending.value = null;
        throw e;
      }
      if (mine !== seq) return;
      const n = { from, to, type };
      for (const f of befores) f(n);
      // 行き先を URL に移してから途中の印を消す (間で前の URL に戻って見えないように)
      batch(() => {
        url.value = to;
        pending.value = null;
      });
      if (type === "popstate") {
        const s = snapOf(nav?.currentEntry);
        if (s !== undefined) snap?.restore(s);
      }
      announcer.textContent = document.title;
      for (const f of afters) f(n);
    };
    event.intercept({
      scroll: reset ? "after-transition" : "manual",
      focusReset: reset ? "after-transition" : "manual",
      handler: async () => {
        const done = move();
        if (info) info.done = done;
        if (reset) await done;
        // 読めなければ画面は前のまま (goto で移ったなら、呼んだ側に投げる)
        else done.catch(() => {});
      },
    });
  };
  const onhide = () => save();
  nav?.addEventListener("navigate", onnavigate);
  addEventListener("pagehide", onhide);

  return {
    url,
    pending,
    goto(href, options = {}) {
      const to = new URL(href, location.href);
      const n = nav;
      if (!n) {
        if (options.replace) location.replace(to.href);
        else location.assign(to.href);
        return Promise.resolve();
      }
      const info: Info = { sonae: true, reset: options.reset !== false };
      const { finished } = n.navigate(to.href, {
        history: options.replace ? "replace" : "push",
        info,
      });
      return (finished ?? Promise.resolve()).then(() => info.done);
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
      // 読み込み直したときも、その項目で控えた値を返す
      const s0 = snapOf(nav?.currentEntry);
      if (s0 !== undefined) s.restore(s0 as never);
    },
    stop() {
      nav?.removeEventListener("navigate", onnavigate);
      removeEventListener("pagehide", onhide);
      announcer.remove();
    },
  };
}
