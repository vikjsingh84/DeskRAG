import { vitePreprocess } from '@sveltejs/vite-plugin-svelte';

/** @type {import('@sveltejs/vite-plugin-svelte').SvelteConfig} */
export default {
  preprocess: vitePreprocess(),
  compilerOptions: {
    // Enforce Svelte 5 runes everywhere: legacy `export let`, `$:` and `on:` syntax fail to compile.
    runes: true,
  },
};
