<script lang="ts">
  // The way into a job's log from its details, with enough of a summary to know if it is worth opening.
  import { api, type LogPage } from '../api'
  import { i18n, plural } from '../i18n/i18n.svelte'

  let { jobId, version, onopen }: {
    jobId: number
    /** Changes when the job moves on, so the summary is read again. */
    version: string
    onopen: () => void
  } = $props()

  let summary = $state<LogPage | null>(null)

  $effect(() => {
    void version
    const id = jobId
    let current = true
    // The details stand on their own when this cannot be read; opening the log says why.
    api.logEntries({ job: id }, { limit: 0 }).then(page => { if (current) summary = page }, () => { if (current) summary = null })
    return () => { current = false }
  })

  const facts = $derived(summary?.state === 'Available'
    ? [
        ...(summary.attempts > 0 ? [plural(summary.attempts, i18n.m.log.attempts_one, i18n.m.log.attempts_other, summary.attempts.toLocaleString())] : []),
        summary.problems === 0 ? i18n.m.log.problems_none : plural(summary.problems, i18n.m.log.problems_one, i18n.m.log.problems_other, summary.problems.toLocaleString()),
      ].join(' · ')
    : null)
</script>

<section class="hairline-t mt-6 pt-4" aria-labelledby="job-log-heading" data-job-log>
  <div class="flex items-center justify-between gap-3 max-sm:flex-col max-sm:items-stretch">
    <div class="min-w-0">
      <h3 id="job-log-heading" class="text-body font-semibold text-ink">{i18n.m.log.title}</h3>
      <p class="mt-1 text-caption leading-normal text-ink-3">{facts ?? i18n.m.log.summary_hint}</p>
    </div>
    <button type="button" class="btn flex-none" onclick={onopen}>{i18n.m.log.open}</button>
  </div>
</section>
