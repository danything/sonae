/**
 * 通知の条件と、開いているときの OS の通知・音・読み上げと、Web Push の登録と Webhook の送り先
 * (docs/design.md の 2.4・docs/push.md)。ヘッダーのナビ (スマホの形は下のタブ) の「通知」から開くダイアログ 1 つにまとめる。
 * 閉じるのは左下の「閉じる」・幕・Esc。
 * 条件はブラウザごとに 1 つで、音・読み上げのために端末 (localStorage) に、Web Push のためにサーバー (購読) に持つ。
 * ログインしていれば、その人の端末どうしでそろえる (`state/sync.ts`)。
 * サーバーに VAPID の鍵が無いときは、Web Push の節にそう出すだけ (条件と、開いているときの通知・音・読み上げは使える)
 */
import {
  AUDIO_LABEL,
  AUDIO_MODES,
  type AudioMode,
  audioModeOf,
  withAudioMode,
} from "#lib/alert.ts";
import { EDGE_SLEEP_HINT, isDesktopEdge } from "#lib/awake.ts";
import { failureText } from "#lib/failure.ts";
import { byPrefecture, type Cities, homeOf } from "#lib/home.ts";
import { INTENSITIES, type Intensity, intensityLabel } from "#lib/model.ts";
import { homeNote, SCOPE_LABEL, SCOPE_OPTION, scopeText } from "#lib/notify.ts";
import {
  permissionDeniedText,
  type PushBlock,
  pushBlockText,
  QUIET_DENY_MS,
} from "#lib/push-support.ts";
import {
  DEFAULT_PREFS,
  normalizePrefs,
  type PushPrefs,
  pushTestText,
  quakeMinOf,
  type Scope,
  SCOPE_KINDS,
  SCOPES,
  withQuakeMin,
} from "#lib/push.ts";
import { voiceLabel } from "#lib/voices.ts";
import { syncWebhookPrefs } from "#lib/webhook-client.ts";

import { modal } from "../dialogs/modal.ts";
import { when } from "../when.ts";
import { type Child, h } from "../h.ts";
import { list } from "../list.ts";
import { isPublic } from "../public.ts";
import {
  computed,
  effect,
  onCleanup,
  root,
  signal,
  untrack,
} from "../signal.ts";
import type { Alerter } from "../state/alerter.ts";
import {
  editPrefs,
  homeAt,
  loadCities as readCities,
  prefsSettled,
  pushBlock,
  type PushInfo,
  type PushState,
  queuePrefs,
  readPushState,
  sendPrefs,
} from "../state/push-client.ts";
import { sync } from "../state/sync.ts";
import { syncChoice, syncFoot } from "./sync.ts";
import { webhookSection } from "./webhook.ts";

export interface PushProps {
  open: () => boolean;
  onclose: () => void;
  alerter: Alerter;
}

interface Opt {
  value: string;
  label: string;
  disabled?: boolean;
}

/** 選択肢を `opts` に、選んだ値を `value` に合わせ続ける */
function options(
  sel: HTMLSelectElement,
  opts: () => Opt[],
  value: () => string,
): HTMLSelectElement {
  const all = computed(opts);
  effect(() =>
    sel.replaceChildren(
      ...all.value.map((o) =>
        h("option", { value: o.value, disabled: o.disabled === true }, o.label),
      ),
    ),
  );
  effect(() => {
    void all.value;
    const v = value();
    sel.value = v;
    // 選んだものに selected の属性も付ける (サーバーが描いた option と同じ形)
    for (const o of sel.options) o.defaultSelected = o.value === v;
  });
  return sel;
}

const ua = (): string =>
  typeof navigator === "undefined" ? "" : navigator.userAgent;

export function mount(el: HTMLElement, p: PushProps): () => void {
  return root((dispose) => {
    const { alerter } = p;
    const info = signal<PushInfo | undefined>(undefined);
    /** Web Push を使えない訳 (機能が無い・届かない宛先を返した)。使えそうなら null */
    const block = signal<PushBlock | null>(null);
    const endpoint = signal<string | undefined>(undefined);
    const prefs = signal<PushPrefs>({ ...DEFAULT_PREFS });
    /** 住んでいる地域の候補 (市町村等の表) と、地震情報／細分区域の名前 */
    const cities = signal<Cities>({});
    let quakeNames = new Map<string, string>();
    const prefGroups = computed(() => byPrefecture(cities.value));
    /** 選んでいる都道府県 (市町村等のコードの上 2 桁) */
    const pref = signal("");
    const prefCities = computed(
      () =>
        prefGroups.value.find((g) => g.cities[0]?.code.startsWith(pref.value))
          ?.cities ?? [],
    );
    const locating = signal(false);
    const busy = signal(false);
    const message = signal("");
    /** 「ブラウザの通知の状態」に出す、ブラウザが答えている値 (開いたときに読む。サーバーには送らない) */
    const diag = signal<[string, string][]>([]);
    /** 条件を覚えたかどうか (条件のすぐ下に出す。Web Push の登録の結果は下の message) */
    const prefsMessage = signal("");
    /** 開いているときの通知のスイッチの結果 (許可されなかったとき) */
    const notifyMessage = signal("");
    /** 声を保存したかどうか (声の選択のすぐ下に出す) */
    const voiceMessage = signal("");
    const voiceSaving = signal(false);

    const setPrefs = (next: PushPrefs) => (prefs.value = next);
    const patch = (part: Partial<PushPrefs>) =>
      setPrefs({ ...prefs.peek(), ...part });

    async function readDiag(): Promise<void> {
      const rows: [string, string][] = [];
      const q = async (f: () => Promise<string>): Promise<string> => {
        try {
          return await f();
        } catch (err) {
          return `読めない (${err instanceof Error ? err.name : String(err)})`;
        }
      };
      rows.push(["安全な接続 (https)", String(window.isSecureContext)]);
      rows.push([
        "Notification.permission",
        typeof Notification === "undefined" ? "無い" : Notification.permission,
      ]);
      rows.push([
        "permissions.query(notifications)",
        await q(async () =>
          navigator.permissions
            ? (
                await navigator.permissions.query({
                  name: "notifications" as PermissionName,
                })
              ).state
            : "無い",
        ),
      ]);
      // Service Worker が登録されていないと `ready` は終わらないので、待つのは 2 秒まで
      // (待っている間も、ほかの行は出しておく)
      diag.value = [...rows];
      rows.push([
        "pushManager.permissionState",
        await q(async () => {
          if (!("serviceWorker" in navigator && "PushManager" in window))
            return "無い";
          const reg = await Promise.race([
            navigator.serviceWorker.ready,
            new Promise<undefined>((r) => setTimeout(() => r(undefined), 2000)),
          ]);
          return reg
            ? await reg.pushManager.permissionState({ userVisibleOnly: true })
            : "Service Worker が用意できていない (2 秒待った)";
        }),
      ]);
      rows.push([
        "アプリとして開いている",
        String(matchMedia("(display-mode: standalone)").matches),
      ]);
      rows.push(["ブラウザ", navigator.userAgent]);
      diag.value = rows;
    }

    /**
     * 声は選んだらすぐサーバーに保存する (この家の全部の端末で同じになる)。保存している間は、
     * 選択と「試しに鳴らす」を止める (読み上げもなら、前の声で試しの文を読まないように)
     */
    async function setVoice(select: HTMLSelectElement): Promise<void> {
      voiceSaving.value = true;
      voiceMessage.value = "保存しています…";
      const failed = await alerter.saveVoice(Number(select.value));
      voiceSaving.value = false;
      voiceMessage.value =
        failed ?? "保存しました。この家の全部の端末で、この声で読みます";
      // 保存できなかったときは選択を戻す
      if (failed && alerter.voiceId !== undefined)
        select.value = String(alerter.voiceId);
    }

    const others = computed(() => {
      const i = info.value;
      return i?.enabled
        ? i.subscriptions.filter((s) => s.endpoint !== endpoint.value)
        : [];
    });
    const registered = computed(() => {
      const i = info.value;
      return (
        i?.enabled === true &&
        i.subscriptions.some((s) => s.endpoint === endpoint.value)
      );
    });

    /** 窓の条件を、端末に覚えた条件にする */
    const showPrefs = (next: PushPrefs) => {
      setPrefs(normalizePrefs(next));
      pref.value = prefs.peek().home?.code.slice(0, 2) ?? "";
    };
    // 端末どうしでそろえていて、ほかの端末で替わったら、窓の条件も替える
    effect(() => {
      const next = alerter.prefs;
      if (sync.state !== "synced") return;
      untrack(() => {
        if (JSON.stringify(next) !== JSON.stringify(prefs.peek()))
          showPrefs(next);
      });
    });

    /**
     * 条件は、端末どうしでそろえていれば端末に覚えた条件。そろえていなければ、このブラウザが Web Push に
     * 登録してあればその条件、無ければ端末に覚えた条件
     */
    async function load(): Promise<void> {
      // 閉じて開き直したとき、送っている途中の条件より古い条件をサーバーから読まないよう、送り終わるのを待つ
      await prefsSettled();
      message.value = "";
      prefsMessage.value = "";
      notifyMessage.value = "";
      alerter.refreshPermission();
      showPrefs(alerter.prefs);
      if (Object.keys(cities.peek()).length === 0) void loadCities();
      block.value = pushBlock();
      let state: PushState;
      try {
        state = await readPushState();
      } catch (err) {
        message.value = failureText("Web Push の登録を読めませんでした", err);
        return;
      }
      info.value = state.info;
      endpoint.value = state.endpoint;
      // サーバーの鍵が替わっていて、購読を作り直せなかった (readPushState が作り直す)
      if (state.note) message.value = state.note;
      // 今の購読が届かない宛先なら、ここで分かる (readPushState が覚える)
      block.value = pushBlock();
      const i = state.info;
      if (!i.enabled || block.peek()) return;
      const mine = i.subscriptions.find((s) => s.endpoint === state.endpoint);
      if (!mine) return;
      if (sync.state !== "synced") showPrefs(mine.prefs);
      // そろえた設定と購読の条件が食い違っていたら (前の版の画面で替えたなど)、購読を合わせる
      else if (
        JSON.stringify(normalizePrefs(mine.prefs)) !==
        JSON.stringify(normalizePrefs(alerter.prefs))
      )
        sync.attach();
    }

    /**
     * 条件を変えたらすぐ端末に覚え、Web Push に登録してあればサーバーにも送る (保存のボタンは無い)。
     * 続けて変えたときに前の送信と追い越さないよう、送るのは 1 つずつ順に (`queuePrefs`。地図のメニューと同じ列)。
     * 端末どうしでそろえていれば、そちらに 1 回送るだけ (購読の条件はサーバーが替える)
     */
    function savePrefs(note = ""): void {
      // 範囲を替えたら、震度が既定のままなら替えた先の既定にする (`normalizePrefs` が既定と同じ値を外す)
      setPrefs(normalizePrefs(structuredClone(prefs.peek())));
      const shared = editPrefs(prefs.peek(), alerter);
      // Webhook にも同じ条件を使う (この人の Webhook 全部。無ければ送らない)
      if (!isPublic())
        void syncWebhookPrefs(structuredClone(prefs.peek())).then((failed) => {
          if (failed) prefsMessage.value = `${note}${failed}`;
        });
      if (shared) {
        prefsMessage.value = `${note}保存しています…`;
        void shared.then((result) => (prefsMessage.value = `${note}${result}`));
        return;
      }
      if (!registered.peek()) {
        prefsMessage.value = `${note}保存しました`;
        return;
      }
      prefsMessage.value = `${note}保存しています…`;
      void queuePrefs(save).then((result) => {
        if (result !== null) prefsMessage.value = `${note}${result}`;
      });
    }

    /** 音と読み上げの選択 (オフ / 通知音だけ / 読み上げも) */
    function setAudio(mode: AudioMode): void {
      alerter.setSettings(withAudioMode(alerter.settings, mode));
      // 押した操作の中で鳴らして、音の大きさを確かめてもらう (鳴らせるようにもなる)
      if (mode !== "off") alerter.preview();
    }

    /** 開いているときの OS の通知。オンにするとき、まだ聞いていなければ許可を聞く (このスイッチの操作の中で) */
    async function setNotify(input: HTMLInputElement): Promise<void> {
      const want = input.checked;
      const perm = await alerter.setNotify(want);
      // 許可されなかったときはスイッチを戻す
      input.checked = alerter.notifying;
      const ms = alerter.lastAskMs;
      notifyMessage.value =
        want && perm !== "granted"
          ? permissionDeniedText(navigator.userAgent, {
              asked: ms !== undefined,
              quiet: ms !== undefined && ms < QUIET_DENY_MS,
            })
          : "";
    }

    /** 住んでいる地域の候補 (市町村等の表) と、地震情報／細分区域の名前 (地図と同じファイル) */
    async function loadCities(): Promise<void> {
      try {
        const t = await readCities();
        quakeNames = t.quakeNames;
        cities.value = t.cities;
      } catch {
        // 候補が出ないだけ
      }
    }

    function setHome(code: string): void {
      patch({ home: code ? homeOf(code, cities.peek(), quakeNames) : null });
    }

    /** 端末の位置を 1 回だけ取り、入る市町村等を選ぶ。位置は端末の中で使うだけで、送るのは市町村等のコードだけ */
    function locate(): void {
      if (!("geolocation" in navigator)) {
        message.value =
          "このブラウザは位置を取れません。一覧から選んでください。";
        return;
      }
      locating.value = true;
      message.value = "";
      navigator.geolocation.getCurrentPosition(
        async (pos) => {
          try {
            // 地図のメニューの「ここを住んでいる地域にする」と同じ探し方
            const home = await homeAt(
              pos.coords.latitude,
              pos.coords.longitude,
            );
            if (home) {
              pref.value = home.code.slice(0, 2);
              patch({ home });
              savePrefs(`${home.name} を選びました。`);
            } else {
              message.value =
                "いまの位置が入る市町村が見つかりませんでした。一覧から選んでください。";
            }
          } catch (err) {
            message.value = failureText("市町村を探せませんでした", err);
          } finally {
            locating.value = false;
          }
        },
        (err) => {
          locating.value = false;
          message.value =
            err.code === err.PERMISSION_DENIED
              ? "位置の利用が許可されていません。一覧から選んでください。"
              : "位置を取れませんでした。一覧から選んでください。";
        },
        { maximumAge: 10 * 60_000, timeout: 20_000 },
      );
    }

    // 2026-11-16 より前に覚えた住んでいる地域には津波予報区が無い。表が読めたら引き直して覚え直す
    // (サーバーの購読と Webhook にも送る。サーバーは表を読まないので、ここで直す)
    effect(() => {
      const home = prefs.value.home;
      if (!p.open() || !home || home.tsunami !== undefined) return;
      if (Object.keys(cities.value).length === 0) return;
      const fresh = homeOf(home.code, cities.value, quakeNames);
      if (!fresh) return;
      untrack(() => {
        patch({ home: fresh });
        savePrefs();
      });
    });

    /** 「このブラウザで受ける」。登録して条件を送り、読み直す。結果は下の message に出す */
    async function register(): Promise<void> {
      message.value = "";
      const result = await save();
      await load();
      // 届かない宛先だったときは、文を Web Push の節そのものに出すので重ねない
      message.value = block.peek() ? "" : result;
    }

    /** 条件をサーバーに送り、結果の文を返す (送った後に条件を読み直さない。送っている間に変えた条件が戻るため) */
    async function save(): Promise<string> {
      const i = info.peek();
      if (!i?.enabled) return "";
      busy.value = true;
      try {
        return await sendPrefs(i.publicKey, structuredClone(prefs.peek()));
      } finally {
        busy.value = false;
      }
    }

    async function remove(target: string | undefined): Promise<void> {
      if (!target) return;
      busy.value = true;
      try {
        if (target === endpoint.peek()) {
          const reg = await navigator.serviceWorker.ready;
          const sub = await reg.pushManager.getSubscription();
          await sub?.unsubscribe();
        }
        const res = await fetch("/api/push", {
          method: "DELETE",
          headers: { "content-type": "application/json" },
          body: JSON.stringify({ endpoint: target }),
        });
        // サーバーが消せなかったときは、解除できたと言わない (このブラウザの購読は外れていても、送り先が残る)
        message.value = res.ok
          ? "解除しました"
          : `解除できませんでした (${res.status})`;
        await load();
      } catch (err) {
        message.value = failureText("解除できませんでした", err);
      } finally {
        busy.value = false;
      }
    }

    async function test(): Promise<void> {
      busy.value = true;
      try {
        const res = await fetch("/api/push/test", {
          method: "POST",
          headers: { "content-type": "application/json" },
          body: JSON.stringify({ endpoint: endpoint.peek() }),
        });
        if (res.ok) {
          const { result } = (await res.json()) as { result?: unknown };
          // 購読が切れていてサーバーが消したときは、登録済みの表示を読み直す (load は文を消すので先に)
          if (result === "gone") await load();
          message.value = pushTestText(result);
          return;
        }
        message.value =
          res.status === 429
            ? ((
                (await res.json().catch(() => null)) as {
                  message?: string;
                } | null
              )?.message ??
              "試しの通知は続けて送れません。しばらくしてから送ってください")
            : `送れませんでした (${res.status})`;
      } catch (err) {
        // つながらないときも黙らない
        message.value = failureText("送れませんでした", err);
      } finally {
        busy.value = false;
      }
    }

    // ---- 描く ----
    const small = (cls: string, ...c: Child[]) =>
      h("p", { class: `small${cls}` }, ...c);
    const status = (msg: () => string, testid?: string) =>
      when(msg, () =>
        h("p", { class: "small", role: "status", "data-testid": testid }, msg),
      );
    const secondary = (
      text: string | (() => string),
      onclick: () => void,
      extra: Record<string, string | (() => boolean)> = {},
    ) =>
      h(
        "button",
        { type: "button", class: "secondary", onclick, ...extra },
        text,
      );

    const prefSelect = options(
      h("select", {
        onchange: (e: Event) => {
          pref.value = (e.currentTarget as HTMLSelectElement).value;
          setHome("");
        },
      }),
      () => [
        { value: "", label: "選ばない" },
        ...prefGroups.value.map((g) => ({
          value: g.cities[0]?.code.slice(0, 2) ?? "",
          label: g.pref,
        })),
      ],
      () => pref.value,
    );
    const citySelect = options(
      h("select", {
        disabled: () => pref.value === "",
        "data-testid": "home-city",
        onchange: (e: Event) =>
          setHome((e.currentTarget as HTMLSelectElement).value),
      }),
      () => [
        { value: "", label: "選ばない" },
        ...prefCities.value.map((c) => ({ value: c.code, label: c.name })),
      ],
      () => prefs.value.home?.code ?? "",
    );

    const scopeRows = SCOPE_KINDS.map((kind) => [
      h(
        "label",
        null,
        `${SCOPE_LABEL[kind]} `,
        options(
          h("select", {
            "aria-describedby": `scope-${kind}`,
            "data-testid": `scope-${kind}`,
            onchange: (e: Event) =>
              patch({
                [kind]: (e.currentTarget as HTMLSelectElement).value as Scope,
              }),
          }),
          () => SCOPES.map((s) => ({ value: s, label: SCOPE_OPTION[s] })),
          () => prefs.value[kind],
        ),
      ),
      kind === "quake"
        ? when(
            () => prefs.value.quake !== "off",
            () =>
              h(
                "label",
                null,
                "地震を知らせる震度 ",
                options(
                  h("select", {
                    "aria-describedby": "scope-quake",
                    "data-testid": "quake-min",
                    onchange: (e: Event) =>
                      setPrefs(
                        withQuakeMin(
                          prefs.peek(),
                          (e.currentTarget as HTMLSelectElement)
                            .value as Intensity,
                        ),
                      ),
                  }),
                  () =>
                    INTENSITIES.map((i) => ({
                      value: i,
                      label: `震度${intensityLabel(i)}以上`,
                    })),
                  () => quakeMinOf(prefs.value),
                ),
              ),
          )
        : null,
      h("p", { class: "small muted", id: `scope-${kind}` }, () =>
        scopeText(kind, prefs.value[kind], prefs.value.quakeMin),
      ),
    ]);

    const notify = h("input", {
      type: "checkbox",
      role: "switch",
      disabled: () =>
        alerter.permission === "denied" || alerter.permission === "unsupported",
      onchange: (e: Event) =>
        void setNotify(e.currentTarget as HTMLInputElement),
      "data-testid": "alert-notify",
    });
    effect(() => {
      notify.checked = alerter.notifying;
    });

    const audio = options(
      h("select", {
        onchange: (e: Event) =>
          setAudio((e.currentTarget as HTMLSelectElement).value as AudioMode),
        "data-testid": "alert-audio",
      }),
      () =>
        AUDIO_MODES.map((m) => ({
          value: m,
          disabled:
            m === "speech" && !alerter.canSpeak && !alerter.settings.speech,
          label: `${AUDIO_LABEL[m]}${m === "speech" && !alerter.canSpeak ? " (このブラウザは対応していません)" : ""}`,
        })),
      () => audioModeOf(alerter.settings),
    );

    const voiceBlock = () => {
      const sel = options(
        h("select", {
          disabled: () => voiceSaving.value,
          onchange: (e: Event) =>
            void setVoice(e.currentTarget as HTMLSelectElement),
          "aria-describedby": "voice-note",
          "data-testid": "alert-voice",
        }),
        () =>
          (alerter.speech?.voices ?? []).map((v) => ({
            value: String(v.id),
            label: voiceLabel(v),
          })),
        () => String(alerter.voiceId ?? ""),
      );
      const frag = document.createDocumentFragment();
      frag.append(
        h("label", null, "声 ", sel),
        h(
          "p",
          { class: "small", id: "voice-note" },
          "声はこの家の全部の端末で同じになります (サーバーに保存します)。「音と読み上げ」の選択は端末ごとです。",
        ),
        status(() => voiceMessage.value, "voice-status"),
      );
      return frag;
    };

    const othersList = h("ul", { class: "small" });
    list(
      othersList,
      () => others.value,
      (o) => o.endpoint,
      (o) =>
        h(
          "li",
          null,
          () =>
            `${o.value.label || "名前なし"} (${new Date(o.value.createdAt).toLocaleDateString("ja-JP")}) `,
          secondary(
            () => "解除",
            () => void remove(o.peek().endpoint),
            { disabled: () => busy.value },
          ),
        ),
    );

    const pushReady = () => info.value?.enabled === true && !block.value;
    const m = modal({
      open: p.open,
      onclose: p.onclose,
      labelledby: "push-title",
      rootClass: "c-push",
      boxClass: "modal-box stack",
      children: () => [
        h("h1", { id: "push-title" }, "通知"),
        syncChoice(alerter),
        small(
          " muted",
          isPublic()
            ? "条件はこのブラウザごとに覚え、開いているときの通知・音・読み上げに使います。閉じている間は知らせません。訓練・試験も知らせません。"
            : () =>
                `${
                  sync.state === "synced"
                    ? "条件と一覧の種類は、ログインした端末どうしでそろえ"
                    : "条件はこのブラウザごとに覚え"
                }、開いているときの通知・音・読み上げと、Web Push・Webhook に使います。訓練・試験は知らせません。`,
        ),
        // 条件は変えたらすぐ覚える (change はここまで上がってくる)
        h(
          "div",
          { class: "stack", onchange: () => savePrefs() },
          h(
            "fieldset",
            { class: "home", "data-testid": "home" },
            h("legend", null, "住んでいる地域"),
            small(
              " muted",
              isPublic()
                ? "下の「住んでいる地域と現在地」に使います。この端末に覚えます。"
                : "下の「住んでいる地域と現在地」に使います。タブを閉じていても通知を送るため、サーバーに市町村だけを覚えさせます。",
            ),
            h(
              "div",
              { class: "home-pick" },
              h("label", null, "都道府県 ", prefSelect),
              h("label", null, "市町村 ", citySelect),
            ),
            h(
              "div",
              { class: "cluster" },
              secondary(
                () =>
                  locating.value ? "位置を取っています…" : "現在地から選ぶ",
                locate,
                {
                  disabled: () =>
                    locating.value || Object.keys(cities.value).length === 0,
                  "data-testid": "home-locate",
                },
              ),
            ),
            h("p", { class: "small muted", "data-testid": "home-note" }, () =>
              homeNote(prefs.value.home, !isPublic()),
            ),
          ),
          scopeRows,
          small(
            " muted",
            "特別警報にあたるもの (気象の特別警報・大津波警報・噴火警報 (レベル 4・5)) と、南海トラフ地震臨時情報・南海トラフ地震関連解説情報 (定例外)・後発地震注意情報は、「知らせない」を選んでもいつも知らせます。",
          ),
          status(() => prefsMessage.value, "prefs-status"),
        ),
        syncFoot(),

        h("h2", { class: "section-head" }, "開いているとき"),
        small(
          " muted",
          "sonae を開いている間に条件に合う情報を受けたら、OS の通知と、短い音と読み上げで知らせます。OS の通知は、通知を許可していれば画面を押す前でも OS の通知音で鳴ります。音と読み上げは、ふつうは画面を一度押すまでブラウザが止めます。sonae をアプリとして入れる (Chrome・Edge) か、サイトの設定で自動再生を許す (Firefox・Safari・Edge) と、開いただけで鳴らせることがあります。",
        ),
        when(
          () => alerter.alerting && isDesktopEdge(ua()),
          () =>
            h(
              "p",
              { class: "small muted", "data-testid": "edge-sleep" },
              EDGE_SLEEP_HINT,
            ),
        ),
        h("label", null, notify, " OS の通知を出す"),
        when(
          () => alerter.permission === "unsupported",
          () => small(" muted", "このブラウザは通知に対応していません。"),
        ),
        when(
          () => alerter.permission === "denied" && !notifyMessage.value,
          () => small(" muted", permissionDeniedText(ua())),
        ),
        when(
          () => alerter.permission === "default",
          () => small(" muted", "オンにすると、通知の許可を聞きます。"),
        ),
        when(
          () =>
            alerter.permission !== "unsupported" &&
            alerter.permission !== "default" &&
            !(alerter.permission === "denied" && !notifyMessage.value) &&
            alerter.notifying &&
            alerter.settings.sound,
          () =>
            small(
              " muted",
              "音を鳴らせたときは、通知を音なしで出します (2 つの音を重ねない)。",
            ),
        ),
        status(() => notifyMessage.value),
        h("label", null, "音と読み上げ ", audio),
        when(
          () => alerter.settings.speech && !alerter.canSpeak,
          () =>
            h(
              "p",
              { class: "small muted", "data-testid": "alert-no-speech" },
              "このブラウザは読み上げに対応していないため、通知音だけを鳴らします。",
            ),
        ),
        when(
          () =>
            alerter.settings.speech &&
            !isPublic() &&
            alerter.voicevox &&
            alerter.speech !== undefined,
          voiceBlock,
        ),
        // いまの選択どおりに鳴らす (読み上げもなら、選んである声で試しの文も読む)。声の保存中は止める
        when(
          () => alerter.settings.sound,
          () =>
            h(
              "div",
              { class: "cluster" },
              secondary(
                () => "試しに鳴らす",
                () => alerter.preview(),
                {
                  disabled: () => alerter.settings.speech && voiceSaving.value,
                  "data-testid": "alert-preview",
                },
              ),
            ),
        ),
        small(
          " muted",
          "画面への配信が 30 秒続けて切れたら、上でオンにしたもの (通知・音・読み上げ) で知らせます。戻ったら短く知らせます。切れている間も、自動で再接続します。",
        ),
        h(
          "p",
          { class: "small muted", "data-testid": "alert-here-city" },
          () =>
            `地図で現在地を出している間は、いる市町村も「住んでいる地域と現在地」に使います。位置はこの端末の中で市町村にするだけで、サーバーに送りません。${
              alerter.here
                ? `いまは${alerter.here.name}にいます。`
                : "いまは地図の現在地がオフか、まだ取れていないので、住んでいる地域だけで見ます。"
            }`,
        ),

        isPublic()
          ? null
          : h(
              "h2",
              { class: "section-head" },
              "Web Push (タブを閉じていても届く)",
            ),
        when(
          () => !isPublic() && !info.value,
          () => small(" muted", "読んでいます…"),
        ),
        when(
          () => !isPublic() && info.value?.enabled === false,
          () =>
            small(
              "",
              "サーバーに VAPID の鍵が入っていないので、Web Push は切ってあります。",
            ),
        ),
        // 黙って押せないままにしない。何ができないかと、代わりの方法を出す
        when(
          () => info.value?.enabled === true && block.value,
          () =>
            h(
              "p",
              {
                class: "small",
                role: "status",
                "data-testid": "push-unsupported",
              },
              () => {
                const b = block.value;
                return b ? pushBlockText(b, navigator.userAgent) : "";
              },
            ),
        ),
        when(pushReady, () => {
          const frag = document.createDocumentFragment();
          frag.append(
            small(" muted", () =>
              registered.value
                ? "このブラウザは登録済みです。上の条件を変えると、Web Push にもそのまま使います。"
                : "登録すると、上の条件でこのブラウザに通知を送ります。",
            ),
            h(
              "div",
              { class: "cluster" },
              when(
                () => registered.value,
                () => {
                  const f = document.createDocumentFragment();
                  f.append(
                    secondary(
                      () => "試しに送る",
                      () => void test(),
                      {
                        disabled: () => busy.value,
                      },
                    ),
                    " ",
                    secondary(
                      () => "解除",
                      () => void remove(endpoint.peek()),
                      { disabled: () => busy.value },
                    ),
                  );
                  return f;
                },
              ),
              when(
                () => !registered.value,
                () =>
                  h(
                    "button",
                    {
                      type: "button",
                      onclick: () => void register(),
                      disabled: () => busy.value,
                    },
                    "このブラウザで受ける",
                  ),
              ),
            ),
            when(
              () => others.value.length > 0,
              () =>
                h(
                  "details",
                  null,
                  h(
                    "summary",
                    { class: "small" },
                    () => `ほかのブラウザ (${others.value.length})`,
                  ),
                  othersList,
                ),
            ),
          );
          return frag;
        }),
        status(() => message.value),
        isPublic()
          ? null
          : webhookSection({ open: p.open, prefs: () => prefs.value }),
        // 通知が出せないときに、ブラウザが答えている状態をそのまま見せる (設定の画面と食い違うときの手がかり)
        h(
          "details",
          {
            ontoggle: (e: Event) => {
              if ((e.currentTarget as HTMLDetailsElement).open) void readDiag();
            },
          },
          h(
            "summary",
            { class: "small" },
            "ブラウザの通知の状態 (うまくいかないとき)",
          ),
          diagList(),
        ),
      ],
    });

    function diagList(): HTMLDListElement {
      const dl = h("dl", { class: "diag tiny", "data-testid": "notify-diag" });
      // 行は読むたびに全部替わるので、まとめて描き直す
      effect(() =>
        dl.replaceChildren(
          ...diag.value.flatMap(([k, v]) => [
            h("dt", null, k),
            h("dd", null, v),
          ]),
        ),
      );
      return dl;
    }

    // 開いたら、そのたびに購読と条件を読み直す
    effect(() => {
      if (!p.open()) return;
      untrack(() => {
        load().catch(
          (err: unknown) =>
            (message.value = failureText("読めませんでした", err)),
        );
      });
    });

    el.append(m.dialog);
    m.sync();
    onCleanup(() => m.dialog.remove());
    return dispose;
  });
}
