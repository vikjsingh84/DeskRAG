<script lang="ts">
  import { ExternalLink } from '@lucide/svelte';
  import { SOURCE_META, locatorLabel, tierLabel } from '../labels';
  import type { Citation } from '../types';
  import PassageView from './PassageView.svelte';
  import SourceBadge from './SourceBadge.svelte';

  let {
    citation,
    selected,
    muted = false,
    onselect,
  }: { citation: Citation; selected: boolean; muted?: boolean; onselect?: () => void } = $props();

  let card: HTMLDivElement | undefined = $state();
  const meta = $derived(SOURCE_META[citation.sourceType]);

  $effect(() => {
    if (selected) card?.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  });
</script>

<div
  bind:this={card}
  class="overflow-hidden rounded-xl border border-l-4 bg-white transition {meta.accent}
    {selected ? 'border-slate-900 shadow-md ring-1 ring-slate-900' : 'border-slate-200'} {muted ? 'opacity-70' : ''}"
>
  <button type="button" class="block w-full p-3 text-left disabled:cursor-default" disabled={!onselect} onclick={() => onselect?.()}>
    <div class="flex items-start gap-2">
      {#if !muted}
        <span class="grid size-5 shrink-0 place-items-center rounded bg-slate-900 text-[10.5px] font-semibold text-white">{citation.number}</span>
      {/if}
      <div class="min-w-0 flex-1">
        <div class="flex flex-wrap items-center gap-1.5">
          <SourceBadge sourceType={citation.sourceType} pageOrTicketId={citation.pageOrTicketId} size="xs" />
          {#if citation.cited}<span class="rounded bg-slate-900 px-1.5 py-0.5 text-[10px] font-semibold text-white">Cited</span>{/if}
          {#if citation.accessRole !== 'public'}
            <span class="rounded bg-amber-100 px-1.5 py-0.5 text-[10px] font-semibold text-amber-800">{tierLabel(citation.accessRole)}</span>
          {/if}
        </div>
        <p class="mt-1.5 text-[13px] leading-snug font-medium text-slate-900">{citation.docTitle}</p>
        <p class="text-[11px] text-slate-500">{locatorLabel(citation.sourceType, citation.pageOrTicketId)}</p>
      </div>
    </div>
  </button>

  {#if citation.sourceUrl}
    <a
      href={citation.sourceUrl}
      target="_blank"
      rel="noopener noreferrer"
      class="mx-3 mb-2.5 inline-flex items-center gap-1 text-[11px] font-medium text-sky-700 hover:text-sky-900 hover:underline"
    >
      <ExternalLink class="size-3" /> Open original article
    </a>
  {/if}

  {#if selected}
    <div class="border-t border-slate-100 bg-slate-50/70 p-3">
      <PassageView {citation} />
    </div>
  {/if}
</div>
