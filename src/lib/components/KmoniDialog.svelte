<script lang="ts">
  import "@sveti/blades/components/modal";

  import { untrack } from "svelte";
  import ExternalLink from "~icons/lucide/external-link";
  import Pause from "~icons/lucide/pause";
  import Play from "~icons/lucide/play";
  import TriangleAlert from "~icons/lucide/triangle-alert";

  import Icon from "#lib/components/Icon.svelte";
  import { jstSeconds } from "#lib/format.ts";
  import {
    KMONI_BASE_MAP,
    KMONI_FAIL_NOTE_AFTER,
    KMONI_SCALE,
    KMONI_SIZE,
    KMONI_TICK_MS,
    KMONI_URL,
    type KmoniLag,
    kmoniShindoUrl,
    LMONI_URL,
    nextLag,
    startLag,
  } from "#lib/kmoni.ts";
  import { isLite } from "#lib/lite.ts";
  import { KMONI_NOTE } from "#lib/notice.ts";

  /**
   * **強震モニタ**。防災科研の「リアルタイム震度」(地表) の画像を、公式のページと同じく背景の地図と凡例に重ねて、そのまま出す窓
   * (docs/design.md 1 章の「入れない」・docs/ui.md)。広い形の利用者のメニュー、スマホの形の下のタブ、緊急地震速報の詳しい内容から開く。
   *
   * - 画像は見る人のブラウザが `<img>` (と、次の 1 枚を先に読む `Image`) で防災科研 (長周期地震動モニタ) から直接読む。
   *   sonae のサーバーは触れず、色も読まない (`#lib/kmoni.ts`)
   * - 読むのは窓を開いていて画面が見えている間だけ。1 秒ごとに、端末の時計の「いま − 数秒」の 1 枚を読む。
   *   読めたら出している 1 枚と入れ替え、読めなければ出している 1 枚を残す (壊れた画像を出さない)
   * - ソフトウェアで描いている端末 (`data-lite`) と動きを減らす設定では、開いたときに 1 枚だけ読んで止める (▶ で 1 秒ごとに読む)
   * - 閉じるのは左下の「閉じる」・幕・Esc
   */
  let { open = $bindable(false) }: { open?: boolean } = $props();
  let dialog = $state<HTMLDialogElement>();

  $effect(() => {
    if (!dialog) return;
    if (open && !dialog.open) dialog.showModal();
    else if (!open && dialog.open) dialog.close();
  });

  /** 出している 1 枚 (URL と、その画像の時刻) */
  let shown = $state<{ url: string; at: string } | null>(null);
  /** 1 秒ごとに読んでいるか。人が止めるか、自動で読まない端末では止まる */
  let playing = $state(true);
  /** 自動で読まない端末か (ソフトウェアで描いている・動きを減らす設定) */
  let still = $state(false);
  /** 画面 (タブ) が見えているか */
  let visible = $state(true);
  /**
   * 何秒前の画像を読むかと、続けて読めた・読めなかった回数。読み始めるたび (窓を開いた・画面がまた見えた・▶ を押した)
   * と、窓を閉じたときに始めの値に戻す
   */
  let lag = $state.raw<KmoniLag>(startLag());
  /** 最後に読み始めた時刻 (ミリ秒)。止めて始め直しても、1 秒より短い間隔で読まない */
  let lastStart = 0;

  $effect(() => {
    const reduce = matchMedia("(prefers-reduced-motion: reduce)");
    const seen = () => (still = reduce.matches || isLite());
    seen();
    reduce.addEventListener("change", seen);
    const onvisible = () => (visible = document.visibilityState === "visible");
    onvisible();
    document.addEventListener("visibilitychange", onvisible);
    return () => {
      reduce.removeEventListener("change", seen);
      document.removeEventListener("visibilitychange", onvisible);
    };
  });

  // 開くたびに、自動で読まない端末では止めて始める。閉じたら出していた 1 枚を捨てる (次に開いたとき古い画像を出さない)。
  // 開いている間に端末の設定が替わっても、人が押した ⏸ / ▶ は上書きしない
  $effect(() => {
    if (open) {
      playing = !untrack(() => still);
    } else {
      shown = null;
      lag = startLag();
    }
  });

  // 読む。窓を開いていて画面が見えている間だけ。止めている間は、まだ 1 枚も出していなければ 1 枚だけ読む
  $effect(() => {
    if (!open || !visible) return;
    const auto = playing;
    // 出している 1 枚が替わるたびに読む間を数え直さないよう、shown は追わない
    if (!auto && untrack(() => shown) !== null) return;
    // 長く読めなかった後の遅れを持ち越さない
    lag = startLag();
    let stopped = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let probe: HTMLImageElement | null = null;
    const tick = () => {
      lastStart = Date.now();
      const ms = lastStart - lag.lag * 1000;
      const url = kmoniShindoUrl(ms);
      const img = new Image();
      img.referrerPolicy = "no-referrer";
      probe = img;
      const done = (ok: boolean) => {
        if (stopped) return;
        lag = nextLag(lag, ok);
        if (ok)
          shown = {
            url,
            at: new Date(Math.floor(ms / 1000) * 1000).toISOString(),
          };
        if (auto) schedule();
        else if (!ok && lag.fails < KMONI_FAIL_NOTE_AFTER) schedule();
      };
      img.onload = () => done(true);
      img.onerror = () => done(false);
      img.src = url;
    };
    const schedule = () => {
      timer = setTimeout(
        tick,
        Math.max(0, lastStart + KMONI_TICK_MS - Date.now()),
      );
    };
    schedule();
    return () => {
      stopped = true;
      clearTimeout(timer);
      // 読みかけの 1 枚は捨てる (閉じた後に読み終えても出さない)
      if (probe) probe.src = "";
    };
  });

  const failing = $derived(lag.fails >= KMONI_FAIL_NOTE_AFTER);

  /** 窓の下に置く公式のページ (強震モニタは HTTP だけ。開くだけで、画像は読まない) */
  const OFFICIAL = [
    { name: "強震モニタ", href: KMONI_URL, testid: "kmoni-official" },
    { name: "長周期地震動モニタ", href: LMONI_URL, testid: undefined },
  ];
</script>

<!-- 重ねる 1 枚 (3 枚とも同じ大きさ。参照元は付けない) -->
{#snippet layer(src: string, alt: string, testid?: string)}
  <img
    {src}
    {alt}
    width={KMONI_SIZE.width}
    height={KMONI_SIZE.height}
    referrerpolicy="no-referrer"
    draggable="false"
    data-testid={testid}
  />
{/snippet}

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
      <!--
        公式のページと同じく、背景の地図・揺れの画像・凡例の 3 枚を同じ大きさで重ねる。どれも防災科研から直接読み、
        色は読まない (canvas に描かない)。揺れの画像は、先に読み終えた 1 枚だけを出す
      -->
      <div class="figure" data-testid="kmoni-figure">
        {@render layer(KMONI_BASE_MAP, "")}
        {#if shown}
          {@render layer(
            shown.url,
            `地表のリアルタイム震度 (${jstSeconds(shown.at)})`,
            "kmoni-shindo",
          )}
        {/if}
        {@render layer(KMONI_SCALE, "凡例 (リアルタイム震度の色)")}
      </div>
    {/if}
    <div class="stack body">
      {#if failing}
        <p class="tiny" data-testid="kmoni-fail">
          <span class="warn-mark"><Icon icon={TriangleAlert} /></span>
          防災科研から新しい画像を読めていません{shown
            ? `。${jstSeconds(shown.at)} の画像を出しています`
            : ""}。端末の時計がずれていると読めないことがあります。
        </p>
      {/if}
      {#if still && !playing}
        <p class="tiny muted" data-testid="kmoni-still">
          この端末では自動で再読み込みしません。▶ を押すと 1
          秒ごとに再読み込みします。
        </p>
      {/if}
      <p class="small">{KMONI_NOTE}</p>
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
        aria-label={playing
          ? "自動の再読み込みを止める"
          : "1 秒ごとに再読み込み"}
        onclick={() => (playing = !playing)}
        data-testid="kmoni-play"><Icon icon={playing ? Pause : Play} /></button
      >
    </div>
  </article>
</dialog>

<style>
  .modal-box {
    max-width: 26rem;
  }
  /* 3 枚を同じ大きさで重ねる。幅は窓に合わせ、画像の縦横の比 (352 × 400) を保つ */
  .figure {
    position: relative;
    width: 100%;
    max-width: 22rem;
    margin: var(--so-space-3) auto 0;
    aspect-ratio: 352 / 400;
  }
  .figure img {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    user-select: none;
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
