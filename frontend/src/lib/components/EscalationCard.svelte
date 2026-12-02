<script lang="ts">
  import { CircleCheck, LifeBuoy, LoaderCircle } from '@lucide/svelte';
  import { HANDOFF_COPY, roleLabel } from '../labels';
  import { app, type ChatMessage } from '../state/app.svelte';

  let { message }: { message: Extract<ChatMessage, { kind: 'assistant' }> } = $props();

  let email = $state('');
  const reason = $derived(message.answer.handoffReason ? HANDOFF_COPY[message.answer.handoffReason] : null);
  const status = $derived(message.escalation.status);
</script>

<div class="overflow-hidden rounded-xl border border-amber-200 bg-amber-50/50">
  <div class="flex items-start gap-3 px-4 py-3">
    <span class="grid size-8 shrink-0 place-items-center rounded-lg bg-amber-100 text-amber-700"><LifeBuoy class="size-4" /></span>
    <div class="min-w-0">
      <h3 class="text-sm font-semibold text-slate-900">Escalate to Human Agent</h3>
      {#if reason}<p class="mt-0.5 text-xs text-slate-600"><span class="font-medium text-amber-800">{reason.title}.</span> {reason.body}</p>{/if}
    </div>
  </div>

  {#if status === 'created'}
    <div class="flex items-center gap-2 border-t border-emerald-200 bg-emerald-50 px-4 py-3 text-sm text-emerald-900">
      <CircleCheck class="size-4 text-emerald-600" />
      Ticket <strong class="font-mono">{message.escalation.ticketId}</strong> created. Status: open. A support agent will follow up.
    </div>
  {:else}
    <div class="space-y-2.5 border-t border-amber-200/70 bg-white px-4 py-3">
      <dl class="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 text-xs">
        <dt class="text-slate-500">Question</dt>
        <dd class="text-slate-800">“{message.question}”</dd>
        <dt class="text-slate-500">Role</dt>
        <dd class="text-slate-800">{roleLabel(message.answer.role)}</dd>
      </dl>
      <div class="flex flex-col gap-2 sm:flex-row">
        <input
          type="email"
          bind:value={email}
          placeholder="Contact email (optional)"
          aria-label="Contact email"
          class="min-w-0 flex-1 rounded-lg border-0 px-3 py-1.5 text-xs ring-1 ring-slate-200 ring-inset placeholder:text-slate-400 focus:ring-2 focus:ring-amber-500"
        />
        <button
          type="button"
          disabled={status === 'submitting'}
          class="inline-flex items-center justify-center gap-1.5 rounded-lg bg-slate-900 px-3 py-1.5 text-xs font-semibold text-white shadow-sm hover:bg-slate-700 disabled:opacity-60"
          onclick={() => app.escalate(message.id, email)}
        >
          {#if status === 'submitting'}<LoaderCircle class="size-3.5 animate-spin" />{/if}
          Create Support Ticket
        </button>
      </div>
      {#if status === 'failed'}<p class="text-xs text-rose-700">{message.escalation.error}</p>{/if}
    </div>
  {/if}
</div>
