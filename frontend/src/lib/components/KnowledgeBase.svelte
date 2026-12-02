<script lang="ts">
  import { Check, ChevronDown, ChevronRight, Clock, ExternalLink, Lock, Trash, X } from '@lucide/svelte';
  import { SOURCE_META, SOURCE_ORDER, tierLabel } from '../labels';
  import { app } from '../state/app.svelte';
  import type { DocumentItem, SourceType } from '../types';

  let collapsed = $state<Record<string, boolean>>({ resolved_ticket: false });
  let showAllTickets = $state(false);

  const groups = $derived(
    SOURCE_ORDER.map((type) => {
      const docs = (app.documents?.documents ?? []).filter((d) => d.sourceType === type);
      return { type, docs, accessible: docs.filter((d) => !d.locked).length };
    }).filter((g) => g.docs.length > 0),
  );

  function visible(type: SourceType, docs: DocumentItem[]) {
    // Added pages first, then alphabetical; long ticket lists are trimmed.
    const sorted = [...docs].sort((a, b) => Number(a.locked) - Number(b.locked) || (a.origin === 'upload' ? -1 : 0) - (b.origin === 'upload' ? -1 : 0));
    return type === 'resolved_ticket' && !showAllTickets ? sorted.slice(0, 5) : sorted;
  }

  let busy = $state<number | null>(null);

  async function review(doc: DocumentItem, action: 'approve' | 'reject' | 'delete') {
    if (busy !== null) return;
    if (action === 'delete' && !confirm(`Remove "${doc.title}" from the knowledge base?`)) return;
    busy = doc.id;
    try {
      await app.reviewDocument(doc, action);
    } finally {
      busy = null;
    }
  }
</script>

{#if app.documentsError}
  <p class="rounded-lg bg-rose-50 p-3 text-xs text-rose-700">{app.documentsError.title}. {app.documentsError.hint ?? ''}</p>
{:else if !app.documents}
  <div class="space-y-2">
    {#each [1, 2, 3, 4] as i (i)}<div class="h-8 animate-pulse rounded-md bg-slate-100"></div>{/each}
  </div>
{:else}
  {#if app.documents.awaitingReview > 0}
    <p class="mb-3 flex items-center gap-1.5 rounded-lg bg-amber-50 px-3 py-2 text-xs text-amber-900 ring-1 ring-amber-200 ring-inset" role="status">
      <Clock class="size-3.5 shrink-0" />
      {app.documents.awaitingReview} customer {app.documents.awaitingReview === 1 ? 'submission is' : 'submissions are'} waiting for review.
    </p>
  {/if}
  <div class="space-y-3">
    {#each groups as group (group.type)}
      {@const meta = SOURCE_META[group.type]}
      {@const Icon = meta.icon}
      <div>
        <button
          type="button"
          class="flex w-full items-center gap-2 rounded-md px-1 py-1 text-left text-xs font-semibold text-slate-700 hover:bg-slate-50"
          aria-expanded={!collapsed[group.type]}
          onclick={() => (collapsed[group.type] = !collapsed[group.type])}
        >
          {#if collapsed[group.type]}<ChevronRight class="size-3.5 text-slate-400" />{:else}<ChevronDown class="size-3.5 text-slate-400" />{/if}
          <span class="grid size-5 place-items-center rounded ring-1 ring-inset {meta.badge}"><Icon class="size-3" /></span>
          {meta.plural}
          <span class="ml-auto font-normal text-slate-400 tabular-nums">{group.accessible}/{group.docs.length}</span>
        </button>

        {#if !collapsed[group.type]}
          <ul class="mt-1 space-y-0.5 pl-6">
            {#each visible(group.type, group.docs) as doc (doc.id)}
              <li
                class="group flex items-start gap-2 rounded-md px-2 py-1.5 text-xs
                  {doc.locked ? 'text-slate-400' : 'text-slate-700 hover:bg-slate-50'}"
              >
                {#if doc.locked}
                  <Lock class="mt-0.5 size-3.5 shrink-0 text-slate-400" aria-label="Locked" />
                  <span class="min-w-0 flex-1">
                    <span class="block italic">Restricted document</span>
                    <span class="text-[10.5px]">{tierLabel(doc.accessRole)} only</span>
                  </span>
                {:else}
                  <span class="mt-1.5 size-1.5 shrink-0 rounded-full {doc.accessRole === 'public' ? 'bg-slate-300' : 'bg-amber-400'}"></span>
                  <span class="min-w-0 flex-1">
                    {#if doc.sourceUrl}
                      <a
                        href={doc.sourceUrl}
                        target="_blank"
                        rel="noopener noreferrer"
                        class="block leading-snug hover:text-sky-800 hover:underline"
                        title="Open the original article"
                      >{doc.title}<ExternalLink class="ml-1 inline size-3 align-[-1px] text-slate-400" /></a>
                    {:else}
                      <span class="block leading-snug">{doc.title}</span>
                    {/if}
                    <span class="text-[10.5px] text-slate-400">
                      {doc.sourceType === 'resolved_ticket'
                        ? 'Ticket'
                        : doc.sourceUrl
                          ? `Web article · ${doc.pageCount} ${doc.pageCount === 1 ? 'section' : 'sections'}`
                          : `${doc.pageCount} pp`} · {doc.chunkCount} chunks
                      {#if doc.accessRole !== 'public'} · <span class="text-amber-600">{tierLabel(doc.accessRole)}</span>{/if}
                      {#if doc.pendingEmbeddings > 0} · <span class="text-sky-600">indexing</span>{/if}
                    </span>
                  </span>
                  {#if doc.status === 'pending'}
                    <span class="rounded bg-amber-100 px-1 py-0.5 text-[10px] font-semibold text-amber-800">REVIEW</span>
                  {:else if doc.origin === 'upload' && !doc.sourceUrl}
                    <span class="rounded bg-sky-100 px-1 py-0.5 text-[10px] font-semibold text-sky-700">NEW</span>
                  {/if}
                  {#if doc.canReview}
                    <span class="flex shrink-0 gap-0.5">
                      <button
                        type="button"
                        disabled={busy !== null}
                        class="rounded p-0.5 text-emerald-700 hover:bg-emerald-50 disabled:opacity-40"
                        aria-label="Approve {doc.title}"
                        title="Approve: make it searchable"
                        onclick={() => review(doc, 'approve')}
                      >
                        <Check class="size-3.5" />
                      </button>
                      <button
                        type="button"
                        disabled={busy !== null}
                        class="rounded p-0.5 text-rose-600 hover:bg-rose-50 disabled:opacity-40"
                        aria-label="Reject {doc.title}"
                        title="Reject: discard this page"
                        onclick={() => review(doc, 'reject')}
                      >
                        <X class="size-3.5" />
                      </button>
                    </span>
                  {:else if doc.canDelete}
                    <button
                      type="button"
                      disabled={busy !== null}
                      class="rounded p-0.5 text-slate-400 opacity-0 group-hover:opacity-100 hover:bg-rose-50 hover:text-rose-600 focus:opacity-100 disabled:opacity-40"
                      aria-label="Remove {doc.title}"
                      title="Remove"
                      onclick={() => review(doc, 'delete')}
                    >
                      <Trash class="size-3.5" />
                    </button>
                  {/if}
                {/if}
              </li>
            {/each}
          </ul>
          {#if group.type === 'resolved_ticket' && group.docs.length > 5}
            <button
              type="button"
              class="mt-1 ml-8 text-[11px] font-medium text-slate-500 hover:text-slate-800"
              onclick={() => (showAllTickets = !showAllTickets)}
            >
              {showAllTickets ? 'Show fewer' : `Show all ${group.docs.length} tickets`}
            </button>
          {/if}
        {/if}
      </div>
    {/each}
  </div>
{/if}
