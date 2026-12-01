<script lang="ts">
  import TriangleAlert from "~icons/lucide/triangle-alert";

  import Icon from "#lib/components/Icon.svelte";
  import {
    depthText,
    EEW_DRILL_NOTE,
    eewMaxIntText,
    eewSourceLine,
    jstClock,
    jstFull,
    magnitudeText,
    placeName,
    predictedGroups,
    SOURCE_LABEL,
    STATUS_LABEL,
  } from "#lib/format.ts";
  import type { Eew } from "#lib/model.ts";
  import {
    AXIS_EEW_NOTICE,
    EEW_INT_NOTE,
    EEW_JMA_URL,
    EEW_NOTICE,
  } from "#lib/notice.ts";

  /**
   * 緊急地震速報の詳しい内容。最大予測震度と地域ごとの予測震度は、気象庁が電文に載せた値をそのまま出す
   * (docs/design.md の 5 章。±1 程度の誤差があることを添える)。到達予測時刻は出さない。
   *
   * いま出ているもの (`active`。訓練・試験を除き、最後の報から 3 分の間。`#lib/eew.ts`) は、先頭の箱に出す (docs/ui.md の「自動で開く」)。
   * 警報は状態の赤で塗り「強い揺れに警戒」と警報の地域、予報は震源と M、どちらも最大予測震度と地域ごとの予測震度、
   * 取消は取り消されたこと。
   * 箱は `role="alert"` で、続報で中身が変わるたびに読み上げソフトにも伝わる。「強震モニタ」の窓を開くボタン (`onkmoni`) もここ
   */
  let {
    e,
    active = false,
    onkmoni,
  }: { e: Eew; active?: boolean; onkmoni?: () => void } = $props();
  const title = $derived(
    e.cancelled
      ? "緊急地震速報 (取消)"
      : e.kind === "warning"
        ? "緊急地震速報 (警報)"
        : "緊急地震速報 (予報)",
  );
  const tone = $derived(
    e.cancelled ? "cancelled" : e.kind === "warning" ? "warning" : "forecast",
  );
  // 訓練・試験は先頭に大きく出すので、ここには並べない (1 つの意味に印は 1 つ)
  const facts = $derived(
    [
      `${jstFull(e.issuedAt)} 発表`,
      `第 ${e.serial} 報${e.final ? " (最終報)" : ""}`,
      e.sources.map((s) => SOURCE_LABEL[s]).join("、"),
    ].filter(Boolean),
  );
  const sourceLine = $derived(eewSourceLine(e));
  const maxText = $derived(eewMaxIntText(e));
  const groups = $derived(predictedGroups(e.areaInts ?? []));
  const predicted = $derived(maxText !== "" || groups.length > 0);
</script>

{#snippet predictedList()}
  <ul class="predicted" data-testid="eew-predicted">
    {#each groups as g (g.text)}
      <li><span class="label">{g.text}</span>{g.names.join("、")}</li>
    {/each}
  </ul>
{/snippet}

<div class="detail stack">
  {#if e.status !== "normal"}
    <!--
      訓練・試験。一覧と地図に出さないとき (SONAE_TRAINING がオフ) も、?e= のリンクでは開くので、
      本物と取り違えないよう、先頭に大きく出す (docs/design.md の 2.2・docs/ui.md の「URL」)
    -->
    <div class="notice drill" data-testid="eew-drill">
      <Icon icon={TriangleAlert} size={1.5} />
      <div>
        <p class="drill-label">{STATUS_LABEL[e.status]}</p>
        <p class="small">{EEW_DRILL_NOTE[e.status]}</p>
      </div>
    </div>
  {/if}
  {#if active}
    <section
      class="eew-now {tone}"
      role="alert"
      aria-live="assertive"
      data-testid="eew-now"
    >
      <h1 class="now-title" id="detail-title">
        {#if e.cancelled}
          緊急地震速報は取り消されました
        {:else if e.kind === "warning"}
          緊急地震速報 (警報) 強い揺れに警戒
        {:else}
          緊急地震速報 (予報)
        {/if}
      </h1>
      {#if !e.cancelled}
        {#if maxText}
          <p class="max" data-testid="eew-max">
            <span class="label">最大予測震度</span>{maxText}
          </p>
        {/if}
        {#if e.kind === "warning" && e.warnAreas.length > 0}
          <p class="areas">
            <span class="label">警報の地域</span>
            {e.warnAreas.join("、")}
          </p>
        {/if}
        {#if groups.length > 0}
          {@render predictedList()}
        {/if}
        {#if sourceLine || e.assumed}
          <p class="small">
            {sourceLine}
            {#if e.assumed}
              <span class="tag">仮定震源 (震源は目安。M と深さは不明)</span>
            {/if}
          </p>
        {/if}
      {/if}
      <p class="tiny">
        第 {e.serial} 報{e.final ? " (最終報)" : ""}・{jstClock(e.issuedAt)} 発表・{e.sources
          .map((s) => SOURCE_LABEL[s])
          .join("、")}
      </p>
      {#if !e.cancelled}
        <!-- 揺れの広がりは、防災科研のリアルタイム震度の画像をそのまま出す「強震モニタ」の窓で見てもらう (docs/design.md 1 章) -->
        {#if onkmoni}
          <p class="small">
            <button
              type="button"
              class="kmoni"
              aria-haspopup="dialog"
              onclick={onkmoni}
              data-testid="eew-kmoni">強震モニタを開く</button
            >
          </p>
        {/if}
      {/if}
    </section>
  {:else}
    <header>
      <h1 id="detail-title">{title}</h1>
      <p class="small muted">{facts.join("・")}</p>
    </header>
  {/if}
  <dl class="facts">
    <dt>震源</dt>
    <dd>
      {placeName(e.hypocenter)}{e.assumed ? " (仮定震源。震源は目安)" : ""}
    </dd>
    <dt>M</dt>
    <dd>{magnitudeText(e)}</dd>
    <dt>深さ</dt>
    <dd>{depthText(e.hypocenter)}</dd>
    <dt>最大予測震度</dt>
    <dd data-testid="eew-fact-max">{maxText || "—"}</dd>
    <dt>警報の地域</dt>
    <dd>{e.warnAreas.length > 0 ? e.warnAreas.join("、") : "—"}</dd>
    {#if !active && groups.length > 0}
      <dt>予測震度</dt>
      <dd>{@render predictedList()}</dd>
    {/if}
    {#if active}
      <dt>発表</dt>
      <dd>{facts.join("・")}</dd>
    {/if}
  </dl>
  {#if predicted}
    <p class="small muted" data-testid="eew-int-note">
      {EEW_INT_NOTE} (<a
        href={EEW_JMA_URL}
        target="_blank"
        rel="noopener noreferrer">気象庁の説明</a
      >)
    </p>
  {/if}
  <p class="small muted">{EEW_NOTICE}</p>
  {#if e.sources.includes("axis")}
    <!-- AXIS から受けた速報には、AXIS が実験のためのサービスであることを添える (docs/design.md の 5 章) -->
    <p class="small muted" data-testid="eew-axis-notice">{AXIS_EEW_NOTICE}</p>
  {/if}
</div>

<style>
  /*
   * 訓練・試験の印。ページの中の通知と同じ淡い面で、地は塗らない (状態の赤は本物の警報だけ)。
   * 注意の色のアイコンと、詳しい内容の見出しより大きい字で、本物と取り違えないようにする
   */
  .drill {
    align-items: center;
  }
  .drill > :global(svg) {
    color: var(--so-warn-text);
  }
  .drill p {
    margin: 0;
  }
  .drill-label {
    color: var(--so-warn-text);
    font-size: var(--so-text-xl);
    font-weight: var(--so-weight-bold);
    line-height: 1.2;
  }
  /*
   * いま出ている緊急地震速報の箱。警報だけは状態の赤で塗る (docs/design.md の 6.2。どこを見ていても一目で分かるように)。
   * 予報と取消は塗らず、淡い面に注意の色の見出し (ページの中の通知と同じ)
   */
  .eew-now {
    padding: var(--so-space-3) var(--so-space-4);
    border-radius: var(--so-item-radius);
    /* 出るときに一度だけ、上から滑り込む (transform と opacity だけ) */
    animation: enter var(--so-duration-enter) var(--so-ease-spring) both;
  }
  .eew-now p {
    margin: 0 0 var(--so-space-1);
    color: inherit;
  }
  .eew-now p:last-child {
    margin-bottom: 0;
  }
  .eew-now .tag {
    color: inherit;
  }
  .warning {
    background: var(--so-rec);
    color: #fff;
  }
  .forecast,
  .cancelled {
    background: var(--so-subtle);
    color: var(--so-fg);
  }
  .forecast .now-title {
    color: var(--so-warn-text);
  }
  .now-title {
    margin: 0 0 var(--so-space-1);
    color: inherit;
    font-size: var(--so-text-lg);
    font-weight: var(--so-weight-bold);
  }
  /* 警報は、決めた回数だけ脈打って止まる (常時は回さない。動きを減らす設定では止まる) */
  .warning .now-title {
    --so-pulse-opacity: 0.55;
    --so-pulse-scale: 1.01;
    animation: var(--so-pulse);
  }
  /* 最大予測震度は、警報の地域と同じ太さで、少し大きく */
  .max {
    font-size: var(--so-text-lg);
    font-weight: var(--so-weight-bold);
  }
  /*
   * 地域ごとの予測震度。範囲ごとに 1 行 (印を付けない並び)。Blades の ul・li の字の色と印を、
   * 箱の字の色 (警報の赤の上は白) と印なしで打ち消す
   */
  .predicted {
    margin: 0 0 var(--so-space-1);
    padding: 0;
    color: inherit;
    font-size: var(--so-text-sm);
  }
  .predicted li {
    list-style: none;
  }
  /* 範囲の名前 (「震度5弱から5強程度」) は途中で折り返さない */
  .predicted .label {
    white-space: nowrap;
  }
  .predicted:last-child {
    margin-bottom: 0;
  }
  .predicted li + li {
    margin-top: var(--so-space-1);
  }
  .areas {
    font-size: var(--so-text-base);
    font-weight: var(--so-weight-bold);
  }
  .label {
    margin-right: var(--so-space-2);
    font-size: var(--so-text-xs);
    font-weight: var(--so-weight);
    opacity: 0.85;
  }
  /* 窓を開くボタンだが、箱の字の色 (警報は状態の赤の上の字) のまま、下線のリンクの姿で置く */
  .kmoni {
    display: inline;
    padding: 0;
    border: 0;
    background: none;
    box-shadow: none;
    color: inherit;
    font-size: inherit;
    cursor: pointer;
    font-weight: var(--so-weight-bold);
    text-decoration: underline;
    text-underline-offset: 0.2em;
  }
  .facts {
    display: grid;
    grid-template-columns: auto 1fr;
    gap: var(--so-space-2) var(--so-space-4);
    margin: 0;
  }
  .facts dt {
    color: var(--so-muted);
    font-size: var(--so-text-sm);
    font-weight: var(--so-weight);
  }
  .facts dd {
    margin: 0;
  }
  @keyframes enter {
    from {
      opacity: 0;
      transform: translateY(-0.5rem);
    }
  }
</style>
