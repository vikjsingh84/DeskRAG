<script lang="ts">
  import { X } from '@lucide/svelte';
  import { app } from '../state/app.svelte';
  import Panel from './Panel.svelte';
  import RoleSwitcher from './RoleSwitcher.svelte';
  import KnowledgeBase from './KnowledgeBase.svelte';
  import UrlImportPanel from './UrlImportPanel.svelte';
</script>

{#if app.sidebarOpen}
  <button
    type="button"
    class="fixed inset-0 z-30 bg-slate-900/40 lg:hidden"
    aria-label="Close knowledge base"
    onclick={() => (app.sidebarOpen = false)}
  ></button>
{/if}

<aside
  class="scroll-thin fixed inset-y-0 left-0 z-40 flex w-80 shrink-0 flex-col overflow-y-auto border-r border-slate-200 bg-white transition-transform
    lg:static lg:z-auto lg:translate-x-0 {app.sidebarOpen ? 'translate-x-0 shadow-xl' : '-translate-x-full'}"
>
  <div class="flex items-center justify-between border-b border-slate-200 px-4 py-3 lg:hidden">
    <span class="text-sm font-semibold">Knowledge base</span>
    <button type="button" class="rounded p-1 hover:bg-slate-100" aria-label="Close" onclick={() => (app.sidebarOpen = false)}>
      <X class="size-4" />
    </button>
  </div>

  <Panel title="Active role">
    <RoleSwitcher />
  </Panel>

  <Panel title="Knowledge base">
    {#snippet aside()}
      {#if app.documents}
        <span class="rounded-full bg-slate-100 px-2 py-0.5 text-[11px] font-medium text-slate-600 tabular-nums">
          {app.documents.accessibleCount} / {app.documents.totalCount} accessible
        </span>
      {/if}
    {/snippet}
    <KnowledgeBase />
  </Panel>

  <Panel title="Add a page from a URL">
    <UrlImportPanel />
  </Panel>
</aside>
