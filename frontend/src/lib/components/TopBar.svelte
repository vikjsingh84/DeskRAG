<script lang="ts">
  import { Menu, PanelRightClose, PanelRightOpen } from '@lucide/svelte';
  import { app } from '../state/app.svelte';
  import RoleSwitcher from './RoleSwitcher.svelte';
</script>

<header class="z-30 flex h-14 shrink-0 items-center gap-3 bg-slate-900 px-3 text-white sm:px-4">
  <button
    type="button"
    class="rounded-md p-1.5 text-slate-300 hover:bg-slate-800 hover:text-white lg:hidden"
    aria-label="Open knowledge base"
    onclick={() => {
      app.sidebarOpen = !app.sidebarOpen;
      if (app.sidebarOpen) void app.refreshDocuments();
    }}
  >
    <Menu class="size-5" />
  </button>

  <div class="flex items-center gap-2">
    <img src="/favicon.svg" alt="" class="size-7" />
    <span class="text-[15px] font-semibold tracking-tight">DeskRAG</span>
    <span class="hidden rounded bg-slate-800 px-1.5 py-0.5 text-[10px] font-medium tracking-wide text-slate-400 md:inline">
      {app.productName} Support
    </span>
  </div>

  <div class="ml-auto flex items-center gap-2 sm:gap-3">
    <div class="lg:hidden"><RoleSwitcher variant="compact" /></div>

    <button
      type="button"
      class="rounded-md p-1.5 text-slate-300 hover:bg-slate-800 hover:text-white"
      aria-label={app.inspectorOpen ? 'Hide Source Inspector' : 'Show Source Inspector'}
      title={app.inspectorOpen ? 'Hide Source Inspector' : 'Show Source Inspector'}
      onclick={() => (app.inspectorOpen = !app.inspectorOpen)}
    >
      {#if app.inspectorOpen}<PanelRightClose class="size-5" />{:else}<PanelRightOpen class="size-5" />{/if}
    </button>
  </div>
</header>
