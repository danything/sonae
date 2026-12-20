/**
 * **一覧を絞る欄と場所の候補** (`SearchField.svelte` を写したもの。説明はそちら)。打つたびに一覧を絞り、欄の下に場所の候補
 * (combobox) を出す。市町村は手元の表から打つたびに、住所・地名は国土地理院の住所検索に (sonae の中継を通して)、
 * Enter か打つのが止まって少し経ってから問い合わせる。`value` は欄の字 (双方向。広い形とスマホの形の 2 つの欄が同じものを持つ)
 */
import type { Cities } from "#lib/home.ts";
import type { OfficeTable } from "#lib/map/style.ts";
import {
  cityBounds,
  gsiSearchUrl,
  localPlaces,
  mergePlaces,
  parseGsi,
  type Place,
  REMOTE_DELAY_MS,
  shouldQuery,
} from "#lib/places.ts";
import { RELAY_HEADER } from "#lib/relay.ts";

import { h } from "../h.ts";
import { icon } from "../icon.ts";
import { list } from "../list.ts";
import {
  computed,
  effect,
  onCleanup,
  type Signal,
  signal,
} from "../signal.ts";

interface Tables {
  cities: Cities;
  bounds: Map<string, [number, number, number, number]>;
}

/** 市町村の表と外枠 (要るとき 1 度だけ読む。欄が 2 つあっても同じもの) */
let tables: Promise<Tables> | undefined;
function loadTables(): Promise<Tables> {
  tables ??= Promise.all([
    fetch("/areas/cities.json").then((r) => r.json() as Promise<Cities>),
    fetch("/areas/offices.json").then((r) => r.json() as Promise<OfficeTable>),
  ]).then(([cities, offices]) => ({ cities, bounds: cityBounds(offices) }));
  tables.catch(() => (tables = undefined));
  return tables;
}

/** 住所検索の答えは、同じ文字ならもう一度は問い合わせない (このタブの間だけ持つ) */
const remoteCache = new Map<string, Place[]>();

/** 住所検索の失敗。`busy` は、国土地理院が混んでいて中継が待っている間 (`x-relay: busy`) */
class SearchFailed extends Error {
  readonly busy: boolean;
  constructor(busy: boolean) {
    super(busy ? "busy" : "failed");
    this.busy = busy;
  }
}

/** 国土地理院の住所検索に、sonae のサーバーの中継を通して問い合わせる。送るのは打った文字だけ */
async function searchGsi(query: string, abort: AbortSignal): Promise<Place[]> {
  const key = query.trim();
  const hit = remoteCache.get(key);
  if (hit) return hit;
  const res = await fetch(gsiSearchUrl(key), {
    signal: abort,
    referrerPolicy: "no-referrer",
  });
  if (!res.ok) throw new SearchFailed(res.headers.get(RELAY_HEADER) === "busy");
  const places = parseGsi(await res.json());
  if (remoteCache.size >= 50) {
    const first = remoteCache.keys().next().value;
    if (first !== undefined) remoteCache.delete(first);
  }
  remoteCache.set(key, places);
  return places;
}

export interface SearchFieldProps {
  value: Signal<string>;
  /** 場所の候補を選んだとき (地図をそこへ寄せる) */
  onplace: (place: Place) => void;
}

const LABEL = "地名で絞り込み・住所で探す";
let uid = 0;

export function searchField(props: SearchFieldProps): HTMLDivElement {
  const value = props.value;
  const listId = `places-s${++uid}`;
  const focused = signal(false);
  /** 候補を閉じたか (Esc・選んだ後。打ち直すと開く) */
  const dismissed = signal(false);
  const active = signal(-1);
  const data = signal<Tables | undefined>(undefined);
  const remote = signal<{ query: string; places: Place[] } | undefined>(
    undefined,
  );
  const remoteState = signal<"idle" | "loading" | "failed" | "busy">("idle");
  let timer: ReturnType<typeof setTimeout> | undefined;
  let controller: AbortController | undefined;

  const local = computed(() => {
    const d = data.value;
    return d ? localPlaces(value.value, d.cities, d.bounds) : [];
  });
  const places = computed(() => {
    const r = remote.value;
    return mergePlaces(
      local.value,
      r && r.query === value.value.trim() ? r.places : [],
    );
  });
  const open = computed(
    () =>
      focused.value &&
      !dismissed.value &&
      value.value.trim() !== "" &&
      (places.value.length > 0 ||
        remoteState.value !== "idle" ||
        shouldQuery(value.value)),
  );

  function ensureData(): void {
    if (data.peek()) return;
    loadTables()
      .then((t) => (data.value = t))
      .catch(() => {
        // 市町村の候補が出ないだけ
      });
  }

  /** 住所検索に問い合わせる (前の問い合わせは取りやめる) */
  function searchNow(): void {
    clearTimeout(timer);
    const q = value.peek().trim();
    if (!shouldQuery(q)) return;
    if (remote.peek()?.query === q) return;
    controller?.abort();
    const c = new AbortController();
    controller = c;
    remoteState.value = "loading";
    searchGsi(q, c.signal)
      .then((ps) => {
        if (c.signal.aborted) return;
        remote.value = { query: q, places: ps };
        remoteState.value = "idle";
      })
      .catch((err: unknown) => {
        if (c.signal.aborted) return;
        remoteState.value =
          err instanceof SearchFailed && err.busy ? "busy" : "failed";
      });
  }

  function choose(p: Place): void {
    dismissed.value = true;
    active.value = -1;
    props.onplace(p);
  }

  const input = h("input", {
    type: "search",
    placeholder: LABEL,
    "aria-label": LABEL,
    autocomplete: "off",
    enterkeyhint: "search",
    "data-search-field": true,
    role: "combobox",
    "aria-autocomplete": "list",
    "aria-expanded": () => String(open.value),
    "aria-controls": listId,
    "aria-activedescendant": () =>
      open.value && active.value >= 0
        ? `${listId}-${active.value}`
        : undefined,
    oninput: () => {
      value.value = input.value;
      dismissed.value = false;
      active.value = -1;
      ensureData();
      clearTimeout(timer);
      controller?.abort();
      remoteState.value = "idle";
      if (shouldQuery(value.peek()))
        timer = setTimeout(searchNow, REMOTE_DELAY_MS);
    },
    onkeydown: ((event: KeyboardEvent) => {
      // 変換を確定する Enter は選ばない (Safari は確定の Enter を isComposing でなく keyCode 229 で送る)
      if (event.isComposing || event.keyCode === 229) return;
      const ps = places.peek();
      switch (event.key) {
        case "ArrowDown":
        case "ArrowUp": {
          if (ps.length === 0) return;
          event.preventDefault();
          dismissed.value = false;
          const n = ps.length;
          const at = active.peek();
          active.value =
            event.key === "ArrowDown"
              ? (at + 1) % n
              : at <= 0
                ? n - 1
                : at - 1;
          return;
        }
        case "Enter": {
          const p = open.peek() ? ps[active.peek()] : undefined;
          event.preventDefault();
          if (p) choose(p);
          else {
            dismissed.value = false;
            searchNow();
          }
          return;
        }
        case "Escape":
          if (open.peek()) {
            // 候補だけを閉じる (欄の字は消さない)
            event.preventDefault();
            dismissed.value = true;
            active.value = -1;
          }
          return;
      }
    }) as EventListener,
    onfocus: () => {
      focused.value = true;
      ensureData();
    },
    onblur: () => {
      focused.value = false;
    },
  });
  // ほかの欄で打った字・空にした字を写す
  effect(() => {
    const v = value.value;
    if (input.value !== v) input.value = v;
  });

  const ul = h("ul", { id: listId, role: "listbox", "aria-label": "場所の候補" });
  list(
    ul,
    () => places.value,
    (p) => p.id,
    (p, i) => {
      const prevent = (event: Event) => event.preventDefault();
      return h(
        "li",
        {
          id: () => `${listId}-${i.value}`,
          role: "option",
          "aria-selected": () => String(i.value === active.value),
          class: "place",
          onpointerdown: prevent,
          onmousedown: prevent,
          onclick: () => choose(p.peek()),
        },
        h("span", { class: "place-label" }, () => p.value.label),
        h("span", { class: "tiny muted" }, () =>
          p.value.kind === "city" ? "市町村" : "住所・地名",
        ),
      );
    },
  );

  const foot = () => {
    const s = remoteState.value;
    if (s === "loading") return "住所を探しています…";
    if (s === "busy")
      return "国土地理院の地名検索APIが混んでいるため、住所を探せませんでした。市町村だけを出しています。少し待ってから探し直してください";
    if (s === "failed")
      return "住所を探せませんでした (地理院地図の地名検索API)。市町村だけを出しています";
    const r = remote.value;
    if (r && r.query === value.value.trim())
      return "住所: 地理院地図の地名検索APIを利用";
    if (shouldQuery(value.value)) return "Enter で住所も探します";
    return "";
  };

  onCleanup(() => {
    clearTimeout(timer);
    controller?.abort();
  });

  return h(
    "div",
    { class: "search-wrap c-search" },
    h(
      "form",
      {
        class: "search-field",
        role: "search",
        onsubmit: (event: Event) => event.preventDefault(),
      },
      icon("search", 1),
      input,
      h("kbd", { class: "key", "aria-hidden": "true" }, "/"),
    ),
    h(
      "div",
      {
        class: "places",
        id: `${listId}-box`,
        hidden: () => !open.value,
        "data-testid": "places",
      },
      h("p", { class: "places-head tiny muted" }, "場所の候補"),
      ul,
      h("p", { class: "places-foot tiny muted", role: "status" }, foot),
    ),
  );
}
