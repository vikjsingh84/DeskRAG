<script lang="ts">
  import { CircleCheck, Clock, Globe, LoaderCircle, Lock, TriangleExclamationPoint } from '@lucide/svelte';
  import { api, ApiError } from '../api';
  import { ROLE_SCOPE, SOURCE_META, tierLabel } from '../labels';
  import { app } from '../state/app.svelte';
  import type { Role, SourceType, UrlImportResult } from '../types';

  const TIERS: Role[] = ['public', 'support_agent', 'hr_admin'];
  const TYPES: SourceType[] = ['manual', 'faq', 'internal_policy'];

  let url = $state('');
  let accessRole = $state<Role>('public');
  let sourceType = $state<SourceType>('faq');
  let importing = $state(false);
  let result = $state<UrlImportResult | null>(null);
  let error = $state<string | null>(null);

  const allowed = $derived(ROLE_SCOPE[app.role]);
  const canSubmit = $derived(url.trim().length > 0 && !importing);

  // If the role changes to one that can't publish into the chosen tier, fall back to public.
  $effect(() => {
    if (!allowed.includes(accessRole)) accessRole = 'public';
  });

  async function submit(e: SubmitEvent) {
    e.preventDefault();
    if (!canSubmit) return;
    error = null;
    result = null;
    importing = true;
    try {
      result = await api.importUrl(url.trim(), accessRole, sourceType);
      if (result.outcome === 'unchanged') app.toast('info', `"${result.title}" is already up to date`);
      else if (result.status === 'pending')
        app.toast('info', `Submitted "${result.title}" for review`, 'A support agent will check it before it becomes searchable.');
      else
        app.toast('success', `${result.outcome === 'updated' ? 'Updated' : 'Added'} "${result.title}"`, 'You can ask about it now.');
      url = '';
      await app.refreshDocuments();
    } catch (err) {
      error = err instanceof ApiError ? (err.problem.detail ?? err.problem.title) : 'The page could not be added.';
    } finally {
      importing = false;
    }
  }
</script>

<form class="space-y-3" onsubmit={submit}>
  <label class="block">
    <span class="mb-1.5 block text-[11px] font-medium text-slate-600">Page URL</span>
    <div class="flex gap-1.5">
      <input
        type="url"
        inputmode="url"
        placeholder="https://help.example.com/article/…"
        bind:value={url}
        disabled={importing}
        class="min-w-0 flex-1 rounded-md border-0 bg-white px-2 py-1.5 text-xs text-slate-800 ring-1 ring-slate-200 ring-inset placeholder:text-slate-400 focus:ring-2 focus:ring-sky-500"
      />
      <button
        type="submit"
        disabled={!canSubmit}
        class="inline-flex items-center gap-1 rounded-md bg-slate-900 px-2.5 py-1.5 text-xs font-medium text-white hover:bg-slate-700 disabled:cursor-not-allowed disabled:bg-slate-300"
      >
        {#if importing}<LoaderCircle class="size-3.5 animate-spin" />{:else}<Globe class="size-3.5" />{/if}
        Add
      </button>
    </div>
    <span class="mt-1 block text-[11px] text-slate-500">
      {importing
        ? 'Reading the page…'
        : app.isStaff
          ? 'Adding a URL that is already in the knowledge base updates it.'
          : 'Reviewed by support before it is searchable.'}
    </span>
  </label>

  <fieldset>
    <legend class="mb-1.5 text-[11px] font-medium text-slate-600">Access role</legend>
    <div class="grid grid-cols-3 gap-1">
      {#each TIERS as tier (tier)}
        {@const disabled = !allowed.includes(tier)}
        <button
          type="button"
          {disabled}
          title={disabled ? `Your role cannot publish ${tierLabel(tier)} documents` : `Visible to ${tierLabel(tier)} and above`}
          class="inline-flex items-center justify-center gap-1 rounded-md px-1.5 py-1.5 text-[11px] font-medium ring-1 ring-inset transition
            {accessRole === tier
              ? 'bg-slate-900 text-white ring-slate-900'
              : disabled
                ? 'cursor-not-allowed bg-slate-50 text-slate-300 ring-slate-200'
                : 'bg-white text-slate-700 ring-slate-200 hover:bg-slate-50'}"
          onclick={() => (accessRole = tier)}
        >
          {#if disabled}<Lock class="size-3" />{/if}
          {tierLabel(tier)}
        </button>
      {/each}
    </div>
  </fieldset>

  <label class="block">
    <span class="mb-1.5 block text-[11px] font-medium text-slate-600">Source type</span>
    <select
      bind:value={sourceType}
      class="w-full rounded-md border-0 bg-white py-1.5 pr-8 pl-2 text-xs text-slate-800 ring-1 ring-slate-200 ring-inset focus:ring-2 focus:ring-sky-500"
    >
      {#each TYPES as t (t)}<option value={t}>{SOURCE_META[t].label}</option>{/each}
    </select>
  </label>

  {#if result?.status === 'pending' && result.outcome !== 'unchanged'}
    <div class="rounded-lg bg-amber-50 p-3 text-xs text-amber-900 ring-1 ring-amber-200 ring-inset" role="status">
      <p class="flex items-center gap-1.5 font-semibold"><Clock class="size-4" /> Submitted for review</p>
      <p class="mt-1">{result.title}: {result.pageCount} sections.</p>
      <p class="mt-0.5 text-amber-800">A support agent checks customer submissions before they can be cited in answers.</p>
    </div>
  {:else if result}
    <div class="rounded-lg bg-emerald-50 p-3 text-xs text-emerald-900 ring-1 ring-emerald-200 ring-inset" role="status">
      <p class="flex items-center gap-1.5 font-semibold"><CircleCheck class="size-4" /> {result.title}</p>
      <p class="mt-1 tabular-nums">
        {result.outcome === 'unchanged' ? 'Already up to date' : result.outcome === 'updated' ? 'Updated' : 'Added'} ·
        {result.pageCount} sections
      </p>
      <p class="mt-0.5 text-emerald-700">Tier: {tierLabel(result.accessRole)} · {SOURCE_META[result.sourceType].label}</p>
      <a href={result.sourceUrl} target="_blank" rel="noopener noreferrer" class="mt-1 block truncate text-sky-700 hover:underline">{result.sourceUrl}</a>
      {#if result.note}<p class="mt-2 text-amber-800">{result.note}</p>{/if}
    </div>
  {/if}
  {#if error}
    <p class="flex gap-1.5 rounded-lg bg-rose-50 p-3 text-xs text-rose-800 ring-1 ring-rose-200 ring-inset">
      <TriangleExclamationPoint class="size-4 shrink-0" />{error}
    </p>
  {/if}
</form>
