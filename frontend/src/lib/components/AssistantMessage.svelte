<script lang="ts">
  import { Bot, TicketCheck, TriangleExclamationPoint } from '@lucide/svelte';
  import { parseAnswer, type Inline } from '../format';
  import { SOURCE_META, locatorLabel, shortLocator } from '../labels';
  import { app, type ChatMessage } from '../state/app.svelte';
  import EscalationCard from './EscalationCard.svelte';
  import SourceBadge from './SourceBadge.svelte';

  let { message }: { message: Extract<ChatMessage, { kind: 'assistant' }> } = $props();

  const answer = $derived(message.answer);
  const blocks = $derived(parseAnswer(answer.answer));
  const byNumber = $derived(new Map(answer.citations.map((c) => [c.number, c])));
  const cited = $derived(answer.citations.filter((c) => c.cited));
  const ticketSources = $derived(cited.filter((c) => c.sourceType === 'resolved_ticket'));
  const declined = $derived(answer.handoffReason === 'no_relevant_sources' || answer.handoffReason === 'model_declined');
  const isInspected = $derived(app.inspectedMessage?.id === message.id);
</script>

{#snippet inlines(items: Inline[])}
  {#each items as part, i (i)}
    {#if part.t === 'text'}{part.v}{:else if part.t === 'bold'}<strong class="font-semibold text-slate-900">{part.v}</strong>{:else}
      {@const source = byNumber.get(part.n)}
      {#if source}
        <button
          type="button"
          class="mx-0.5 inline-flex h-[18px] min-w-[18px] -translate-y-px items-center justify-center rounded px-1 align-middle text-[10.5px] font-semibold ring-1 transition ring-inset
            {SOURCE_META[source.sourceType].chip}
            {isInspected && app.selectedCitation === part.n ? 'ring-2 ring-slate-900' : ''}"
          title="{source.docTitle} · {locatorLabel(source.sourceType, source.pageOrTicketId)}"
          onclick={() => app.selectCitation(message.id, part.n)}
        >
          {part.n}
        </button>
      {/if}
    {/if}
  {/each}
{/snippet}

<div class="flex gap-3">
  <span class="mt-0.5 grid size-8 shrink-0 place-items-center rounded-lg bg-slate-900 text-emerald-300 shadow-sm">
    <Bot class="size-4" />
  </span>

  <div class="min-w-0 flex-1 space-y-3">
    {#if ticketSources.length > 0}
      <div class="flex flex-wrap items-center gap-2 rounded-lg bg-emerald-50 px-3 py-2 text-xs text-emerald-900 ring-1 ring-emerald-200 ring-inset">
        <TicketCheck class="size-4 shrink-0 text-emerald-600" />
        <span class="font-medium">Learned from support history:</span>
        {#each ticketSources as t (t.number)}
          <button type="button" class="rounded-md bg-white px-1.5 py-0.5 font-semibold text-emerald-700 ring-1 ring-emerald-300 hover:bg-emerald-100" onclick={() => app.selectCitation(message.id, t.number)}>
            Resolved Ticket #{t.pageOrTicketId}
          </button>
        {/each}
      </div>
    {/if}

    <div
      class="rounded-2xl rounded-tl-md border bg-white px-4 py-3 text-sm leading-relaxed text-slate-700 shadow-xs
        {declined ? 'border-amber-200' : 'border-slate-200'}"
    >
      {#if declined}
        <p class="mb-2 flex items-center gap-1.5 text-xs font-semibold text-amber-700">
          <TriangleExclamationPoint class="size-3.5" /> I don't know, and I won't guess
        </p>
      {/if}
      <div class="space-y-2.5">
        {#each blocks as block, i (i)}
          {#if block.type === 'p'}
            <p>{@render inlines(block.inlines)}</p>
          {:else if block.type === 'ol'}
            <ol class="list-decimal space-y-1 pl-5 marker:text-slate-400">
              {#each block.items as item, j (j)}<li>{@render inlines(item)}</li>{/each}
            </ol>
          {:else}
            <ul class="list-disc space-y-1 pl-5 marker:text-slate-400">
              {#each block.items as item, j (j)}<li>{@render inlines(item)}</li>{/each}
            </ul>
          {/if}
        {/each}
      </div>

      {#if cited.length > 0}
        <div class="mt-3 flex flex-wrap gap-1.5 border-t border-slate-100 pt-3">
          {#each cited as c (c.number)}
            <button
              type="button"
              class="inline-flex max-w-full items-center gap-1.5 rounded-lg border px-2 py-1 text-left text-[11px] transition hover:border-slate-300 hover:bg-slate-50
                {isInspected && app.selectedCitation === c.number ? 'border-slate-900 bg-slate-50' : 'border-slate-200'}"
              onclick={() => app.selectCitation(message.id, c.number)}
            >
              <span class="font-semibold text-slate-500">[{c.number}]</span>
              <SourceBadge sourceType={c.sourceType} pageOrTicketId={c.pageOrTicketId} size="xs" />
              <span class="truncate text-slate-600">{c.sourceType === 'resolved_ticket' ? '' : `${c.docTitle} · ${shortLocator(c.pageOrTicketId)}`}</span>
            </button>
          {/each}
        </div>
      {/if}
    </div>

    {#if answer.requiresHandoff}
      <EscalationCard {message} />
    {/if}
  </div>
</div>
