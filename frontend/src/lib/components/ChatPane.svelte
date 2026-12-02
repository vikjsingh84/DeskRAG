<script lang="ts">
  import { tick } from 'svelte';
  import { ArrowUp, LoaderCircle, RotateCcw, Sparkles, Square } from '@lucide/svelte';
  import { app } from '../state/app.svelte';
  import { roleLabel } from '../labels';
  import { startersFor } from '../prompts';
  import AssistantMessage from './AssistantMessage.svelte';
  import ErrorCard from './ErrorCard.svelte';

  let draft = $state('');
  let scroller: HTMLDivElement | undefined = $state();

  const prompts = $derived(startersFor(app.role, app.config?.starterQuestions));
  const hasConversation = $derived(app.messages.some((m) => m.kind !== 'notice'));

  const toneClass = {
    ticket: 'bg-emerald-50 text-emerald-700 ring-emerald-600/20',
    rbac: 'bg-amber-50 text-amber-800 ring-amber-600/20',
    handoff: 'bg-rose-50 text-rose-700 ring-rose-600/20',
    docs: 'bg-sky-50 text-sky-700 ring-sky-600/20',
  } as const;

  $effect(() => {
    void app.messages.length;
    void app.pending;
    // Follow the answer while it streams in.
    const last = app.messages.at(-1);
    if (last?.kind === 'streaming') void last.text.length;
    void tick().then(() => scroller?.scrollTo({ top: scroller.scrollHeight, behavior: 'smooth' }));
  });

  function submit(text = draft) {
    if (!text.trim() || app.pending) return;
    void app.ask(text);
    draft = '';
  }
</script>

<div class="flex h-full min-h-0 flex-col">
  <div class="flex h-11 shrink-0 items-center gap-2 border-b border-slate-200 bg-white px-4 text-xs text-slate-500">
    <span>Answering as <strong class="font-medium text-slate-800">{roleLabel(app.role)}</strong></span>
    <span class="text-slate-300">·</span>
    <span>{app.documents ? `${app.documents.accessibleCount} accessible documents` : 'Loading knowledge base…'}</span>
    {#if hasConversation}
      <button type="button" class="ml-auto inline-flex items-center gap-1 rounded px-2 py-1 hover:bg-slate-100 hover:text-slate-800" onclick={() => app.clearChat()}>
        <RotateCcw class="size-3.5" /> New chat
      </button>
    {/if}
  </div>

  <div bind:this={scroller} class="scroll-thin min-h-0 flex-1 overflow-y-auto">
    <div class="mx-auto w-full max-w-3xl space-y-5 px-4 py-6">
      {#if !hasConversation}
        <div class="pt-4 pb-2 text-center sm:pt-10">
          <div class="mx-auto mb-4 grid size-11 place-items-center rounded-xl bg-slate-900 text-emerald-300 shadow-sm">
            <Sparkles class="size-5" />
          </div>
          <h1 class="text-xl font-semibold tracking-tight text-slate-900">How can we help with {app.productName}?</h1>
          <p class="mx-auto mt-2 max-w-lg text-sm text-slate-500">
            Answers come only from the {app.productName} knowledge base, with inline citations you can inspect. If it can't
            answer, you'll be handed to a human.
          </p>
        </div>
        <div class="grid gap-2 sm:grid-cols-2">
          {#each prompts as p (p.text)}
            <button
              type="button"
              class="group rounded-xl border border-slate-200 bg-white p-3.5 text-left shadow-xs transition hover:border-slate-300 hover:shadow-sm"
              onclick={() => submit(p.text)}
            >
              <span class="inline-flex rounded-md px-1.5 py-0.5 text-[10.5px] font-medium ring-1 ring-inset {toneClass[p.tone]}">{p.tag}</span>
              <span class="mt-2 block text-sm leading-snug text-slate-700 group-hover:text-slate-900">{p.text}</span>
            </button>
          {/each}
        </div>
      {/if}

      {#each app.messages as message (message.id)}
        {#if message.kind === 'user'}
          <div class="flex justify-end">
            <p class="max-w-[85%] rounded-2xl rounded-br-md bg-slate-900 px-4 py-2.5 text-sm whitespace-pre-wrap text-white shadow-sm">{message.text}</p>
          </div>
        {:else if message.kind === 'assistant'}
          <AssistantMessage {message} />
        {:else if message.kind === 'streaming'}
          <div class="flex gap-3" aria-live="polite" aria-busy="true">
            <span class="grid size-8 shrink-0 place-items-center rounded-lg bg-slate-900 text-emerald-300"><LoaderCircle class="size-4 animate-spin" /></span>
            <div class="min-w-0 flex-1 rounded-2xl rounded-tl-md bg-white px-4 py-3 text-sm text-slate-800 shadow-sm ring-1 ring-slate-200">
              {#if message.text}
                <p class="whitespace-pre-wrap">{message.text}<span class="ml-0.5 inline-block h-4 w-1.5 animate-pulse bg-slate-400 align-text-bottom"></span></p>
              {:else}
                <p class="text-slate-500">
                  {message.meta
                    ? `Found ${message.meta.sources.length} relevant passages. Writing the answer`
                    : `Searching ${app.documents?.accessibleCount ?? ''} accessible documents`}
                  <span class="typing-dot inline-block">.</span><span class="typing-dot inline-block [animation-delay:150ms]">.</span><span class="typing-dot inline-block [animation-delay:300ms]">.</span>
                </p>
              {/if}
              <p class="mt-2 text-[10.5px] text-slate-400">Citations are verified when the answer is complete.</p>
            </div>
          </div>
        {:else if message.kind === 'error'}
          <ErrorCard {message} />
        {:else}
          <div class="flex items-center gap-3 text-[11px] text-slate-400">
            <span class="h-px flex-1 bg-slate-200"></span>{message.text}<span class="h-px flex-1 bg-slate-200"></span>
          </div>
        {/if}
      {/each}
    </div>
  </div>

  <div class="shrink-0 border-t border-slate-200 bg-white px-4 py-3">
    {#if hasConversation}
      <div class="scroll-thin mx-auto mb-2 flex max-w-3xl gap-1.5 overflow-x-auto pb-1">
        {#each prompts as p (p.text)}
          <button
            type="button"
            disabled={app.pending}
            title={p.text}
            class="shrink-0 rounded-full px-2.5 py-1 text-[11px] font-medium ring-1 ring-inset transition hover:brightness-95 disabled:opacity-50 {toneClass[p.tone]}"
            onclick={() => submit(p.text)}
          >
            {p.tag}
          </button>
        {/each}
      </div>
    {/if}
    <form
      class="mx-auto flex max-w-3xl items-end gap-2 rounded-2xl border border-slate-300 bg-white p-2 shadow-sm focus-within:border-slate-400 focus-within:ring-4 focus-within:ring-slate-100"
      onsubmit={(e) => {
        e.preventDefault();
        submit();
      }}
    >
      <textarea
        bind:value={draft}
        rows="1"
        maxlength="2000"
        placeholder={`Ask a question about ${app.productName}…`}
        aria-label="Your question"
        class="field-sizing-content max-h-40 min-h-9 flex-1 resize-none border-0 bg-transparent px-2 py-1.5 text-sm text-slate-900 placeholder:text-slate-400 focus:ring-0 focus:outline-none"
        onkeydown={(e) => {
          if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
            e.preventDefault();
            submit();
          }
        }}
      ></textarea>
      {#if app.pending}
        <button
          type="button"
          class="grid size-9 shrink-0 place-items-center rounded-xl bg-rose-600 text-white transition hover:bg-rose-500"
          aria-label="Stop generating"
          title="Stop generating"
          onclick={() => app.stop()}
        >
          <Square class="size-3.5 fill-current" />
        </button>
      {:else}
        <button
          type="submit"
          disabled={!draft.trim()}
          class="grid size-9 shrink-0 place-items-center rounded-xl bg-slate-900 text-white transition hover:bg-slate-700 disabled:bg-slate-200 disabled:text-slate-400"
          aria-label="Send"
        >
          <ArrowUp class="size-4" />
        </button>
      {/if}
    </form>
    <p class="mx-auto mt-1.5 max-w-3xl text-center text-[10.5px] text-slate-400">
      Answers cite retrieved sources only. Shift+Enter for a new line.
    </p>
  </div>
</div>
