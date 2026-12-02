<script lang="ts">
  import { Lock } from '@lucide/svelte';
  import { api, ApiError } from '../api';
  import { app } from '../state/app.svelte';
  import type { ChunkContext, Citation } from '../types';

  let { citation }: { citation: Citation } = $props();

  let context = $state<ChunkContext | null>(null);
  let unavailable = $state(false);
  let container: HTMLDivElement | undefined = $state();
  let mark: HTMLElement | undefined = $state();

  // Fetch the full page/ticket text so the cited chunk can be shown in place, highlighted.
  // The request carries the *current* role, so switching to a lower role hides restricted context.
  $effect(() => {
    const chunkId = citation.chunkId;
    void app.role; // Re-fetch when the identity changes.
    let cancelled = false;
    context = null;
    unavailable = false;
    api
      .chunkContext(chunkId)
      .then((c) => {
        if (!cancelled) context = c;
      })
      .catch((e: unknown) => {
        if (!cancelled) unavailable = e instanceof ApiError && e.status === 404;
      });
    return () => {
      cancelled = true;
    };
  });

  // Centre the highlighted passage inside the scroll box.
  $effect(() => {
    if (context && container && mark) {
      container.scrollTop = Math.max(0, mark.offsetTop - container.clientHeight / 3);
    }
  });

  const before = $derived(context ? context.pageText.slice(0, context.charStart) : '');
  const passage = $derived(context ? context.pageText.slice(context.charStart, context.charEnd) : citation.text);
  const after = $derived(context ? context.pageText.slice(context.charEnd) : '');
</script>

<div class="mb-1.5 flex items-center justify-between text-[10.5px] font-medium text-slate-500">
  <span>{context ? 'Source passage in context' : 'Source passage'}</span>
  <span class="inline-flex items-center gap-1"><span class="passage-mark">highlighted</span> = retrieved chunk</span>
</div>

{#if unavailable}
  <p class="mb-2 flex items-center gap-1.5 rounded-md bg-amber-50 px-2 py-1.5 text-[11px] text-amber-800">
    <Lock class="size-3" /> Full page context is not available to your current role.
  </p>
{/if}

<div
  bind:this={container}
  class="scroll-thin relative max-h-80 overflow-y-auto rounded-lg bg-white p-3 text-[12.5px] leading-relaxed whitespace-pre-wrap text-slate-500 ring-1 ring-slate-200 ring-inset"
>
  {before}<mark bind:this={mark} class="passage-mark">{passage}</mark>{after}
</div>
