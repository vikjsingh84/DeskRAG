<script lang="ts">
  import { SOURCE_META, badgeLabel } from '../labels';
  import type { SourceType } from '../types';

  let { sourceType, pageOrTicketId, size = 'sm' }: { sourceType: SourceType; pageOrTicketId: string; size?: 'xs' | 'sm' } = $props();

  const meta = $derived(SOURCE_META[sourceType]);
  const Icon = $derived(meta.icon);
</script>

<span
  class="inline-flex shrink-0 items-center gap-1 rounded-md font-medium ring-1 ring-inset {meta.badge}
    {size === 'xs' ? 'px-1.5 py-0.5 text-[10.5px]' : 'px-2 py-0.5 text-xs'}"
>
  <Icon class={size === 'xs' ? 'size-3' : 'size-3.5'} aria-hidden="true" />
  {badgeLabel(sourceType, pageOrTicketId)}
</span>
