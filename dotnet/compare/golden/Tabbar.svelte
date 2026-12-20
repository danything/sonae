<script lang="ts">
  // スマホの形の下のタブ (+page.svelte の tabbar の写し。開いたときの形: テーマは「端末に合わせる」・避難情報は無し)。
  // golden の html.ts が svelte/server で描く
  import Activity from "~icons/lucide/activity";
  import Bell from "~icons/lucide/bell";
  import Ellipsis from "~icons/lucide/ellipsis";
  import List from "~icons/lucide/list";
  import MapIcon from "~icons/lucide/map";

  import Icon from "../../../src/lib/components/Icon.svelte";
  import Menu from "../../../src/lib/components/Menu.svelte";

  let {
    tab,
    user,
    aboutHref,
  }: {
    tab: string;
    user: { subject: string; name: string } | null;
    aboutHref: string;
  } = $props();
  const THEMES = [
    { mode: "dark", label: "暗い" },
    { mode: "light", label: "明るい" },
    { mode: "system", label: "端末に合わせる" },
  ];
  const theme = "system";
</script>

<nav class="tabbar" aria-label="画面の切り替え">
  <button
    type="button"
    class="tab"
    aria-current={tab === "map" ? "page" : undefined}
    data-testid="tab-map"
  >
    <Icon icon={MapIcon} />
    <span>地図</span>
  </button>
  <button
    type="button"
    class="tab"
    aria-current={tab === "list" ? "page" : undefined}
    data-testid="tab-list"
  >
    <Icon icon={List} />
    <span>一覧</span>
  </button>
  {#if user}
    <button
      type="button"
      class="tab"
      aria-haspopup="dialog"
      data-testid="tab-push"
    >
      <Icon icon={Bell} />
      <span>通知</span>
    </button>
  {/if}
  <button
    type="button"
    class="tab"
    aria-haspopup="dialog"
    data-testid="tab-kmoni"
  >
    <Icon icon={Activity} />
    <span>強震モニタ</span>
  </button>
  <div class="tab-more">
    <Menu side="top" align="end" nav>
      {#snippet trigger(props)}
        <button {...props} type="button" class="tab" data-testid="tab-more">
          <Icon icon={Ellipsis} />
          <span>その他</span>
        </button>
      {/snippet}
      {#if user}<p class="menu-head">{user.name}</p>{/if}
      <a class="menu-item" href={aboutHref}>出典と注意</a>
      <div class="menu-gap"></div>
      <p class="menu-head">テーマ</p>
      {#each THEMES as t (t.mode)}
        <button type="button" class="menu-item" aria-pressed={theme === t.mode}
          >{t.label}</button
        >
      {/each}
      {#if user && user.subject !== "dev" && user.subject !== "trusted-network"}
        <div class="menu-gap"></div>
        <form method="POST" action="/auth/logout" class="menu-form">
          <button type="submit" class="menu-item" data-testid="logout"
            >ログアウト</button
          >
        </form>
      {/if}
    </Menu>
  </div>
</nav>
