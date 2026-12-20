/**
 * 選んだものの詳しい内容の置き場 (+page.svelte の `{#if v.selected}` の中)。上に「一覧」「地図で見る」の帯、その下に種類ごとの
 * 詳しい内容 (src/web/detail/)。解除された府県予報区と、無いものの案内はここで描く
 */
import { jstFull } from "#lib/format.ts";

import {
  advisoryDetail,
  detailBar,
  eewDetail,
  foreignDetail,
  outlookDetail,
  quakeDetail,
  tsunamiDetail,
  volcanoDetail,
  warningDetail,
  weatherDetail,
} from "../detail/index.ts";
import { openDialog } from "../dialogs/state.ts";
import { type Child, h } from "../h.ts";
import { when } from "./dom.ts";
import type { Page } from "./state.ts";

/** 選び直しで null になった瞬間も前の値を返す (描き替える前に中の effect が読んでも落ちない) */
function keep<T>(read: () => T | null | undefined): () => T {
  let last: T | undefined;
  return () => {
    const v = read();
    if (v !== null && v !== undefined) last = v;
    return last as T;
  };
}

type Branch =
  | "quake"
  | "tsunami"
  | "eew"
  | "volcano"
  | "foreign"
  | "info"
  | "office"
  | "weather"
  | "outlook"
  | "lifted"
  | "none";

function branchOf(p: Page): Branch {
  return p.selQuake.value
    ? "quake"
    : p.selTsunami.value
      ? "tsunami"
      : p.selEew.value
        ? "eew"
        : p.selVolcano.value
          ? "volcano"
          : p.selForeign.value
            ? "foreign"
            : p.selInfo.value
              ? "info"
              : p.selOffice.value
                ? "office"
                : p.selWeather.value
                  ? "weather"
                  : p.selOutlooks.value.length > 0
                    ? "outlook"
                    : p.selLifted.value
                      ? "lifted"
                      : "none";
}

function body(p: Page, b: Branch): Child {
  const now = () => p.live.now;
  const home = () => p.alerter.prefs.home?.ichiji ?? null;
  switch (b) {
    case "quake": {
      const q = keep(() => p.selQuake.value);
      return quakeDetail(() => {
        const m = p.stationMiss.value;
        return {
          q: q(),
          lp: p.selLongPeriod.value,
          unplaced: m?.id === q().id ? m.missing : undefined,
        };
      });
    }
    case "tsunami": {
      const t = keep(() => p.selTsunami.value);
      return tsunamiDetail(() => ({ t: t(), now: now() }));
    }
    case "eew": {
      const e = keep(() => p.selEew.value);
      return eewDetail(() => ({
        e: e(),
        active: p.selEewLive.value,
        onkmoni: () => openDialog("kmoni"),
      }));
    }
    case "volcano": {
      const v = keep(() => p.selVolcano.value);
      return volcanoDetail(() => ({ v: v() }));
    }
    case "foreign": {
      const q = keep(() => p.selForeign.value);
      return foreignDetail(() => ({ q: q() }));
    }
    case "info": {
      const a = keep(() => p.selInfo.value);
      return advisoryDetail(() => ({ a: a() }));
    }
    case "office": {
      const o = keep(() => p.selOffice.value);
      return warningDetail(() => ({
        o: o(),
        outlooks: p.selOutlooks.value,
        now: now(),
        home: home(),
      }));
    }
    case "weather": {
      const w = keep(() => p.selWeather.value);
      return weatherDetail(() => ({
        w: w(),
        now: now(),
        home: p.alerter.prefs.home ?? null,
      }));
    }
    case "outlook":
      // 警報・注意報の出ていない府県予報区も、早期注意情報があれば出す (住んでいる地域の 1 行から開く)
      return outlookDetail(() => ({
        outlooks: p.selOutlooks.value,
        now: now(),
        home: home(),
        lifted: p.selLifted.value,
      }));
    case "lifted": {
      const l = keep(() => p.selLifted.value);
      return h(
        "div",
        { class: "empty-state", "data-testid": "office-lifted" },
        h(
          "p",
          { class: "bold" },
          () => `${l().office.name}の警報・注意報は解除されました`,
        ),
        h(
          "p",
          { class: "small muted" },
          () =>
            `${jstFull(l().reportedAt)} 発表。いま出ている警報・注意報はありません。一覧から選んでください。`,
        ),
      );
    }
    case "none":
      return h(
        "div",
        { class: "empty-state" },
        h("p", { class: "bold" }, "この情報はありません"),
        h(
          "p",
          { class: "small muted" },
          "保存していないか、取り消されたものです。一覧から選んでください。",
        ),
      );
  }
}

/** 帯と詳しい内容 (並べる節をまとめたもの) */
export function mountDetail(p: Page): Child {
  const frag = document.createDocumentFragment();
  frag.append(
    detailBar(() => ({
      backHref: p.backHref.value,
      onmap: () => {
        p.tab.value = "map";
      },
    })),
  );
  when(
    frag,
    () => branchOf(p),
    (b) => body(p, b),
  );
  return frag;
}
