<script lang="ts">
  import { jstSeconds } from "#lib/format.ts";
  import type { KmoniShot } from "#lib/kmoni-feed.svelte.ts";
  import { KMONI_BASE_MAP, KMONI_SCALE, KMONI_SIZE } from "#lib/kmoni.ts";

  /**
   * 強震モニタの図。公式のページと同じく、背景の地図・揺れの画像・凡例の 3 枚を同じ大きさで重ねる
   * (「強震モニタ」の窓と地図の左下の小さな枠が使う。docs/ui.md の「強震モニタ」)。
   * どれも見る人のブラウザが防災科研から直接読み、色は読まない (canvas に描かない)。縮めるだけで、画像は変えない。
   * 揺れの画像は、先に読み終えた 1 枚 (`shown`) だけを出す。幅は置く側が決め、高さは画像の縦横の比 (352 × 400) で決まる
   */
  let {
    shown,
    testid,
  }: {
    shown: KmoniShot | null;
    /** `<testid>-figure` と `<testid>-shindo` (揺れの画像) */
    testid: string;
  } = $props();
</script>

<!-- 重ねる 1 枚 (3 枚とも同じ大きさ。参照元は付けない) -->
{#snippet layer(src: string, alt: string, id?: string)}
  <img
    {src}
    {alt}
    width={KMONI_SIZE.width}
    height={KMONI_SIZE.height}
    referrerpolicy="no-referrer"
    draggable="false"
    data-testid={id}
  />
{/snippet}

<div class="figure" data-testid="{testid}-figure">
  {@render layer(KMONI_BASE_MAP, "")}
  {#if shown}
    {@render layer(
      shown.url,
      `地表のリアルタイム震度 (${jstSeconds(shown.at)})`,
      `${testid}-shindo`,
    )}
  {/if}
  {@render layer(KMONI_SCALE, "凡例 (リアルタイム震度の色)")}
</div>

<style>
  .figure {
    position: relative;
    width: 100%;
    aspect-ratio: 352 / 400;
  }
  .figure img {
    position: absolute;
    inset: 0;
    width: 100%;
    height: 100%;
    user-select: none;
  }
</style>
