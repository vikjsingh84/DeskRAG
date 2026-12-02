<script lang="ts">
  import type { Snippet } from 'svelte';

  let { title, aside, children }: { title: string; aside?: Snippet; children?: Snippet } = $props();
</script>

<section class="border-b border-slate-200 px-4 py-4 last:border-b-0">
  <div class="mb-2.5 flex items-center justify-between gap-2">
    <h2 class="text-[11px] font-semibold tracking-wider text-slate-500 uppercase">{title}</h2>
    {@render aside?.()}
  </div>
  {@render children?.()}
</section>
