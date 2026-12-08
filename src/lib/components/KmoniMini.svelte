<script lang="ts">
  import Play from "~icons/lucide/play";
  import TriangleAlert from "~icons/lucide/triangle-alert";
  import X from "~icons/lucide/x";

  import Icon from "#lib/components/Icon.svelte";
  import KmoniFigure from "#lib/components/KmoniFigure.svelte";
  import type { KmoniFeed } from "#lib/kmoni-feed.svelte.ts";
  import { KMONI_NOTE } from "#lib/notice.ts";

  /**
   * **地図の左下の小さな強震モニタ** (持ち主の決定、2026-12-08。docs/ui.md の「強震モニタ」)。
   * 「強震モニタ」の窓と同じ 3 枚重ねの図を縮めて出すだけ (画像は変えない。角も切らない)。読み込みは窓と同じ 1 つの仕組み (`feed`) で、
   * 窓が開いていても同じ 1 枚を出す。押すと窓が開く。出典は短く「防災科研 強震モニタ」とし、正式な出典・公式のページへのリンク・
   * 利用条件のお願いの注意文 (`KMONI_NOTE`) は窓に出す (注意文は枠の title にも入れる)
   *
   * - 止まっている (自動で読まない端末・人が止めた) ときは、図の真ん中に ▶ を出す。押したらフォーカスを図へ移す (▶ は消えるため)。
   *   止めるのは窓の ⏸ (枠に常に置くと、小さな図を覆うため)
   * - 続けて読めていないときは、図の右上に注意の三角を出し、図のボタンの名前にも足す
   * - 隠すボタン (`onhide`) は、置く側が渡したときだけ出す (緊急地震速報が出ている間は隠せない)。隠した後のフォーカスは置く側が移す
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
  let openEl = $state<HTMLButtonElement>();

  const label = $derived(
    feed.failing
      ? "強震モニタを開く (防災科研から新しい画像を読めていません)"
      : "強震モニタを開く",
  );
</script>

<div
  class="kmoni-mini"
  role="group"
  aria-label="小さな強震モニタ"
  data-testid="kmoni-mini"
>
  <button
    bind:this={openEl}
    type="button"
    class="open"
    aria-haspopup="dialog"
    aria-label={label}
    title={`${label}。${KMONI_NOTE}`}
    onclick={onopen}
  >
    <KmoniFigure shown={feed.shown} testid="kmoni-mini" />
  </button>
  {#if feed.failing}
    <!-- 続けて読めていない (止まった端末では、読み直しもやめている)。詳しくは窓に出す。名前は図のボタンに足してある -->
    <span class="fail" aria-hidden="true" data-testid="kmoni-mini-fail"
      ><Icon icon={TriangleAlert} size={0.875} /></span
    >
  {/if}
  {#if !feed.playing}
    <button
      type="button"
      class="play"
      aria-label="1 秒ごとに再読み込み"
      title="1 秒ごとに再読み込み"
      onclick={() => {
        feed.playing = true;
        openEl?.focus();
      }}
      data-testid="kmoni-mini-play"><Icon icon={Play} size={1} /></button
    >
  {/if}
  <div class="foot">
    <span
      class="credit"
      title="出典：防災科学技術研究所 強震モニタ・長周期地震動モニタ (K-NET・KiK-net)"
      >防災科研 強震モニタ</span
    >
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
   * 塗りは図だけで、枠は塗らない。出るときは透明度と transform だけで少し下から出る。
   * 中の丸 (▶・注意) は平ら (浮いたものの上に、さらに浮いたものを重ねない)。画像の上でも縁が分かるよう線を引く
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
    border-radius: 0;
    background: none;
    cursor: pointer;
    transition: scale var(--so-duration) var(--so-ease);
  }
  .open:active,
  .play:active {
    scale: 0.97;
  }
  .play {
    position: absolute;
    /* 図の真ん中 (図の幅は枠の幅から内側の余白を引いたもの) */
    top: calc(
      var(--so-space-1) + (var(--kmoni-mini-w, 9rem) - 2 * var(--so-space-1)) *
        200 / 352
    );
    left: 50%;
    display: grid;
    place-items: center;
    width: 2.75rem;
    height: 2.75rem;
    margin: 0;
    padding: 0;
    border: 1px solid var(--so-line-strong);
    border-radius: var(--so-radius-full);
    background: var(--so-float);
    color: var(--so-fg);
    translate: -50% -50%;
    transition: scale var(--so-duration) var(--so-ease);
  }
  /* 読めていない印。図の右上の角に、平らな丸で重ねる (押せない。押すのは図) */
  .fail {
    position: absolute;
    top: calc(2 * var(--so-space-1));
    right: calc(2 * var(--so-space-1));
    display: grid;
    place-items: center;
    width: 1.5rem;
    height: 1.5rem;
    border: 1px solid var(--so-line-strong);
    border-radius: var(--so-radius-full);
    background: var(--so-float);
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
    font-size: var(--so-text-2xs);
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
  /*
   * × は小さいので、押せる所だけ指の大きさ (44px 四方) まで広げる (見た目は変えない)。
   * 上の図には食い込ませず、右と下 (枠の外) と左へ広げる
   */
  .hide::after {
    content: "";
    position: absolute;
    inset: 0 -0.75rem -1.5rem -0.75rem;
  }
  @media (hover: hover) {
    .hide:hover {
      color: var(--so-fg);
    }
  }
</style>
