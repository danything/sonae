<script lang="ts">
  // 一覧の列 (+page.svelte の list-col の写し。選んだときの詳しい内容は描かない)。golden の html.ts が svelte/server で描く
  import CalendarDays from "~icons/lucide/calendar-days";
  import Info from "~icons/lucide/info";
  import TriangleAlert from "~icons/lucide/triangle-alert";

  import Calendar from "../../../src/lib/components/Calendar.svelte";
  import Icon from "../../../src/lib/components/Icon.svelte";
  import Menu from "../../../src/lib/components/Menu.svelte";
  import SearchField from "../../../src/lib/components/SearchField.svelte";
  import TsunamiSummary from "../../../src/lib/components/TsunamiSummary.svelte";
  import WarningLevel from "../../../src/lib/components/WarningLevel.svelte";
  import {
    eewMaxIntLine,
    jst,
    jstClock,
    kindText,
    placeName,
  } from "../../../src/lib/format.ts";
  import { isUrgentAdvisory } from "../../../src/lib/model.ts";
  import { NOTICE, SHORT_CREDIT } from "../../../src/lib/notice.ts";
  import {
    dayLabel,
    KIND_LABEL,
    KINDS,
    OFFICE_PREFIX,
  } from "../../../src/lib/view.ts";
  import type { listInputs } from "./list-lib.ts";
  import RowItem from "./RowItem.svelte";

  let {
    l,
    counts,
  }: {
    l: ReturnType<typeof listInputs>;
    counts: Record<string, number>;
  } = $props();
  const only = l.client.only;
  const query = l.client.find;
  const hasPinned = $derived(
    l.pinnedEews.length +
      l.pinnedTsunamis.length +
      l.specialOffices.length +
      l.otherTsunamis.length +
      l.volcanoAlerts.length +
      l.advisories.length >
      0,
  );
</script>

{#snippet kindChips(where: string)}
  <div class="chips {where}" role="group" aria-label="出す種類">
    <button
      type="button"
      class="chip"
      aria-pressed={only === null}
      data-testid="filter-all"
    >
      すべて <span class="num">{counts.all}</span>
    </button>
    {#each KINDS as k (k)}
      <button
        type="button"
        class="chip"
        aria-pressed={only === k}
        data-testid="filter-{k}"
      >
        {KIND_LABEL[k]} <span class="num">{counts[k]}</span>
      </button>
    {/each}
  </div>
{/snippet}

{#snippet pinnedNotices()}
  <div class="alerts-in-list stack" data-testid="pinned">
    {#each l.pinnedEews as e (e.eventId)}
      <!-- 出ている緊急地震速報。自動で開く詳しい内容から離れても、一覧から移れるように置く -->
      <a
        class="notice warning notice-link"
        href={l.hrefOf("eew", e.eventId)}
        data-testid="pinned-eew"
      >
        <Icon icon={TriangleAlert} />
        <div>
          <p class="bold">
            {e.kind === "warning"
              ? "緊急地震速報 (警報)"
              : "緊急地震速報 (予報)"}
          </p>
          <p class="small muted">{jstClock(e.issuedAt)} 発表</p>
          <p class="small">
            {[
              placeName(e.hypocenter),
              eewMaxIntLine(e),
              e.kind === "warning" ? e.warnAreas.join("、") : "",
            ]
              .filter(Boolean)
              .join("・")}
          </p>
        </div>
      </a>
    {/each}
    {#each l.pinnedTsunamis as t (t.id)}
      <TsunamiSummary tsunami={t} href={l.hrefOf("tsunami", t.id)} />
    {/each}
    {#each l.specialOffices as o (o.office.code)}
      <!-- 気象の特別警報 (レベル 5) -->
      <a
        class="notice warning notice-link"
        href={l.hrefOf("weather", `${OFFICE_PREFIX}${o.office.code}`)}
        data-testid="special-warning"
      >
        <Icon icon={TriangleAlert} />
        <div>
          <p class="bold">{o.office.name}に特別警報</p>
          <p class="small muted">{jst(o.reportedAt)} 更新</p>
          <p class="special-kinds">
            {#each o.kinds.filter((k) => k.level === 5) as k (k.code)}
              <WarningLevel level={5} label={kindText(k.name)} />
            {/each}
          </p>
          <p class="small">
            {o.kinds
              .filter((k) => k.level === 5)
              .flatMap((k) => k.areas.map((a) => a.name))
              .filter((n, i, all) => all.indexOf(n) === i)
              .join("、")}
          </p>
        </div>
      </a>
    {/each}
    {#each l.otherTsunamis as t (t.id)}
      <TsunamiSummary tsunami={t} href={l.hrefOf("tsunami", t.id)} />
    {/each}
    {#each l.volcanoAlerts as x (x.id)}
      <a class="notice warning notice-link" href={l.hrefOf("volcano", x.id)}>
        <Icon icon={TriangleAlert} />
        <div>
          <p class="bold">
            {x.code === "VFVO56"
              ? `噴火速報 ${x.volcanoes.map((a) => a.name).join("・")}`
              : x.title}
          </p>
          <p class="small muted">{jst(x.reportedAt)} 発表</p>
          <p class="small">{x.headline}</p>
        </div>
      </a>
    {/each}
    {#each l.advisories as a (a.id)}
      <a
        class="notice notice-link"
        class:warning={isUrgentAdvisory(a)}
        class:info={!isUrgentAdvisory(a)}
        href={l.hrefOf("info", a.id)}
      >
        <Icon icon={isUrgentAdvisory(a) ? TriangleAlert : Info} />
        <div>
          <p class="bold">{a.title}</p>
          <p class="small muted">{jst(a.reportedAt)} 発表</p>
          <p class="small">{a.headline}</p>
        </div>
      </a>
    {/each}
  </div>
{/snippet}

<div class="list-col">
  <div class="list-bar" role="toolbar" aria-label="出す種類と日付">
    {@render kindChips("bar")}
    <Menu align="end" nav class="cal-menu">
      {#snippet trigger(props)}
        <button
          {...props}
          type="button"
          class="ghost icon small"
          aria-label="日付で移る"
          title="日付で移る"
          data-testid="calendar-open"
        >
          <Icon icon={CalendarDays} />
        </button>
      {/snippet}
      <Calendar
        marks={l.marks}
        today={l.today}
        pinned={l.pinnedDay}
        onpick={() => {}}
      />
    </Menu>
  </div>
  <section
    id="list"
    class="list-pane"
    aria-label={l.selected ? "詳しい内容" : "一覧"}
    tabindex="-1"
  >
    <div class="phone-search">
      <SearchField onplace={() => {}} />
    </div>

    {#if l.selected}
      <!-- 詳しい内容 (詳しい内容の組の golden) -->
    {:else}
      {#if hasPinned}
        {@render pinnedNotices()}
      {/if}

      <h1 class="visually-hidden">一覧</h1>
      {#each l.groups as g (g.day)}
        <h2 class="day-head" id="day-{g.day}">
          <span class="day-head-chip">{dayLabel(g.day)}</span>
        </h2>
        <ol class="item-list">
          {#each g.rows as r (r.key)}
            <RowItem {r} />
          {/each}
        </ol>
      {:else}
        <div class="empty-state">
          {#if query.trim() !== "" || only !== null}
            <p class="bold">当てはまるものはありません</p>
          {:else}
            <p class="bold">まだ情報を受けていません</p>
            <p class="small muted">
              受けると、ここに新しい順で並びます。受信に問題があるときは、ヘッダー
              (スマホの形は下の操作の 1 行) に注意の印が出ます。
            </p>
          {/if}
        </div>
      {/each}
    {/if}

    <!-- 注意文と短い出典 (docs/design.md の 5 章)。どちらの形も一覧のいちばん下。出典の全文は「出典と注意」の窓 -->
    <footer class="foot tiny muted">
      <p>{NOTICE}</p>
      <p>
        {SHORT_CREDIT}。全文は<a href={l.aboutHref} data-testid="foot-credits"
          >「出典と注意」</a
        >にあります。
      </p>
    </footer>
  </section>
</div>
