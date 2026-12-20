<script lang="ts">
  // 選んだものの詳しい内容 (+page.svelte の `{#if v.selected}` の中の写し)。golden の html.ts が svelte/server で描く
  import AdvisoryDetail from "../../../src/lib/components/detail/AdvisoryDetail.svelte";
  import DetailBar from "../../../src/lib/components/detail/DetailBar.svelte";
  import EewDetail from "../../../src/lib/components/detail/EewDetail.svelte";
  import ForeignDetail from "../../../src/lib/components/detail/ForeignDetail.svelte";
  import OutlookSection from "../../../src/lib/components/detail/OutlookSection.svelte";
  import QuakeDetail from "../../../src/lib/components/detail/QuakeDetail.svelte";
  import TsunamiDetail from "../../../src/lib/components/detail/TsunamiDetail.svelte";
  import VolcanoDetail from "../../../src/lib/components/detail/VolcanoDetail.svelte";
  import WarningDetail from "../../../src/lib/components/detail/WarningDetail.svelte";
  import WeatherDetail from "../../../src/lib/components/detail/WeatherDetail.svelte";
  import { jstFull } from "../../../src/lib/format.ts";
  import type { DetailProps } from "./detail-lib.ts";

  let { d }: { d: DetailProps } = $props();
  const {
    selQuake,
    selLongPeriod,
    selTsunami,
    selEew,
    selEewLive,
    selVolcano,
    selForeign,
    selInfo,
    selOffice,
    selOutlooks,
    selWeather,
    selLifted,
  } = $derived(d);
  const live = $derived({ now: d.now });
  const alerter = { prefs: { home: null as { ichiji: string } | null } };
</script>

{#if d.selected}
  <DetailBar backHref={d.backHref} onmap={() => {}} />
  {#if selQuake}
    <QuakeDetail q={selQuake} lp={selLongPeriod} unplaced={undefined} />
  {:else if selTsunami}
    <TsunamiDetail t={selTsunami} now={live.now} />
  {:else if selEew}
    <EewDetail e={selEew} active={selEewLive} onkmoni={() => {}} />
  {:else if selVolcano}
    <VolcanoDetail v={selVolcano} />
  {:else if selForeign}
    <ForeignDetail q={selForeign} />
  {:else if selInfo}
    <AdvisoryDetail a={selInfo} />
  {:else if selOffice}
    <WarningDetail
      o={selOffice}
      outlooks={selOutlooks}
      now={live.now}
      home={alerter.prefs.home?.ichiji ?? null}
    />
  {:else if selWeather}
    <WeatherDetail w={selWeather} now={live.now} />
  {:else if selOutlooks.length > 0}
    <!-- 警報・注意報の出ていない府県予報区も、早期注意情報があれば出す (住んでいる地域の 1 行から開く) -->
    <div class="detail stack">
      <header>
        <h1 id="detail-title">
          {selOutlooks[0]?.office.name}の警報級の可能性
        </h1>
        <p class="small muted">
          {selLifted
            ? `警報・注意報は ${jstFull(selLifted.reportedAt)} に解除されました`
            : "いま出ている警報・注意報はありません"}
        </p>
      </header>
      <OutlookSection
        outlooks={selOutlooks}
        now={live.now}
        home={alerter.prefs.home?.ichiji ?? null}
      />
    </div>
  {:else if selLifted}
    <div class="empty-state" data-testid="office-lifted">
      <p class="bold">
        {selLifted.office.name}の警報・注意報は解除されました
      </p>
      <p class="small muted">
        {jstFull(selLifted.reportedAt)} 発表。いま出ている警報・注意報はありません。一覧から選んでください。
      </p>
    </div>
  {:else}
    <div class="empty-state">
      <p class="bold">この情報はありません</p>
      <p class="small muted">
        保存していないか、取り消されたものです。一覧から選んでください。
      </p>
    </div>
  {/if}
{/if}
