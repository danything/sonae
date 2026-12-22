/**
 * 「通知」の窓の、住んでいる地域のほかの地域 (職場・実家など) と、今日だけのお出かけ先 (docs/design.md の 2.4)
 */
import { byPrefecture } from "#lib/home.ts";
import {
  type Home,
  LABEL_MAX,
  placeName,
  PLACES_MAX,
  registeredPlaces,
  type PushPrefs,
} from "#lib/push.ts";

import { h } from "../h.ts";
import { list } from "../list.ts";
import { isPublic } from "../public.ts";
import { effect, signal } from "../signal.ts";
import type { Alerter } from "../state/alerter.ts";
import { awayEnds, setAway, whereAmI } from "../state/push-client.ts";
import { when } from "../when.ts";

interface PlacesProps {
  alerter: Alerter;
  prefs: () => PushPrefs;
  prefGroups: () => ReturnType<typeof byPrefecture>;
  /** 市町村等のコードから地域を作る */
  make: (code: string) => Home | null;
  save: (places: Home[]) => void;
}

const button = (
  text: string | (() => string),
  onclick: () => void,
  testid: string,
  disabled?: () => boolean,
) =>
  h(
    "button",
    {
      type: "button",
      class: "secondary",
      onclick,
      "data-testid": testid,
      ...(disabled ? { disabled } : {}),
    },
    text,
  );

/** 名前と消すボタンの 1 行 */
const line = (name: () => string, remove: string, onclick: () => void) => [
  h("span", null, name),
  h(
    "button",
    {
      type: "button",
      class: "secondary small",
      onclick,
      "aria-label": () => `${name()}を${remove}`,
    },
    remove,
  ),
];

export function placesSection(p: PlacesProps): Node {
  const places = () => p.prefs().places ?? [];
  const rows = h("ul", { class: "place-list", "data-testid": "home-places" });
  list(
    rows,
    places,
    (x) => x.code,
    (x) =>
      h(
        "li",
        null,
        ...line(
          () => placeName(x.value),
          "外す",
          () => p.save(places().filter((q) => q.code !== x.peek().code)),
        ),
      ),
  );
  const adding = signal(false);
  const frag = document.createDocumentFragment();
  frag.append(
    h("p", { class: "bold place-head" }, "ほかの地域"),
    h(
      "p",
      { class: "small muted" },
      `職場や実家など。住んでいる地域と同じに知らせます。${PLACES_MAX} つまで足せます。`,
    ),
    rows,
    when(
      () => adding.value,
      () => addForm(p, () => (adding.value = false)),
    ),
    when(
      () => !adding.value && places().length < PLACES_MAX,
      () =>
        h(
          "div",
          { class: "cluster" },
          button(
            "地域を足す",
            () => (adding.value = true),
            "place-add",
            () => p.prefGroups().length === 0,
          ),
        ),
    ),
  );
  // お出かけ先は、閉じている間も Web Push で受けるためのもの
  if (!isPublic()) frag.append(awaySection(p));
  return frag;
}

/** 都道府県・市町村と名前を選んで足す所 */
function addForm(p: PlacesProps, done: () => void): Node {
  const pref = signal("");
  const code = signal("");
  const none = () => h("option", { value: "" }, "選ばない");
  const cities = h("select", {
    "data-testid": "place-city",
    disabled: () => pref.value === "",
    onchange: (e: Event) =>
      (code.value = (e.currentTarget as HTMLSelectElement).value),
  });
  effect(() => {
    const group = p
      .prefGroups()
      .find((g) => g.cities[0]?.code.startsWith(pref.value));
    code.value = "";
    cities.replaceChildren(
      none(),
      ...(pref.value && group ? group.cities : []).map((c) =>
        h("option", { value: c.code }, c.name),
      ),
    );
  });
  const name = h("input", {
    type: "text",
    maxlength: LABEL_MAX,
    placeholder: "実家",
    autocomplete: "off",
    "data-testid": "place-name",
  });
  const add = () => {
    const place = p.make(code.peek());
    if (!place) return;
    const label = name.value.trim();
    p.save([...(p.prefs().places ?? []), label ? { ...place, label } : place]);
    done();
  };
  const known = () =>
    registeredPlaces(p.prefs()).some((x) => x.code === code.value);
  return h(
    "div",
    {
      class: "stack",
      "data-testid": "place-form",
      // 足すまでは保存しない (条件の change は窓が受けて保存する)
      onchange: (e: Event) => e.stopPropagation(),
    },
    h(
      "div",
      { class: "home-pick" },
      h(
        "label",
        null,
        "都道府県 ",
        h(
          "select",
          {
            "data-testid": "place-pref",
            onchange: (e: Event) =>
              (pref.value = (e.currentTarget as HTMLSelectElement).value),
          },
          none(),
          ...p
            .prefGroups()
            .map((g) =>
              h(
                "option",
                { value: g.cities[0]?.code.slice(0, 2) ?? "" },
                g.pref,
              ),
            ),
        ),
      ),
      h("label", null, "市町村 ", cities),
    ),
    h("label", null, "名前 (無くてもよい) ", name),
    when(known, () =>
      h("p", { class: "small", role: "status" }, "もう登録してある地域です。"),
    ),
    h(
      "div",
      { class: "cluster" },
      button("足す", add, "place-save", () => !code.value || known()),
      button("やめる", done, "place-cancel"),
    ),
  );
}

/** 現在地を今日だけ足す所 */
function awaySection({ alerter }: PlacesProps): Node {
  const busy = signal(false);
  const message = signal("");
  const change = async (find: () => Promise<Home | null>) => {
    busy.value = true;
    message.value = "";
    try {
      const place = await find();
      message.value =
        place &&
        registeredPlaces(alerter.prefs).some((x) => x.code === place.code)
          ? `${place.name}は、もう登録してある地域です`
          : await setAway(place);
    } catch (err) {
      message.value = err instanceof Error ? err.message : String(err);
    } finally {
      busy.value = false;
    }
  };
  const frag = document.createDocumentFragment();
  frag.append(
    h("p", { class: "bold place-head" }, "お出かけ先"),
    h(
      "p",
      { class: "small muted" },
      "いまいる市町村の情報も、次の朝 5 時までこの端末で受け取ります。サーバーに送るのは市町村だけで、時刻が来たら消えます。",
    ),
    when(
      () => alerter.away,
      () =>
        h(
          "p",
          { class: "place-line", "data-testid": "away" },
          ...line(
            () =>
              alerter.away
                ? `${alerter.away.place.name} (${awayEnds(alerter.away.until)} まで)`
                : "",
            "消す",
            () => void change(() => Promise.resolve(null)),
          ),
        ),
    ),
    h(
      "div",
      { class: "cluster" },
      button(
        () =>
          busy.value
            ? "お待ちください…"
            : alerter.away
              ? "いまの現在地に替える"
              : "現在地を今日だけ追加",
        () => void change(whereAmI),
        "away-add",
        () => busy.value,
      ),
    ),
    when(
      () => message.value,
      () =>
        h(
          "p",
          { class: "small", role: "status", "data-testid": "away-status" },
          () => message.value,
        ),
    ),
  );
  return frag;
}
