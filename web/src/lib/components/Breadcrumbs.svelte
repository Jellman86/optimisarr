<script lang="ts">
  // The trail above a page that sits inside another one. Every such page uses this, so the way back
  // looks and works the same everywhere: a link for each step above, then the page you are on.
  import { i18n } from '../i18n/i18n.svelte'

  type Step = { label: string; href: string; onclick?: (event: MouseEvent) => void }
  let { trail, current }: { trail: Step[]; current: string } = $props()
</script>

<nav class="flex flex-wrap items-center gap-x-2 gap-y-1 text-sm text-ink-3" aria-label={i18n.m.libraryWorkflow.breadcrumb}>
  {#each trail as step (step.href)}
    <a class="focus-ring hit-target -ml-1 rounded px-1 hover:text-accent" href={step.href} onclick={step.onclick}>{step.label}</a>
    <span aria-hidden="true">/</span>
  {/each}
  <span aria-current="page" class="min-w-0 break-words text-ink">{current}</span>
</nav>
