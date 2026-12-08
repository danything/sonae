<script lang="ts">
  import "@sveti/blades/components/modal";

  import { untrack } from "svelte";
  import ExternalLink from "~icons/lucide/external-link";
  import Pause from "~icons/lucide/pause";
  import Play from "~icons/lucide/play";
  import TriangleAlert from "~icons/lucide/triangle-alert";

  import Icon from "#lib/components/Icon.svelte";
  import KmoniFigure from "#lib/components/KmoniFigure.svelte";
  import { jstSeconds } from "#lib/format.ts";
  import type { KmoniFeed } from "#lib/kmoni-feed.svelte.ts";
  import { KMONI_URL, LMONI_URL } from "#lib/kmoni.ts";
  import { KMONI_NOTE } from "#lib/notice.ts";

  /**
   * **強震モニタ**。防災科研の「リアルタイム震度」(地表) の画像を、公式のページと同じく背景の地図と凡例に重ねて、そのまま出す窓
   * (docs/design.md 1 章の「入れない」・docs/ui.md)。地図の左下の小さな枠 (`KmoniMini`)、広い形の利用者のメニュー、
   * スマホの形の下のタブ、緊急地震速報の詳しい内容から開く。
   *
   * - 画像は小さな枠と同じ 1 つの仕組み (`feed`。`#lib/kmoni-feed.svelte.ts`) が読み、同じ 1 枚を出す
   * - 「地図の左下に小さく出す」(`mini`) で、小さな枠を隠したのを戻せる
   * - 閉じるのは左下の「閉じる」・幕・Esc
   */
  let {
    open = $bindable(false),
    feed,
    mini = $bindable(true),
  }: { open?: boolean; feed: KmoniFeed; mini?: boolean } = $props();
  let dialog = $state<HTMLDialogElement>();

  $effect(() => {
    if (!dialog) return;
    if (open && !dialog.open) dialog.showModal();
    else if (!open && dialog.open) dialog.close();
  });

  // 開くたびに、止まっていて自動で読まない端末なら、止めたまま 1 枚だけ読み直す (小さな枠が前に読んだ古い 1 枚を出し続けない)
  $effect(() => {
    if (open) untrack(() => feed.opened());
  });

  const shown = $derived(feed.shown);
  const playLabel = $derived(
    feed.playing ? "自動の再読み込みを止める" : "1 秒ごとに再読み込み",
  );

  /** 窓の下に置く公式のページ (強震モニタは HTTP だけ。開くだけで、画像は読まない) */
  const OFFICIAL = [
    { name: "強震モニタ", href: KMONI_URL, testid: "kmoni-official" },
    { name: "長周期地震動モニタ", href: LMONI_URL, testid: undefined },
  ];
</script>

<dialog
  bind:this={dialog}
  closedby="any"
  aria-labelledby="kmoni-title"
  onclose={() => (open = false)}
>
  <!-- 枠の外を押したら閉じる (「出典と注意」の窓と同じ作り) -->
  <button
    type="button"
    class="modal-backdrop"
    tabindex="-1"
    aria-label="閉じる"
    onclick={() => dialog?.close()}
  ></button>
  <article class="modal-box">
    <h1 id="kmoni-title">強震モニタ</h1>
    <p class="small muted" data-testid="kmoni-time">
      地表のリアルタイム震度{#if shown}・{jstSeconds(shown.at)}{/if}
    </p>
    {#if open}
      <div class="figure">
        <KmoniFigure {shown} testid="kmoni" />
      </div>
    {/if}
    <div class="stack body">
      {#if feed.failing}
        <p class="tiny" data-testid="kmoni-fail">
          <span class="warn-mark"><Icon icon={TriangleAlert} /></span>
          防災科研から新しい画像を読めていません{shown
            ? `。${jstSeconds(shown.at)} の画像を出しています`
            : ""}。端末の時計がずれていると読めないことがあります。
        </p>
      {/if}
      {#if feed.still && !feed.playing}
        <p class="tiny muted" data-testid="kmoni-still">
          この端末では自動で再読み込みしません。▶ を押すと 1
          秒ごとに再読み込みします。
        </p>
      {/if}
      <p class="small">{KMONI_NOTE}</p>
      <!-- 地図の左下の小さな枠を出すか (端末に覚える。隠していても、緊急地震速報が出ている間は出す) -->
      <label class="small">
        <input
          type="checkbox"
          role="switch"
          bind:checked={mini}
          data-testid="kmoni-mini-pref"
        />
        地図の左下に小さく出す (緊急地震速報が出ている間はいつも出す)
      </label>
      <p class="tiny muted" data-testid="kmoni-credit">
        出典：防災科学技術研究所 強震モニタ・長周期地震動モニタ
        (K-NET・KiK-net)。画像はこのブラウザが防災科研から直接読み、そのまま出しています。
      </p>
      <ul class="small links">
        {#each OFFICIAL as o (o.href)}
          <li>
            <a
              href={o.href}
              target="_blank"
              rel="noopener noreferrer"
              data-testid={o.testid}
              >{o.name} (公式のページ)<Icon
                icon={ExternalLink}
                size={0.875}
              /></a
            >
          </li>
        {/each}
      </ul>
    </div>
    <div class="modal-foot">
      <button type="button" class="secondary" onclick={() => dialog?.close()}
        >閉じる</button
      >
      <button
        type="button"
        class="ghost small play"
        aria-label={playLabel}
        title={playLabel}
        onclick={() => (feed.playing = !feed.playing)}
        data-testid="kmoni-play"
        ><Icon icon={feed.playing ? Pause : Play} /></button
      >
    </div>
  </article>
</dialog>

<style>
  .modal-box {
    max-width: 26rem;
  }
  /* 図の幅は窓に合わせる (高さは画像の縦横の比で決まる) */
  .figure {
    max-width: 22rem;
    margin: var(--so-space-3) auto 0;
  }
  .body {
    margin-top: var(--so-space-3);
  }
  .links {
    margin: 0;
    padding-left: var(--so-space-5);
  }
  .links a {
    display: inline-flex;
    align-items: center;
    gap: var(--so-space-1);
  }
  .warn-mark {
    display: inline-flex;
    vertical-align: -0.125em;
    color: var(--so-warn-text);
  }
  .play {
    margin-left: auto;
  }
</style>
