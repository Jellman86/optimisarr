<script lang="ts">
  // One file's own page: what it is, whether the rules would optimise it, and what can be done with it.
  import { api, type InventoryRow } from '../api'
  import { containerLabel, formatDuration, formatSize, interlacedFieldOrder, languageList } from '../format'
  import { i18n, plural, t } from '../i18n/i18n.svelte'
  import Chip from './Chip.svelte'
  import Banner from './Banner.svelte'
  import Breadcrumbs from './Breadcrumbs.svelte'
  import DetailHeader from './DetailHeader.svelte'
  import InfoTip from './InfoTip.svelte'
  import Icon from './Icon.svelte'

  let { row, loading, libraryName, probing, message, error, headingEl = $bindable(), onprobe, onpreview, onretried }: {
    /** Null while the file loads, and when it is no longer in the inventory. */
    row: InventoryRow | null
    loading: boolean
    libraryName: string
    probing: boolean
    message: string | null
    error: string | null
    headingEl?: HTMLHeadingElement
    onprobe: () => void
    onpreview: () => void
    onretried: () => void
  } = $props()
  let retrying = $state(false)
  let retried = $state(false)
  let retryError = $state<string | null>(null)

  // A file held back by its last failure is offered that job again here, where the user found it.
  async function tryAgain(jobId: number) {
    if (retrying) return
    retrying = true
    retryError = null
    try {
      await api.retryJob(jobId)
      retried = true
      onretried()
    } catch (err) {
      retryError = err instanceof Error ? err.message : i18n.m.inventory.error_queue
    } finally {
      retrying = false
    }
  }
  let file = $derived(row?.file ?? null)
  let title = $derived(file ? (file.relativePath.split(/[\\/]/).pop() ?? file.relativePath).replace(/\.[^.]+$/, '').replace(/[._]+/g, ' ') : i18n.m.inventory.file_details)
  let container = $derived(file ? containerLabel(file.container, file.relativePath) : null)
  let fieldShownFirst = $derived(interlacedFieldOrder(file?.fieldOrder ?? null))
  let verdict = $derived(row == null || row.eligible === null ? i18n.m.inventory.badge_unprobed : row.eligible ? i18n.m.onePlan.yes : i18n.m.onePlan.no)
</script>

<div data-file-details class="space-y-5">
  <Breadcrumbs trail={[{ label: i18n.m.nav.inventory, href: '#/inventory' }]} current={i18n.m.inventory.file_details} />
  <DetailHeader {title} mediaFileId={file?.id} pending={loading} shape={file?.mediaKind === 'Audio' || file?.mediaKind === 'Image' ? 'square' : 'portrait'} meta={file ? meta : undefined} bind:headingEl />
  {#if error}<Banner kind="error">{error}</Banner>{/if}
  {#if !row || !file}
    {#if loading}<div class="card page-pending p-8 text-ink-3" role="status">{i18n.m.common.loading_short}</div>
    {:else if !error}<div class="card p-8 text-sm text-ink-3">{i18n.m.inventory.file_gone}</div>{/if}
  {:else}
    {#if message}<p class="callout tone-ok" role="status">{message}</p>{/if}
    {#if retryError}<p class="callout tone-bad" role="alert">{retryError}</p>{/if}
    {#if retried}
      <p class="callout tone-ok" role="status" data-inventory-retried>
        {i18n.m.inventory.queue_added}
        <a class="focus-ring font-medium underline" href="#/queue">{i18n.m.onePlan.open_queue}</a>
      </p>
    {/if}
    {#if file.probeError}<p class="callout tone-bad">{t(i18n.m.inventory.probe_failed, { error: file.probeError })}</p>{/if}
    <section class="card p-5 text-label leading-relaxed text-ink-2 sm:p-6" aria-labelledby="inventory-detail-can" data-file-verdict>
      <div class="flex flex-wrap items-center gap-3"><h2 id="inventory-detail-can" class="text-base font-semibold text-ink">{i18n.m.onePlan.can_it}</h2><span class="badge {row.eligible ? 'tone-accent' : 'tone-muted'}">{verdict}</span></div>
      <p id="inventory-detail-verdict" class="mt-2">{row.reason ?? i18n.m.inventory.verdict_probe_hint}</p>
      {#if row.eligible === false && file.libraryId && row.retryJobId == null}
        <p class="mt-2">{t(i18n.m.onePlan.skipped_where, { library: libraryName })} <a class="focus-ring font-medium text-accent underline" href={`#/libraries/${file.libraryId}/configure/files`}>{libraryName} → {i18n.m.librarySummary.topic_files}</a></p>
      {/if}
    </section>
    <section class="card p-5 sm:p-6" aria-labelledby="inventory-detail-facts">
      <h2 id="inventory-detail-facts" class="mb-2 text-base font-semibold">{i18n.m.inventory.file_details}</h2>
      <dl class="grid gap-x-8 text-label sm:grid-cols-2 xl:grid-cols-3">
        <div class="hairline-b flex items-baseline justify-between gap-4 py-3"><dt class="text-ink-3">{i18n.m.inventory.detail_status}</dt><dd class="min-w-0 text-right text-ink-2 wrap-anywhere">{file.status}</dd></div>
        <div class="hairline-b flex items-baseline justify-between gap-4 py-3"><dt class="text-ink-3">{i18n.m.inventory.detail_size}</dt><dd class="min-w-0 text-right text-ink-2 wrap-anywhere">{formatSize(file.sizeBytes)}</dd></div>
        <div class="hairline-b flex items-baseline justify-between gap-4 py-3"><dt class="text-ink-3">{i18n.m.inventory.detail_container}</dt><dd class="min-w-0 text-right text-ink-2 wrap-anywhere">{container ?? '—'}</dd></div>
        {#if file.mediaKind !== 'Audio'}<div class="hairline-b flex items-baseline justify-between gap-4 py-3"><dt class="text-ink-3">{i18n.m.inventory.detail_video}</dt><dd class="min-w-0 text-right text-ink-2 wrap-anywhere">{file.videoCodec ?? '—'}{#if file.width && file.height}<span class="mt-1 block text-caption text-ink-3">{file.width} × {file.height}</span>{/if}</dd></div>{/if}
        {#if file.mediaKind !== 'Image'}
          <div class="hairline-b flex items-baseline justify-between gap-4 py-3"><dt class="text-ink-3">{i18n.m.inventory.detail_audio}</dt><dd class="min-w-0 text-right text-ink-2 wrap-anywhere">{file.audioCodecs ?? '—'}{#if file.audioTrackCount !== null}{plural(file.audioTrackCount, i18n.m.inventory.audio_tracks_one, i18n.m.inventory.audio_tracks, file.audioTrackCount.toLocaleString())}{/if}{#if file.audioLanguages}<span class="mt-1 block text-caption text-ink-3">{languageList(file.audioLanguages, i18n.m.inventory.unknown_language)}</span>{/if}</dd></div>
          <div class="hairline-b flex items-baseline justify-between gap-4 py-3"><dt class="text-ink-3">{i18n.m.inventory.detail_subtitles}</dt><dd class="min-w-0 text-right text-ink-2 wrap-anywhere">{file.subtitleTrackCount ?? '—'}</dd></div>
          <div class="hairline-b flex items-baseline justify-between gap-4 py-3"><dt class="text-ink-3">{i18n.m.inventory.detail_duration}</dt><dd class="min-w-0 text-right text-ink-2 wrap-anywhere">{formatDuration(file.durationSeconds)}</dd></div>
        {/if}
      </dl>
      <div class="mt-4 text-caption text-ink-3">{i18n.m.inventory.col_file}<p class="mt-1 font-mono text-micro leading-relaxed wrap-anywhere">{file.relativePath}</p></div>
    </section>
    <section class="card sticky-actions px-4 pt-4 sm:px-6" aria-label={i18n.m.queue.job_actions} data-file-actions>
      <div class="flex flex-wrap justify-end gap-2 *:min-h-(--control-lg) max-sm:*:flex-auto">
        <button class="btn" onclick={onprobe} disabled={probing}><Icon name="search" />{probing ? i18n.m.inventory.probing : file.status === 'Discovered' ? i18n.m.inventory.probe : i18n.m.inventory.reprobe}</button>
        {#if row.eligible}<button class="btn" onclick={onpreview} disabled={probing}><Icon name="play" />{i18n.m.inventory.preview}</button>{/if}
        <!-- A file the rules skip keeps the button, off, and the reason is the verdict above it. -->
        {#if row.eligible}
          <a class="btn btn-primary" href={`#/inventory/optimise/${file.id}`}>{i18n.m.onePlan.open}</a>
        {:else if row.retryJobId != null && !retried}
          {@const retryJobId = row.retryJobId}
          <button class="btn btn-primary" onclick={() => void tryAgain(retryJobId)} disabled={retrying} aria-describedby="inventory-detail-verdict" data-inventory-try-again>
            <Icon name="retry" />{retrying ? i18n.m.inventory.queueing : i18n.m.onePlan.try_again}
          </button>
        {:else}
          <button class="btn btn-primary" disabled aria-describedby="inventory-detail-verdict">{i18n.m.onePlan.open}</button>
        {/if}
      </div>
    </section>
  {/if}
  <a class="btn" href="#/inventory"><Icon name="arrow-left" />{i18n.m.nav.inventory}</a>
</div>

{#snippet meta()}
  {#if file}
    <span>{libraryName}{#if file.mediaKind && file.mediaKind !== 'Unknown'}{` · ${file.mediaKind}`}{/if}</span>
    <span>{formatSize(file.sizeBytes)}</span>{#if container}<span>{container}</span>{/if}{#if file.durationSeconds !== null}<span>{formatDuration(file.durationSeconds)}</span>{/if}
    {#if fieldShownFirst}
      <span class="inline-flex items-center gap-1.5">
        <Chip><span data-interlaced-tag>{i18n.m.inventory.tag_interlaced}</span></Chip>
        <InfoTip label={i18n.m.inventory.field_order_label} text={fieldShownFirst === 'unstated'
          ? t(i18n.m.inventory.interlaced_tip_code_only, { code: file.fieldOrder ?? '' })
          : t(i18n.m.inventory.interlaced_tip, { order: fieldShownFirst === 'top' ? i18n.m.inventory.field_order_top : i18n.m.inventory.field_order_bottom, code: file.fieldOrder ?? '' })} />
      </span>
    {/if}
  {/if}
{/snippet}
