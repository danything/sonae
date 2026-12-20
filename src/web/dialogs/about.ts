/**
 * **出典と注意** (`AboutDialog.svelte` を写したもの)。ヘッダー・「その他」のメニュー・地図の隅と一覧の下の短い出典から開く窓。
 * URL の `about=1` で開いたまま共有できる (開くのはリンク。閉じると `about` を外した URL に置き換える)。
 * 地図の色の意味 (「地図の見方」) もここに書く。「受信の状態」は、どの情報源を受けているかをいつも見られる所。
 * 閉じるのは左下の「閉じる」・幕・Esc
 */
import { MAP_LEGEND } from "#lib/map/style.ts";
import type { SourceStatus } from "#lib/model.ts";
import {
  AXIS_EEW_NOTICE,
  AXIS_JMX_NOTICE,
  AXIS_SITE,
  CREDITS,
  EEW_JMA_URL,
  EEW_NOTICE,
  NOTICE,
} from "#lib/notice.ts";
import type { RelayStatus } from "#lib/relay.ts";

import { type Child, h } from "../h.ts";
import { computed, onCleanup, root } from "../signal.ts";
import { modal } from "./modal.ts";
import { statusList } from "./status-list.ts";
import { when } from "./when.ts";

export interface AboutProps {
  open: () => boolean;
  onclose: () => void;
  connected: () => boolean;
  statuses: () => SourceStatus[];
  relay: () => RelayStatus[];
  /** 読み上げの声の出典 (`alerter.credits`) */
  voiceCredits: () => string[];
}

/** 外のページへのリンク (新しいタブ) */
const ext = (href: string, text: string, testid?: string): HTMLElement =>
  h(
    "a",
    { href, target: "_blank", rel: "noopener", "data-testid": testid },
    text,
  );

const li = (...c: Child[]) => h("li", null, ...c);

export function mount(el: HTMLElement, p: AboutProps): () => void {
  return root((dispose) => {
    // AXIS は家庭がトークンを設定したときだけ受ける。設定している間 (つながっていない間も) だけ、注意文と出典を足す
    const axisOn = computed(() =>
      p.statuses().some((s) => s.id === "axis" && s.state !== "off"),
    );
    const m = modal({
      open: p.open,
      onclose: () => {
        if (p.open()) p.onclose();
      },
      labelledby: "about-title",
      rootClass: "c-about",
      children: () => [
        h("h1", { id: "about-title" }, "出典と注意"),
        h(
          "div",
          { class: "stack body" },
          h("p", null, NOTICE),
          h("p", null, EEW_NOTICE),
          when(
            () => axisOn.value,
            () =>
              h(
                "p",
                { "data-testid": "axis-notice" },
                `${AXIS_EEW_NOTICE} ${AXIS_JMX_NOTICE}`,
              ),
          ),
          // 到達予測時刻を出さないことは、上の EEW_NOTICE が書く
          h(
            "p",
            { class: "small" },
            "緊急地震速報の最大予測震度と地域ごとの予測震度は、気象庁の発表の値のまま出しています。気象庁の説明では、予測震度には ±1 程度の誤差があります (",
            ext(EEW_JMA_URL, "緊急地震速報 (警報) 及び (予報) について"),
            ")。sonae は、地点ごとの震度や到達時刻を自分で予想しません。",
          ),
          h("h2", null, "受信の状態"),
          h(
            "p",
            { class: "small muted" },
            "情報源ごとの受信と、最後に受けた時刻です。名前の下はつなぎ方です。開いている間も替わります",
          ),
          h(
            "div",
            { class: "receive" },
            statusList({
              connected: p.connected,
              statuses: p.statuses,
              relay: p.relay,
            }),
          ),
          h("h2", null, "地図の見方"),
          h(
            "dl",
            { class: "small legend", "data-testid": "map-legend" },
            MAP_LEGEND.map((l) => [
              h("dt", null, l.label),
              h("dd", null, l.note),
            ]),
          ),
          h("h2", null, "もっと詳しく"),
          h(
            "ul",
            { class: "small" },
            li(
              ext(
                "https://www.data.jma.go.jp/eqev/data/gaikyo/",
                "各月の地震活動のまとめ (気象庁)",
                "gaikyo",
              ),
              "。月ごとの地震活動の解説と図。sonae には取り込まず、気象庁のページを開きます",
            ),
            li(
              ext("/privacy", "プライバシーポリシー", "privacy"),
              "。このサーバーが持つものと、YouTube のライブカメラ (YouTube API Services) の扱い",
            ),
          ),
          h("h2", null, "出典"),
          h(
            "ul",
            { class: "small", "data-testid": "credits" },
            CREDITS.map((c) =>
              li(
                h("span", { class: "bold" }, `${c.label}:`),
                " ",
                c.parts.map((part) =>
                  typeof part === "string" ? part : ext(part.href, part.text),
                ),
              ),
            ),
            when(
              () => p.voiceCredits().length > 0,
              () =>
                h(
                  "li",
                  { "data-testid": "voice-credit" },
                  () => `読み上げの声: ${p.voiceCredits().join("・")}`,
                ),
            ),
          ),
          h(
            "ul",
            { class: "small" },
            li(
              ext(
                "https://www.data.jma.go.jp/developer/xml/feed/",
                "気象庁防災情報 XML",
              ),
              " (",
              ext(
                "https://www.jma.go.jp/jma/kishou/info/coment.html",
                "気象庁ホームページの利用規約",
              ),
              ")",
            ),
            li(ext("https://www.p2pquake.net/", "P2P地震情報")),
            li(ext("https://wolfx.jp/", "Wolfx Project")),
            when(
              () => axisOn.value,
              () => li(ext(AXIS_SITE, "AXIS (合同会社プリオリス)")),
            ),
            li(
              ext(
                "https://earthquake.usgs.gov/",
                "USGS Earthquake Hazards Program",
              ),
              " (",
              ext(
                "https://www.usgs.gov/information-policies-and-instructions/copyrights-and-credits",
                "利用条件",
              ),
              ")",
            ),
            li(
              ext("https://www.seismicportal.eu/", "EMSC-CSEM SeismicPortal"),
              " (",
              ext("https://www.seismicportal.eu/terms.html", "利用条件"),
              "、",
              ext(
                "https://creativecommons.org/licenses/by/4.0/deed.ja",
                "CC BY 4.0",
              ),
              ")",
            ),
            li(
              ext("https://www.geonet.org.nz/", "GeoNet"),
              " (",
              ext("https://www.geonet.org.nz/policy", "利用条件"),
              "、",
              ext(
                "https://creativecommons.org/licenses/by/3.0/nz/",
                "CC BY 3.0 NZ",
              ),
              ")",
            ),
            li(
              ext("https://www.cwa.gov.tw/", "中央氣象署 (台湾)"),
              " (",
              ext("https://data.gov.tw/license", "政府資料開放授權條款"),
              ")",
            ),
            li(
              ext("https://www.tsunami.gov/", "tsunami.gov (PTWC)"),
              " (",
              ext("https://www.weather.gov/disclaimer", "利用条件"),
              ")",
            ),
            li(
              ext(
                "https://www.gsi.go.jp/kikakuchousei/kikakuchousei40182.html",
                "国土地理院コンテンツ利用規約",
              ),
            ),
            li(
              ext(
                "https://disaportal.gsi.go.jp/hazardmap/copyright/copyright.html",
                "ハザードマップポータルサイトの利用規約",
              ),
            ),
          ),
        ),
      ],
    });
    el.append(m.dialog);
    m.sync();
    onCleanup(() => m.dialog.remove());
    return dispose;
  });
}
