<script lang="ts">
  // 一覧の 1 行 (+page.svelte の rowItem の写し)。golden の html.ts が svelte/server で描く
  import Grade from "../../../src/lib/components/Grade.svelte";
  import Intensity from "../../../src/lib/components/Intensity.svelte";
  import Row from "../../../src/lib/components/Row.svelte";
  import VolcanoLevel from "../../../src/lib/components/VolcanoLevel.svelte";
  import WarningLevel from "../../../src/lib/components/WarningLevel.svelte";
  import type { RowData } from "./view-lib.ts";

  let { r }: { r: RowData } = $props();
</script>

<!-- 状態のバッジは、あるときだけ渡す (空の入れ物が行の間隔を広げないよう) -->
{#snippet stateTags()}
  {#each r.states as s (s.label)}
    <span class="tag {s.tone}">{s.label}</span>
  {/each}
{/snippet}
<li>
  <Row
    href={r.href}
    current={r.current}
    time={r.time}
    title={r.title}
    meta={r.meta}
    tags={r.states.length > 0 ? stateTags : undefined}
  >
    {#snippet lead()}
      {#if r.quake}
        <Intensity int={r.quake.maxInt} />
      {:else if r.grade}
        <Grade grade={r.grade} />
      {:else if r.volcano}
        <VolcanoLevel level={r.volcano.level} label={r.volcano.label} />
      {:else if r.warning}
        <WarningLevel level={r.warning.level} label={r.warning.label} />
      {/if}
    {/snippet}
  </Row>
</li>
