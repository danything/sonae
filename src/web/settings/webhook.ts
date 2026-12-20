/**
 * 「通知」の窓の Webhook の節 (`WebhookSettings.svelte` を写したもの)。Discord や Slack の Incoming Webhook の URL を足すと、
 * 上の条件に合う報を Web Push と同じ見出しと本文で送る。
 * URL は秘密 (知っていれば誰でも投稿できる) なので、足した後はホストだけを出す (サーバーも URL を返さない)。
 * 窓を開くたびに読み直す
 */
import { failureText } from "#lib/failure.ts";
import { jst } from "#lib/format.ts";
import type { PushPrefs } from "#lib/push.ts";
import {
  addWebhook,
  readWebhooks,
  removeWebhook,
  testWebhook,
} from "#lib/webhook-client.ts";
import { statusLabel, type WebhookView } from "#lib/webhook.ts";

import { when } from "../dialogs/when.ts";
import { h } from "../h.ts";
import { list } from "../list.ts";
import { effect, signal, untrack } from "../signal.ts";

export interface WebhookProps {
  /** 窓が開いているか (開いたら読み直す) */
  open: () => boolean;
  /** 足すときに使う「通知」の条件 */
  prefs: () => PushPrefs;
}

/** 節の中身 (見出し・説明・欄・一覧・結果の文)。持ち主 (root) の中で呼ぶ */
export function webhookSection(p: WebhookProps): DocumentFragment {
  const hooks = signal<WebhookView[] | undefined>(undefined);
  const busy = signal(false);
  const message = signal("");

  async function load(): Promise<void> {
    try {
      hooks.value = await readWebhooks();
    } catch (err) {
      message.value = failureText("Webhook を読めませんでした", err);
    }
  }

  effect(() => {
    if (!p.open()) return;
    untrack(() => {
      message.value = "";
      void load();
    });
  });

  const url = h("input", {
    type: "url",
    required: true,
    autocomplete: "off",
    placeholder: "https://discord.com/api/webhooks/...",
    "data-testid": "webhook-url",
  });

  async function add(e: Event): Promise<void> {
    e.preventDefault();
    busy.value = true;
    try {
      const failed = await addWebhook(
        url.value.trim(),
        structuredClone(p.prefs()),
      );
      // 足せたら URL を欄から消す (画面に残さない)
      if (!failed) url.value = "";
      message.value = failed ?? "追加しました。上の条件で送ります";
      await load();
    } catch (err) {
      message.value = failureText("追加できませんでした", err);
    } finally {
      busy.value = false;
    }
  }

  /** 試す・消すの共通 (結果の文を出して読み直す) */
  async function act(
    run: () => Promise<string>,
    failed: string,
  ): Promise<void> {
    busy.value = true;
    try {
      message.value = await run();
      await load();
    } catch (err) {
      message.value = failureText(failed, err);
    } finally {
      busy.value = false;
    }
  }

  const ul = h("ul", { class: "small hooks", "data-testid": "webhook-list" });
  list(
    ul,
    () => hooks.value ?? [],
    (x) => String(x.id),
    (x) =>
      h(
        "li",
        null,
        h("span", { class: "host" }, () => x.value.host),
        " ",
        h("span", { class: "muted" }, () => {
          const v = x.value;
          return `直近の結果: ${statusLabel(v.lastStatus)}${v.lastSentAt ? ` (${jst(new Date(v.lastSentAt).toISOString())})` : ""}`;
        }),
        " ",
        h(
          "span",
          { class: "cluster" },
          h(
            "button",
            {
              type: "button",
              class: "secondary",
              onclick: () =>
                void act(() => testWebhook(x.peek().id), "送れませんでした"),
              disabled: () => busy.value,
            },
            "試しに送る",
          ),
          " ",
          h(
            "button",
            {
              type: "button",
              class: "secondary",
              onclick: () =>
                void act(
                  async () =>
                    (await removeWebhook(x.peek().id)) ?? "解除しました",
                  "解除できませんでした",
                ),
              disabled: () => busy.value,
            },
            "解除",
          ),
        ),
      ),
  );

  const frag = document.createDocumentFragment();
  frag.append(
    h("h2", { class: "section-head" }, "Webhook (Discord・Slack など)"),
    h(
      "p",
      { class: "small muted" },
      "Discord や Slack の Incoming Webhook の URL を足すと、上の条件に合う情報を Web Push と同じ見出しと本文で送ります。条件は、上で最後に変えたものを使います。URL を知っていれば誰でも投稿できるので、足した後は送り先のホストだけを出します。",
    ),
    h(
      "form",
      { class: "stack", onsubmit: (e: Event) => void add(e) },
      h("label", null, "URL ", url),
      h(
        "div",
        { class: "cluster" },
        h(
          "button",
          {
            type: "submit",
            class: "secondary",
            disabled: () => busy.value,
            "data-testid": "webhook-add",
          },
          "追加",
        ),
      ),
    ),
    when(
      () => (hooks.value?.length ?? 0) > 0,
      () => ul,
    ),
    when(
      () => message.value,
      () =>
        h(
          "p",
          { class: "small", role: "status", "data-testid": "webhook-status" },
          () => message.value,
        ),
    ),
  );
  return frag;
}
