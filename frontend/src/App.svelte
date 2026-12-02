<script lang="ts">
  import { onMount } from 'svelte';
  import { app } from './lib/state/app.svelte';
  import TopBar from './lib/components/TopBar.svelte';
  import Sidebar from './lib/components/Sidebar.svelte';
  import ChatPane from './lib/components/ChatPane.svelte';
  import SourceInspector from './lib/components/SourceInspector.svelte';
  import Toasts from './lib/components/Toasts.svelte';

  onMount(() => {
    app.inspectorOpen = window.matchMedia('(min-width: 1280px)').matches;
    void app.init();

    // Keep the knowledge base current (new pages, approvals from another tab) without a reload.
    const refresh = () => {
      if (document.visibilityState === 'visible') void app.refreshDocuments();
    };
    document.addEventListener('visibilitychange', refresh);
    const timer = window.setInterval(() => {
      if (app.isStaff) refresh();
    }, 60_000);
    return () => {
      document.removeEventListener('visibilitychange', refresh);
      window.clearInterval(timer);
    };
  });
</script>

<div class="flex h-dvh flex-col bg-slate-50">
  <TopBar />
  <div class="relative flex min-h-0 flex-1">
    <Sidebar />
    <main class="flex min-w-0 flex-1 flex-col">
      <ChatPane />
    </main>
    <SourceInspector />
  </div>
  <Toasts />
</div>
