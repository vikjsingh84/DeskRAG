<script lang="ts">
  import { Lock, Quote, X } from '@lucide/svelte';
  import { tierLabel } from '../labels';
  import { app } from '../state/app.svelte';
  import SourceCard from './SourceCard.svelte';

  const message = $derived(app.inspectedMessage);
  const answer = $derived(message?.answer ?? null);
</script>

{#if app.inspectorOpen}
  <button
    type="button"
    class="fixed inset-0 z-30 bg-slate-900/30 xl:hidden"
    aria-label="Close Source Inspector"
    onclick={() => (app.inspectorOpen = false)}
  ></button>
  <aside
    class="fixed inset-y-0 right-0 z-40 flex w-[min(26rem,100vw)] shrink-0 flex-col border-l border-slate-200 bg-white shadow-xl
      xl:static xl:z-auto xl:w-[26rem] xl:shadow-none"
    aria-label="Source Inspector"
  >
    <div class="flex h-11 shrink-0 items-center gap-2 border-b border-slate-200 px-4">
      <Quote class="size-4 text-slate-400" />
      <h2 class="text-sm font-semibold text-slate-900">Source Inspector</h2>
      <button type="button" class="ml-auto rounded p-1 text-slate-400 hover:bg-slate-100 hover:text-slate-700" aria-label="Close Source Inspector" onclick={() => (app.inspectorOpen = false)}>
        <X class="size-4" />
      </button>
    </div>

    <div class="scroll-thin min-h-0 flex-1 overflow-y-auto">
      {#if !message || !answer}
        <div class="px-6 py-12 text-center text-sm text-slate-500">
          <Quote class="mx-auto mb-3 size-8 text-slate-300" />
          Ask a question, then click any citation like
          <span class="mx-0.5 inline-flex h-[18px] min-w-[18px] items-center justify-center rounded bg-emerald-100 px-1 text-[10.5px] font-semibold text-emerald-800">1</span>
          to see the exact passage and where it comes from.
        </div>
      {:else}
        <div class="space-y-1 border-b border-slate-100 px-4 py-3">
          <p class="line-clamp-2 text-xs text-slate-500">“{message.question}”</p>
          <div class="flex flex-wrap items-center gap-x-3 gap-y-1 text-[11px] text-slate-500">
            {#if app.documents}
              <span class="inline-flex items-center gap-1">
                <Lock class="size-3" /> Scope: {app.documents.roleScope.map(tierLabel).join(' + ')}
              </span>
            {/if}
          </div>
        </div>

        <div class="space-y-2.5 p-4">
          {#if answer.citations.length > 0}
            <h3 class="text-[11px] font-semibold tracking-wider text-slate-500 uppercase">Sources ({answer.citations.length})</h3>
            {#each answer.citations as citation (citation.chunkId)}
              <SourceCard
                {citation}
                selected={app.selectedCitation === citation.number}
                onselect={() => app.selectCitation(message.id, citation.number)}
              />
            {/each}
          {:else}
            <div class="rounded-lg bg-amber-50 p-3 text-xs text-amber-900 ring-1 ring-amber-200 ring-inset">
              Nothing in the knowledge base available to your role matched this question closely enough, so no answer
              was written rather than risk a guess.
            </div>
          {/if}

          {#if answer.nearMisses.length > 0 && answer.citations.length === 0}
            <h3 class="pt-2 text-[11px] font-semibold tracking-wider text-slate-500 uppercase">Closest matches (not close enough to use)</h3>
            {#each answer.nearMisses as citation (citation.chunkId)}
              <SourceCard {citation} selected={false} muted />
            {/each}
          {/if}
        </div>
      {/if}
    </div>
  </aside>
{/if}
