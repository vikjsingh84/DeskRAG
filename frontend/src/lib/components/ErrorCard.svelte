<script lang="ts">
  import { RotateCcw, ShieldX } from '@lucide/svelte';
  import { app, type ChatMessage } from '../state/app.svelte';

  let { message }: { message: Extract<ChatMessage, { kind: 'error' }> } = $props();

  const p = $derived(message.problem);
</script>

<div class="rounded-xl border border-rose-200 bg-white shadow-xs" role="alert">
  <div class="flex items-start gap-3 px-4 py-3">
    <span class="grid size-8 shrink-0 place-items-center rounded-lg bg-rose-50 text-rose-600"><ShieldX class="size-4" /></span>
    <div class="min-w-0 space-y-1">
      <h3 class="text-sm font-semibold text-slate-900">{p.title}</h3>
      {#if p.detail}<p class="text-xs text-slate-600">{p.detail}</p>{/if}
      {#if p.code || p.traceId}<p class="font-mono text-[10.5px] text-slate-400 select-all">{[p.code, p.status ? `HTTP ${p.status}` : null, p.traceId ? `trace ${p.traceId}` : null].filter(Boolean).join(" · ")}</p>{/if}
    </div>
  </div>
  <div class="flex flex-wrap gap-2 border-t border-slate-100 px-4 py-2.5">
    <button type="button" class="inline-flex items-center gap-1.5 rounded-lg px-2.5 py-1.5 text-xs font-medium text-slate-700 ring-1 ring-slate-200 ring-inset hover:bg-slate-50" onclick={() => app.retry(message.id)}>
      <RotateCcw class="size-3.5" /> Retry
    </button>
  </div>
</div>
