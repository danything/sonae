<script lang="ts">
  import Play from "~icons/lucide/play";
  import TriangleAlert from "~icons/lucide/triangle-alert";
  import X from "~icons/lucide/x";

  import Icon from "#lib/components/Icon.svelte";
  import KmoniFigure from "#lib/components/KmoniFigure.svelte";
  import type { KmoniFeed } from "#lib/kmoni-feed.svelte.ts";

  /**
   * **地図の左下の小さな強震モニタ** (持ち主の決定、2026-12-08。docs/ui.md の「強震モニタ」)。
   * 「強震モニタ」の窓と同じ 3 枚重ねの図を縮めて出すだけ (画像は変えない)。読み込みは窓と同じ 1 つの仕組み (`feed`) で、
   * 窓が開いていても同じ 1 枚を出す。押すと窓が開く。
   *
   * - 止まっている (自動で読まない端末・人が止めた) ときは、図の真ん中に ▶ を出す。続けて読めていないときは、図の右上に注意の三角を出す
   * - 隠すボタン (`onhide`) は、置く側が渡したときだけ出す (緊急地震速報が出ている間は隠せない)
   * - 置き場所 (地図の左下) は置く側が決める
   */
  let {
    feed,
    onopen,
    onhide,
  }: {
    feed: KmoniFeed;
    onopen: () => void;
    onhide?: (() => void) | undefined;
  } = $props();
</script>

<div class="kmoni-mini" data-testid="kmoni-mini">
  <button
    type="button"
    class="open"
    aria-haspopup="dialog"
    aria-label="強震モニタを開く"
    title="強震モニタを開く"
    onclick={onopen}
  >
    <KmoniFigure shown={feed.shown} testid="kmoni-mini" />
  </button>
  {#if feed.failing}
    <!-- 続けて読めていない (止まった端末では、読み直しもやめている)。詳しくは窓に出す -->
    <span
      class="fail"
      role="img"
      aria-label="防災科研から新しい画像を読めていません"
      title="防災科研から新しい画像を読めていません (押すと窓で詳しく)"
      data-testid="kmoni-mini-fail"
      ><Icon icon={TriangleAlert} size={0.875} /></span
    >
  {/if}
  {#if !feed.playing}
    <button
      type="button"
      class="play"
      aria-label="1 秒ごとに再読み込み"
      title="1 秒ごとに再読み込み"
      onclick={() => (feed.playing = true)}
      data-testid="kmoni-mini-play"><Icon icon={Play} size={1} /></button
    >
  {/if}
  <div class="foot">
    <span class="credit">防災科研 強震モニタ</span>
    {#if onhide}
      <button
        type="button"
        class="hide"
        aria-label="小さな強震モニタを隠す"
        title="隠す (「強震モニタ」の窓から戻せます)"
        onclick={onhide}
        data-testid="kmoni-mini-hide"><Icon icon={X} size={0.875} /></button
      >
    {/if}
  </div>
</div>

<style>
  /*
   * 地図 (動く中身) の上に浮くので、地図の上のほかの部品 (現在地のボタンなど) と同じく操作の層 (面と影) に乗せる。
   * 塗りは図だけで、枠は塗らない。出るときは透明度と transform だけで少し下から出る
   */
  .kmoni-mini {
    position: relative;
    width: var(--kmoni-mini-w, 9rem);
    padding: var(--so-space-1);
    border-radius: var(--so-item-radius);
    background: var(--so-float);
    box-shadow: var(--so-shadow-pop);
    animation: kmoni-mini-enter var(--so-duration-enter) var(--so-ease-spring)
      both;
  }
  @keyframes kmoni-mini-enter {
    from {
      opacity: 0;
      transform: translateY(0.5rem);
    }
  }
  .open {
    display: block;
    width: 100%;
    margin: 0;
    padding: 0;
    border: 0;
    border-radius: calc(var(--so-item-radius) - var(--so-space-1));
    overflow: hidden;
    background: none;
    cursor: pointer;
  }
  .play {
    position: absolute;
    top: calc(var(--so-space-1) + (var(--kmoni-mini-w, 9rem) * 200 / 352));
    left: 50%;
    display: grid;
    place-items: center;
    width: 2.25rem;
    height: 2.25rem;
    margin: 0;
    padding: 0;
    border: 0;
    border-radius: var(--so-radius-full);
    background: var(--so-float);
    box-shadow: var(--so-shadow-pop);
    color: var(--so-fg);
    transform: translate(-50%, -50%);
  }
  /* 読めていない印。図の右上の角に、操作の層の丸で重ねる (押せない。押すのは図) */
  .fail {
    position: absolute;
    top: calc(2 * var(--so-space-1));
    right: calc(2 * var(--so-space-1));
    display: grid;
    place-items: center;
    width: 1.5rem;
    height: 1.5rem;
    border-radius: var(--so-radius-full);
    background: var(--so-float);
    box-shadow: var(--so-shadow-pop);
    color: var(--so-warn-text);
    pointer-events: none;
  }
  .foot {
    display: flex;
    align-items: center;
    justify-content: space-between;
    height: var(--kmoni-mini-foot, 1.5rem);
    padding-left: var(--so-space-1);
  }
  .credit {
    overflow: hidden;
    color: var(--so-muted);
    font-size: 0.625rem;
    line-height: 1.2;
    white-space: nowrap;
    text-overflow: ellipsis;
  }
  .hide {
    display: grid;
    flex: none;
    position: relative;
    place-items: center;
    width: 1.25rem;
    height: 1.25rem;
    margin: 0;
    padding: 0;
    border: 0;
    border-radius: var(--so-radius-full);
    background: none;
    color: var(--so-muted);
  }
  /* × は小さいので、押せる所だけ指の大きさまで広げる (見た目は変えない) */
  .hide::after {
    content: "";
    position: absolute;
    inset: -0.75rem -0.25rem -0.25rem -0.5rem;
  }
  @media (hover: hover) {
    .hide:hover {
      color: var(--so-fg);
    }
  }
</style>
