<script lang="ts">
  import { LoaderCircle, LogOut } from '@lucide/svelte';
  import { app } from '../state/app.svelte';
  import { ROLES } from '../labels';
  import type { Role } from '../types';

  let { variant = 'full' }: { variant?: 'full' | 'compact' } = $props();

  /** One-click role switching needs the server's demo sign-in; otherwise staff sign in with a password. */
  // Until the server's auth config arrives, assume demo sign-in so buttons don't flash disabled;
  // if it turns out to be off, setRole reports the error instead.
  const demo = $derived(app.authConfig?.demoLogin ?? true);
  const passwordLogin = $derived(app.authConfig?.passwordLogin ?? false);
  let target = $state<Role | null>(null);

  let username = $state('');
  let password = $state('');
  let loginError = $state<string | null>(null);

  function pick(role: Role) {
    if (role === 'public' || demo) {
      target = role;
      void app.setRole(role).finally(() => (target = null));
    }
  }

  function unavailable(role: Role) {
    return role !== 'public' && role !== app.role && !demo;
  }

  async function signIn(e: SubmitEvent) {
    e.preventDefault();
    loginError = await app.signIn(username, password);
    if (!loginError) password = '';
  }
</script>

{#if variant === 'compact'}
  <div class="inline-flex rounded-lg bg-slate-800 p-0.5" role="radiogroup" aria-label="Active role">
    {#each ROLES as role (role.id)}
      {@const Icon = role.icon}
      <button
        type="button"
        role="radio"
        aria-checked={app.role === role.id}
        disabled={app.signingIn || unavailable(role.id)}
        title={unavailable(role.id) ? `Sign in from the sidebar to act as ${role.label}` : role.label}
        class="inline-flex items-center gap-1 rounded-md px-2 py-1 text-xs font-medium transition disabled:cursor-not-allowed disabled:opacity-50
          {app.role === role.id ? 'bg-white text-slate-900 shadow-sm' : 'text-slate-300 hover:text-white'}"
        onclick={() => pick(role.id)}
      >
        {#if target === role.id}
          <LoaderCircle class="size-3.5 animate-spin" aria-hidden="true" />
        {:else}
          <Icon class="size-3.5" aria-hidden="true" />
        {/if}
        <span class="hidden sm:inline">{role.short}</span>
      </button>
    {/each}
  </div>
{:else}
  <div class="grid gap-1.5" role="radiogroup" aria-label="Active role">
    {#each ROLES as role (role.id)}
      {@const Icon = role.icon}
      {@const active = app.role === role.id}
      <button
        type="button"
        role="radio"
        aria-checked={active}
        disabled={app.signingIn || unavailable(role.id)}
        class="group flex items-center gap-3 rounded-lg border px-3 py-2 text-left transition disabled:cursor-not-allowed disabled:opacity-60
          {active
            ? 'border-slate-900 bg-slate-900 text-white shadow-sm'
            : 'border-slate-200 bg-white text-slate-700 hover:border-slate-300 hover:bg-slate-50'}"
        onclick={() => pick(role.id)}
      >
        <span
          class="grid size-8 shrink-0 place-items-center rounded-md
            {active ? 'bg-white/10 text-white' : 'bg-slate-100 text-slate-600 group-hover:bg-slate-200'}"
        >
          {#if target === role.id}
            <LoaderCircle class="size-4 animate-spin" aria-hidden="true" />
          {:else}
            <Icon class="size-4" aria-hidden="true" />
          {/if}
        </span>
        <span class="min-w-0">
          <span class="block text-sm font-medium">{role.label}</span>
          <span class="block truncate text-xs {active ? 'text-slate-300' : 'text-slate-500'}">
            {active && app.session ? `Signed in as ${app.session.user.displayName}` : role.description}
          </span>
        </span>
      </button>
    {/each}
  </div>

  {#if app.session}
    <button
      type="button"
      class="mt-2 inline-flex items-center gap-1.5 text-xs text-slate-500 hover:text-slate-800"
      onclick={() => app.signOut()}
    >
      <LogOut class="size-3.5" /> Sign out
    </button>
  {:else if !demo && passwordLogin}
    <form class="mt-3 grid gap-1.5" onsubmit={signIn}>
      <p class="text-xs font-medium text-slate-600">Staff sign-in</p>
      <input
        bind:value={username}
        autocomplete="username"
        placeholder="Username"
        aria-label="Username"
        class="rounded-md border border-slate-300 px-2 py-1.5 text-sm focus:border-slate-500 focus:outline-none"
      />
      <input
        bind:value={password}
        type="password"
        autocomplete="current-password"
        placeholder="Password"
        aria-label="Password"
        class="rounded-md border border-slate-300 px-2 py-1.5 text-sm focus:border-slate-500 focus:outline-none"
      />
      {#if loginError}<p class="text-xs text-rose-600" role="alert">{loginError}</p>{/if}
      <button
        type="submit"
        disabled={app.signingIn || !username.trim() || !password}
        class="rounded-md bg-slate-900 px-3 py-1.5 text-sm font-medium text-white hover:bg-slate-700 disabled:opacity-50"
      >
        {app.signingIn ? 'Signing in…' : 'Sign in'}
      </button>
    </form>
  {/if}
{/if}
