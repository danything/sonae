/**
 * **sonae の画面 1 枚** (作りの説明は docs/design.md の 2 章)。外枠 (`.shell`) に `data-mount="page"` を付ける。
 * 画面はサーバー (Razor) が描いたものをそのまま使う (作り直さない)。TS がするのは次だけ:
 *
 * - `/api/page?…&view=1` の値 (選び直し・SSE の合図・絞り込みを替えたとき・期限が来たときに読む) を `bind` で入れ、
 *   詳しい内容の箱 (`data-html="detail"`) は HTML が替わったときだけ差し替える
 * - ブラウザだけで決まる値 (SSE がつながっているか・タブ・住んでいる地域の避難情報・読み上げの声の出典) を足す
 * - 押したときの動き (`data-action`) は外枠で 1 か所に受ける
 * - 地図・検索の欄・カレンダー・巻いた位置・自動で開く・キー
 */
import { troubleLabel } from "#lib/connection.ts";
import { TYPHOON_PROBABILITY_REFRESH_MS } from "#lib/typhoon-prob.ts";
import type { Kind } from "#lib/view.ts";

import type { App } from "../app.ts";
import { bind, type Values } from "../bind.ts";
import type { PageView } from "../boot.ts";
import { openDialog } from "../dialogs/state.ts";
import { h } from "../h.ts";
import { mountKmoniSlot } from "../kmoni/mini.ts";
import { map as quakeMap, type MapProps } from "../map/quake-map.ts";
import { mount as mountMenu, mountMenus } from "../menu.ts";
import { calendar } from "../parts/calendar.ts";
import { searchField } from "../parts/search-field.ts";
import { isPublic } from "../public.ts";
import { effect, onCleanup, root, signal, untrack } from "../signal.ts";
import { answerAway, awayNote, awayOffer, watchAway } from "../state/away.ts";
import { keepRegistered } from "../state/push-client.ts";
import { sync } from "../state/sync.ts";
import { mountAhead } from "./ahead.ts";
import { mountAutoOpen } from "./auto-open.ts";
import { nameOutlooks, only, query } from "./client.ts";
import { getters } from "./dom.ts";
import { mountBands } from "./header.ts";
import { mountKeys } from "./keys.ts";
import { createListen, type Listen, mountListen } from "./listen.ts";
import { peekOf } from "./peek.ts";
import { mountScroll } from "./scroll.ts";
import { createPage, type Page } from "./state.ts";

const slot = (shell: HTMLElement, name: string) =>
  shell.querySelector<HTMLElement>(`[data-slot="${name}"]`);

/** 地図 (map の組) に渡すもの */
function mapProps(p: Page, corner: HTMLElement | undefined): MapProps {
  const { live, snap } = p;
  const selWeather = p.selWeather.value;
  return {
    quake: p.mapQuake.value,
    longPeriod: p.mapLongPeriod.value ?? null,
    quakes: snap.value.quakes,
    tsunamis: p.mapTsunamis.value,
    eews: p.mapEews.value,
    volcanoes: snap.value.volcanoLevels,
    volcano: p.selVolcano.value,
    foreign: snap.value.foreignQuakes,
    foreignQuake: p.selForeign.value,
    rtsStations: live.rtsStations,
    rts: live.rts,
    seisStations: live.seisStations,
    seis: live.seis,
    warnings: snap.value.warnings,
    typhoons: p.mapTyphoons.value,
    typhoon: selWeather?.kind === "typhoon" ? selWeather : null,
    office: p.selOffice.value?.office.code ?? null,
    officeHref: (code) => p.hrefOf("weather", `office-${code}`),
    onoffice: () => {
      p.tab.value = "list";
    },
    onpick: (kind, id) => {
      // 震源の丸を押した。一覧の行を押したのと同じリンクへ移り、スマホの形は一覧のタブで詳しい内容を出す
      p.tab.value = "list";
      void p.router.goto(p.hrefOf(kind, id), { reset: false });
    },
    aboutHref: p.aboutHref.value,
    found: p.found.value,
    selected: p.target.value.selected !== null,
    relay: snap.value.relay,
    onstations: (r) => {
      p.stationMiss.value = r;
    },
    corner,
  };
}

/** 読み上げの声の出典 (VOICEVOX の規約で要る)。声は剣崎雌雄だけ */
const VOICE_CREDIT =
  "読み上げの声: VOICEVOX:剣崎雌雄 (VOICEVOX CORE・VOICEVOX ONNX Runtime・Open JTalk)";

/**
 * ブラウザだけで決まる値 (サーバーの view に足す)。SSE がつながっているか (受信の注意の印・受信の状態の 1 行目)、
 * スマホの形のタブと dock の形、住んでいる地域の避難情報、読み上げの声の出典
 */
function browserValues(p: Page, v: PageView): Values {
  const connected = p.live.connected;
  const tab = p.tab.value;
  const portal = p.evacPortal.value;
  const sel = v.dockSelected as
    { text: string; class: string; eew?: true } | undefined;
  const quake = v.dockQuake as
    | {
        href: string;
        text: string;
        int?: string;
        intTitle?: string;
        intStyle?: string;
        intNone?: true;
      }
    | undefined;
  const pin = v.dockPin;
  // 端末どうしで設定をそろえるときに、どちらを使うか選んでもらう (`state/sync.ts`)
  const ask = sync.state === "ask";
  // 登録した地域のどれとも違う市町村にいるときに、今日だけ足すかを聞く (`state/away.ts`)
  const moved = sync.note;
  const offer = moved ? null : awayOffer.value;
  // 結果の文 (購読をログインした人に移した・お出かけ先を足した)。お出かけ先と同じ所に出す
  const note = moved || awayNote.value;
  // dock の形: 一覧のタブはチップ。地図のタブは選んだもの・地震・命に関わるいま出ているもの・設定を選んでもらう 1 行・お出かけ先を足すか聞く 1 行・選び方の案内の順
  const dock =
    tab === "list"
      ? "chips"
      : sel
        ? "selected"
        : quake
          ? "quake"
          : pin
            ? "pin"
            : ask
              ? "ask"
              : offer || note
                ? "away"
                : "hint";
  return {
    trouble: v.trouble === true || !connected,
    troubleText: ` ${troubleLabel(connected)}`,
    troubleShort: troubleLabel(connected, true),
    troubleLabel: troubleLabel(connected),
    sseText: connected ? "受信中" : "再接続しています",
    sseClass: `side-sub${connected ? "" : " bad"}`,
    voiceCredit: p.alerter.voicevox ? VOICE_CREDIT : undefined,
    outlooks: nameOutlooks(v.outlooks),
    evac: portal !== null,
    evacHref: portal?.href,
    evacText: portal ? `避難情報 (${portal.name}) ` : undefined,
    tabMapCurrent: tab === "map" ? "page" : undefined,
    tabListCurrent: tab === "list" ? "page" : undefined,
    dockChips: dock === "chips",
    dockSelected: dock === "selected",
    dockSelectedText: sel?.text,
    dockSelectedClass: sel?.class,
    dockSelectedEew: sel?.eew === true,
    dockQuake: dock === "quake",
    dockQuakeHref: quake?.href,
    dockQuakeText: quake?.text,
    dockQuakeInt: quake?.int,
    dockQuakeIntTitle: quake?.intTitle,
    dockQuakeIntStyle: quake?.intStyle,
    dockQuakeIntNone: quake?.intNone === true,
    dockPin: dock === "pin",
    dockPinClass: pin
      ? `dock-quake dock-selected ${pin.red ? "eew-warning" : "eew-forecast"}`
      : undefined,
    dockPinHref: pin?.href,
    dockPinLabel: pin?.label,
    dockHint: dock === "hint",
    dockAsk: dock === "ask",
    settingsAsk: ask,
    dockAway: dock === "away",
    awayAsk: offer !== null || note !== "",
    awayOffer: offer !== null,
    awayText: offer ? `今日は${offer.name}の情報も受け取りますか？` : note,
    awayShort: offer ? `今日は${offer.name}の情報も受け取る` : note,
  };
}

/**
 * 詳しい内容の箱の中身を、HTML が替わったときだけ差し替える (同じなら触らない。フォーカスと巻いた位置が残る)。
 * TS が足した「読み上げを聞く」は、比べるときは写しを入れ、差し替えたら入れ直す (続報が来ても、押している所を失わない)
 */
function setDetail(box: HTMLElement, html: string, listen: Listen): boolean {
  const t = document.createElement("template");
  // サーバー (Razor の Slices/Detail) が描いた HTML。利用者の字は Razor が逃がしている
  t.innerHTML = html;
  const next = box.cloneNode(false) as HTMLElement;
  next.append(t.content);
  const { button, place } = listen;
  const placed = box.contains(button);
  if (placed) place(next, button.cloneNode(true));
  if (next.isEqualNode(box)) return false;
  const focused = document.activeElement === button;
  // 上の 1 行 (「一覧」など) が同じなら残す。先に出した内容が替わる瞬間でも、押しかけた所とフォーカスを失わない
  const bar = box.firstElementChild;
  const same = next.firstElementChild;
  if (bar && same?.isEqualNode(bar)) {
    while (bar.nextSibling) bar.nextSibling.remove();
    while (same.nextSibling) box.append(same.nextSibling);
    return true;
  }
  if (placed) next.querySelector('[data-testid="listen"]')?.replaceWith(button);
  box.replaceChildren(...next.childNodes);
  if (focused) button.focus({ preventScroll: true });
  return true;
}

/** 日ごとの行の数 (カレンダーの印)。view の timeline の、日の箱 (key "day:<日>") の行の数 */
function marksOf(v: PageView): Map<string, number> {
  const marks = new Map<string, number>();
  for (const t of v.timeline)
    if (Array.isArray(t.rows))
      marks.set(String(t.key).slice("day:".length), t.rows.length);
  return marks;
}

export function mount(shell: HTMLElement, app: App): () => void {
  return root((dispose) => {
    const p = createPage(app);
    mountBands(shell, p);

    // ---- 値を入れる ----
    const detailBox = shell.querySelector<HTMLElement>('[data-html="detail"]');
    const listen = createListen(p);
    const marks = signal(new Map<string, number>());
    /** 地図に置けなかった観測点の 1 行 (下で足す。HTML を比べる前に外す) */
    let unplaced: HTMLParagraphElement | undefined;
    // 移りが終わった回数 (読めなかった・やめたときも数える)。終わったら入れ直し、押した行に先に付けた選んだ印を値に戻す
    const settled = signal(0);
    /** 先出しの HTML (出していなければ空) */
    const early = signal("");
    let busy = false;
    effect(() => {
      const to = p.router.pending.value;
      untrack(() => {
        if (busy && !to) settled.value++;
        busy = to !== null;
        early.value = to ? peekOf(shell, p, to) : "";
      });
    });
    effect(() => {
      const d = app.data.value;
      const v = d.view;
      // 届いた内容があれば、先に出したものより優先する
      const peek = d.detail ? "" : early.value;
      shell.toggleAttribute("data-peek", peek !== "");
      if (!v) {
        // 開いてすぐ (値を読む前) は、一覧で開いたときだけ詳しい内容の箱が空いている
        if (detailBox && shell.querySelector('[data-list="timeline"]'))
          setDetail(detailBox, peek, listen);
        p.peeking.value = peek !== "";
        return;
      }
      void settled.value;
      const values = { ...v, ...browserValues(p, v) };
      if (peek) values.paneLabel = "詳しい内容";
      untrack(() => {
        bind(shell, values);
        unplaced?.remove();
        if (detailBox) setDetail(detailBox, d.detail || peek, listen);
        p.peeking.value = peek !== "";
        // bind が型から写したメニュー (受信の注意の印) と、詳しい内容の中のメニューを動かす
        mountMenus(shell);
        marks.value = marksOf(v);
      });
    });

    // 地図に置けなかった観測点 (地図が決める。地震の詳しい内容の観測点の節の終わりに 1 行)
    effect(() => {
      void app.data.value;
      const miss = p.stationMiss.value;
      untrack(() => {
        const at = detailBox?.querySelector<HTMLElement>("[data-unplaced]");
        const show =
          at && miss && miss.id === at.dataset.unplaced && miss.missing.length;
        if (!show) {
          unplaced?.remove();
          return;
        }
        unplaced ??= h("p", { class: "small muted" });
        unplaced.textContent = `地図に出していない観測点 (${miss.missing.length} 点。位置の表にありません): ${miss.missing.join("、")}`;
        if (unplaced.parentElement !== at) at.append(unplaced);
      });
    });

    if (detailBox)
      mountListen(detailBox, p, listen, () => [
        app.data.value,
        p.peeking.value,
      ]);

    // ---- 読み直す合図 ----
    // 絞り込み (出す種類・検索の言葉) と住んでいる地域を替えた (最初の 1 回は、開いたときの値を読む)
    effect(() => {
      void only.value;
      void query.value.trim();
      void p.alerter.conditions;
      app.refresh();
    });
    if (isPublic()) keepRegistered();
    watchAway();
    // SSE で新しいものが来た (イベント・情報源の状況・中継の様子)
    let seen = untrack(() => p.live.changes);
    effect(() => {
      const n = p.live.changes;
      if (n === seen) return;
      seen = n;
      app.refresh(true);
    });
    // いちばん近い有効期限が来た (いま出ている緊急地震速報・津波・気象の報。live.now は 10 秒ごとに進む)
    effect(() => {
      const at = app.data.value.view?.expires;
      if (typeof at === "number" && p.live.now >= at)
        untrack(() => app.refresh(true));
    });

    // 台風の確率は SSE で知らせないので、その節を開いている間は読み直す
    const probTimer = setInterval(() => {
      if (detailBox?.querySelector('[data-testid="typhoon-probability"]'))
        app.refresh();
    }, TYPHOON_PROBABILITY_REFRESH_MS);
    onCleanup(() => clearInterval(probTimer));

    // ---- 押したとき (data-action と、data-dialog-open は dialogs の組) ----
    const onclick = (event: MouseEvent) => {
      // 一覧の行は、押したらすぐ選んだ印を付ける (詳しい内容を読む間も、押したものが分かるように。読んだら値で付け直す)
      const row = (event.target as Element | null)?.closest<HTMLElement>(
        'a[data-testid="row"]',
      );
      if (
        row &&
        shell.contains(row) &&
        event.button === 0 &&
        !(event.metaKey || event.ctrlKey || event.shiftKey || event.altKey)
      ) {
        for (const r of shell.querySelectorAll(
          'a[data-testid="row"][aria-current]',
        ))
          if (r !== row) r.removeAttribute("aria-current");
        row.setAttribute("aria-current", "true");
      }
      const el = (event.target as Element | null)?.closest<HTMLElement>(
        "[data-action]",
      );
      if (!el || !shell.contains(el)) return;
      const action = el.dataset.action ?? "";
      if (action === "tab:list" || action === "tab:map")
        p.tab.value = action === "tab:list" ? "list" : "map";
      else if (action === "map") p.tab.value = "map";
      else if (action === "kmoni") openDialog("kmoni");
      else if (action === "away-add" || action === "away-no")
        void answerAway(action === "away-add");
      else if (action === "chip") {
        const key = el.dataset.key ?? "all";
        p.pickKind(key === "all" ? null : (key as Kind));
      }
    };
    shell.addEventListener("click", onclick);
    onCleanup(() => shell.removeEventListener("click", onclick));

    // ---- 検索の欄 (広い形のヘッダーとスマホの形の一覧の上) ----
    for (const wrap of shell.querySelectorAll<HTMLElement>(".search-wrap"))
      searchField(wrap, {
        value: query,
        onplace: (place) => p.pickPlace(place),
      });

    // ---- カレンダー (日付で移る。中身は TS が描く) ----
    const calBox = shell.querySelector<HTMLElement>("#menu-cal");
    if (calBox) {
      const calOpen = signal(false);
      const pickDay = async (day: string) => {
        p.picked.value = day;
        calOpen.value = false;
        if (p.v.peek().selected || p.peeking.peek()) await p.goBack();
        await Promise.resolve();
        document
          .getElementById(`day-${day}`)
          ?.scrollIntoView({ block: "start" });
      };
      calBox.replaceChildren(
        calendar(
          getters({
            marks: () => marks.value,
            today: () => p.today.value,
            pinned: () => p.pinned.value,
            onpick: () => (day: string) => void pickDay(day),
          }),
        ),
      );
      onCleanup(mountMenu(calBox, { open: calOpen, align: "end", nav: true }));
    }

    // ---- スマホの形の「その他」(リンクを並べるだけのナビ) ----
    const more = shell.querySelector<HTMLElement>("#menu-more");
    if (more)
      onCleanup(mountMenu(more, { side: "top", align: "end", nav: true }));

    // ---- 一覧の箱 (スマホの形の地図のタブでは触れない) ----
    const box = shell.querySelector<HTMLElement>("#list");
    if (box)
      effect(() => {
        box.inert = p.phone.value && p.tab.value === "map";
      });

    // ---- 地図と、その左下の小さな強震モニタ (dialogs の組の kmoni/mini.ts) ----
    const pane = slot(shell, "map");
    if (pane) {
      const mini = mountKmoniSlot(pane, {
        eew: () => p.kmoniMiniForced.value,
        phone: () => p.phone.value,
        mapTab: () => p.tab.value === "map",
      });
      onCleanup(mini.dispose);
      const map = untrack(() =>
        quakeMap(pane, mapProps(p, mini.slot.value ?? undefined)),
      );
      // 地図の canvas は小さな枠より前に置く
      const first = mini.slot.peek();
      if (first) pane.append(first);
      effect(() => map.update(mapProps(p, mini.slot.value ?? undefined)));
      onCleanup(() => map.dispose());
    }

    const view = () =>
      effect(() => {
        shell.dataset.view = p.tab.value;
      });
    if (box) mountScroll(shell, box, p, view);
    else view();

    mountAhead(shell, app.ahead);
    mountAutoOpen(p);
    mountKeys(p);
    return dispose;
  });
}
