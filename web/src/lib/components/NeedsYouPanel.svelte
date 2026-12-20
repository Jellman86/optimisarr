<script lang="ts">
  import type { FailureGroup, Stats } from '../api'
  import { formatSize } from '../format'
  import { i18n, t } from '../i18n/i18n.svelte'
  import { router } from '../stores/ui.svelte'
  import Icon from './Icon.svelte'
  import OkMark from './OkMark.svelte'
  import PanelHeader from './PanelHeader.svelte'
  import { jobFailureShortLabel } from '../i18n/jobErrors'

  let { stats, failures = [] }: { stats: Stats | null; failures?: FailureGroup[] } = $props()

  // "144 failed" says nothing a person can act on. The categories say where to look, so the
  // summary names the causes in order of how many jobs each accounts for.
  let failureSummary = $derived(
    [...failures]
      .sort((a, b) => b.count - a.count)
      .slice(0, 3)
      .map((group) => `${group.count.toLocaleString()} ${jobFailureShortLabel(group.category, i18n.m, group.description)}`)
      .join(' · '),
  )

  let ready = $derived(stats?.readyToReplace ?? 0)
  let quarantined = $derived(stats?.inQuarantine ?? 0)
  let failed = $derived(stats?.failed ?? 0)
  let nothingWaiting = $derived(ready === 0 && quarantined === 0 && failed === 0)
</script>

{#snippet decision(tone: string, icon: string | null, count: number, heading: string, detail: string, action: string, href: string, primary = false)}
  <li class="decision">
    <span class="flex flex-none items-center gap-1.5 {tone}">
      {#if icon}<Icon name={icon} class="h-4 w-4" />{:else}<OkMark class="h-4 w-4" />{/if}
      <span class="text-title font-semibold tabular-nums">{count.toLocaleString()}</span>
    </span>
    <span class="min-w-0 flex-1">
      <span class="block text-label font-semibold text-ink">{heading}</span>
      <span class="block text-xs text-ink-3 sm:max-w-72 sm:truncate" title={detail}>{detail}</span>
    </span>
    <button type="button" class="btn btn-sm {primary ? 'btn-primary' : 'btn-tinted'} flex-none" onclick={() => router.go(href)}>{action}</button>
  </li>
{/snippet}

{#if nothingWaiting}
  <section class="card" aria-labelledby="needs-you-heading">
    <PanelHeader as="h2" id="needs-you-heading" title={i18n.m.dashboard.needs_you} />
    <p class="px-4 py-3.5 text-sm text-ink-3">{i18n.m.dashboard.needs_you_none}</p>
  </section>
{:else}
  <!-- Beside the page title, each decision is one capsule that says what is waiting and goes
       there. A phone stacks them. The heading is for the outline: each capsule names itself. -->
  <section class="min-w-0" aria-labelledby="needs-you-heading">
    <h2 id="needs-you-heading" class="sr-only">{i18n.m.dashboard.needs_you}</h2>
    <ul class="m-0 flex list-none flex-wrap gap-2 p-0">
      {#if ready > 0}
        {@render decision('text-ink', null, ready, i18n.m.dashboard.ready_to_replace, i18n.m.dashboard.ready_detail, i18n.m.dashboard.action_replace, '/queue', true)}
      {/if}
      {#if quarantined > 0}
        {@render decision('text-warn', 'clock', quarantined, i18n.m.dashboard.awaiting_review,
          t(i18n.m.dashboard.reclaim_on_approve, { size: formatSize(stats?.quarantineReclaimableBytes ?? 0) }), i18n.m.dashboard.action_review, '/quarantine')}
      {/if}
      {#if failed > 0}
        {@render decision('text-bad', 'warning', failed, i18n.m.dashboard.failed_heading,
          failureSummary || i18n.m.dashboard.failed_nothing_replaced, i18n.m.dashboard.action_inspect, '/queue/failures')}
      {/if}
    </ul>
  </section>
{/if}
