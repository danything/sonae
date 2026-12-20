<script lang="ts">
  // 住んでいる地域が暴風域に入る確率の節 (TyphoonSection.svelte の後ろの節の写し。読み込んだ後の形を props で受ける)。
  // 写しの中身は src/lib/components/detail/TyphoonSection.svelte から機械的に切り出したもの
  import { jst } from "../../../src/lib/format.ts";
  import type {
    TyphoonProbability,
    WeatherInfo,
  } from "../../../src/lib/model.ts";
  import { homeProbability } from "../../../src/lib/typhoon-prob.ts";

  let {
    w,
    home,
    prob,
    area,
  }: {
    w: WeatherInfo;
    home: { name: string } | null;
    prob: TyphoonProbability | null;
    area: string | null;
  } = $props();
  const fcs = $derived(w.typhoonForecasts ?? []);
  const loaded = true;
  const failed = false;
  const mine = $derived(
    prob && area && home ? homeProbability(prob, area, home.name) : null,
  );
  const span = (from: string, to: string) =>
    `${jst(from)}〜${jst(to).slice(-5)}`;
</script>

{#if w.status === "normal" && !w.cancelled && fcs.length > 0}
  <section data-testid="typhoon-probability">
    <h2>住んでいる地域が暴風域に入る確率</h2>
    {#if !home}
      <p class="small muted">
        「通知」で住んでいる地域を選ぶと、その地域が暴風域に入る確率を出します。
      </p>
    {:else if failed && !prob}
      <p class="small muted">
        暴風域に入る確率を読み込めませんでした。10 分後に再試行します。
      </p>
    {:else if loaded && !prob}
      <p class="small muted">
        この台風の暴風域に入る確率は、まだ受けていません。
      </p>
    {:else if prob && mine}
      <p class="small">
        {mine.name}
        <span class="muted">({jst(prob.reportedAt)} 発表)</span>
      </p>
      {#if mine.zero}
        <p class="small">120 時間先まで、どの時間帯も 0% です。</p>
      {:else}
        <table class="small">
          <thead>
            <tr><th>期間</th><th class="num">確率</th></tr>
          </thead>
          <tbody>
            {#each mine.days as d (d.hours)}
              <tr>
                <td
                  >{d.hours} 時間先まで
                  <span class="muted">({jst(d.until)})</span></td
                >
                <td class="num">{d.p}%</td>
              </tr>
            {/each}
          </tbody>
        </table>
        <table class="small">
          <thead>
            <tr><th>3 時間ごと</th><th class="num">確率</th></tr>
          </thead>
          <tbody>
            {#each mine.steps as s (s.from)}
              <tr>
                <td>{span(s.from, s.to)}</td>
                <td class="num">{s.p}%</td>
              </tr>
            {/each}
          </tbody>
        </table>
        <p class="tiny muted">ここに無い時間帯は 0% です。</p>
      {/if}
      <p class="tiny muted">
        出典：気象庁
        (台風の暴風域に入る確率)。この確率では通知しません。暴風の警報は、気象警報・注意報で通知します。
      </p>
    {/if}
  </section>
{/if}
