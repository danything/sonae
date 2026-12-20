<script lang="ts">
  // スマホの形の dock (+page.svelte の dock の写し。開いたときの形だけ: 一覧のタブのチップ・命に関わるもの・選び方の案内)。
  // golden の html.ts が svelte/server で描く
  import TriangleAlert from "~icons/lucide/triangle-alert";

  import Icon from "../../../src/lib/components/Icon.svelte";
  import { KIND_LABEL, KINDS } from "../../../src/lib/view.ts";

  let {
    tab,
    counts,
    pin,
  }: {
    tab: string;
    counts: Record<string, number>;
    pin?: { href: string; label: string; red: boolean };
  } = $props();
</script>

{#snippet kindChips(where: string)}
  <div class="chips {where}" role="group" aria-label="出す種類">
    <button
      type="button"
      class="chip"
      aria-pressed={true}
      data-testid="filter-all"
    >
      すべて <span class="num">{counts.all}</span>
    </button>
    {#each KINDS as k (k)}
      <button
        type="button"
        class="chip"
        aria-pressed={false}
        data-testid="filter-{k}"
      >
        {KIND_LABEL[k]} <span class="num">{counts[k]}</span>
      </button>
    {/each}
  </div>
{/snippet}

<div class="dock" role="toolbar" aria-label="出す種類と、地図に出しているもの">
  {#if tab === "list"}
    {@render kindChips("scroll")}
  {:else if pin}
    <a
      class="dock-quake dock-selected"
      class:eew-warning={pin.red}
      class:eew-forecast={!pin.red}
      href={pin.href}
      data-testid="dock-pin"
    >
      <Icon icon={TriangleAlert} size={1} />
      <span class="truncate">{pin.label}</span>
    </a>
  {:else}
    <span class="dock-quake muted small" data-testid="dock-hint"
      >一覧から選ぶと、地図とここに出ます</span
    >
  {/if}
</div>
