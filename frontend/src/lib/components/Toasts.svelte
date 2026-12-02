<script lang="ts">
  import { CircleCheck, Info, TriangleExclamationPoint, X } from '@lucide/svelte';
  import { app } from '../state/app.svelte';
</script>

<div class="pointer-events-none fixed right-4 bottom-4 z-50 flex w-[min(24rem,calc(100vw-2rem))] flex-col gap-2" aria-live="polite">
  {#each app.toasts as toast (toast.id)}
    <div class="pointer-events-auto flex items-start gap-3 rounded-xl border border-slate-200 bg-white p-3.5 shadow-lg">
      {#if toast.tone === 'success'}
        <CircleCheck class="size-5 shrink-0 text-emerald-600" />
      {:else if toast.tone === 'error'}
        <TriangleExclamationPoint class="size-5 shrink-0 text-rose-600" />
      {:else}
        <Info class="size-5 shrink-0 text-sky-600" />
      {/if}
      <div class="min-w-0 flex-1">
        <p class="text-sm font-semibold text-slate-900">{toast.title}</p>
        {#if toast.body}<p class="mt-0.5 text-xs text-slate-600">{toast.body}</p>{/if}
      </div>
      <button type="button" class="rounded p-0.5 text-slate-400 hover:bg-slate-100 hover:text-slate-700" aria-label="Dismiss" onclick={() => app.dismissToast(toast.id)}>
        <X class="size-4" />
      </button>
    </div>
  {/each}
</div>
