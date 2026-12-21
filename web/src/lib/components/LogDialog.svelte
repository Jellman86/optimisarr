<script lang="ts">
  // One log, read like a page: attempts in order, problems marked with a symbol and a word as well
  // as a colour, and each command's output folded under it. Used for a job's log and the server's.
  // Log text is always drawn as text, never as markup: much of it comes from file names and tools.
  import { tick } from 'svelte'
  import { api, type LogEntry, type LogPage, type LogQuery, type LogSource } from '../api'
  import { i18n, plural, t } from '../i18n/i18n.svelte'
  import { groupAttempts, highlight, logCategory, type LogAttempt } from '../job-log'
  import { modal } from '../modal'
  import ActionMenu from './ActionMenu.svelte'
  import Banner from './Banner.svelte'
  import Icon from './Icon.svelte'
  import OkMark from './OkMark.svelte'
  import Segmented from './Segmented.svelte'

  let { source, name = '', live = false, onclose }: {
    source: LogSource
    /** The job's title. The server log has none. */
    name?: string
    /** More lines are expected, so keep looking for them. */
    live?: boolean
    onclose: () => void
  } = $props()

  const PAGE = 500
  const MOST_ON_SCREEN = 5000
  const FOLLOW_EVERY_MS = 2000
  const id = $props.id()

  let shown = $state<'all' | 'problems'>('all')
  let typed = $state('')
  let search = $state('')
  let hideNames = $state(false)

  let entries = $state.raw<LogEntry[]>([])
  let logState = $state<LogPage['state'] | null>(null)
  let earlierText = $state<string | null>(null)
  let start = $state<string | null>(null)
  let end: string | null = null
  let hasEarlier = $state(false)
  let problems = $state(0)
  let loading = $state(true)
  let loadingEarlier = $state(false)
  let error = $state<string | null>(null)
  let following = $state(true)
  let copied = $state(false)
  let actionError = $state<string | null>(null)
  let scroller = $state<HTMLElement | null>(null)

  // Each change of filter starts a new reading of the log; answers to an older one are ignored.
  let reading = 0
  let wasHidingNames = false

  const job = $derived(typeof source === 'object' && 'job' in source ? source.job : null)
  const workerId = $derived(typeof source === 'object' && 'worker' in source ? source.worker : null)
  const title = $derived(source === 'server' ? i18n.m.log.server_title : workerId !== null ? (name || i18n.m.log.worker_title) : name || i18n.m.log.title)
  const attempts = $derived(job === null ? [] : groupAttempts(entries))
  const serverItems = $derived(job === null ? groupAttempts(entries).flatMap(attempt => attempt.items) : [])
  const query = $derived<LogQuery>({ problems: shown === 'problems', q: search.trim() || undefined, hideNames: hideNames || undefined })

  $effect(() => {
    const value = typed
    const timer = window.setTimeout(() => (search = value), 250)
    return () => window.clearTimeout(timer)
  })

  $effect(() => {
    const wanted = query
    const current = ++reading
    void load(wanted, current)
  })

  async function load(wanted: LogQuery, current: number) {
    loading = true
    error = null
    // Only clear already-rendered text when Hide file names is turned on, so a failed reload never
    // leaves unhidden names visible while a busy live log already hiding names does not flash blank.
    if (wanted.hideNames && !wasHidingNames) {
      entries = []
      earlierText = null
      start = null
      end = null
      hasEarlier = false
    }
    wasHidingNames = Boolean(wanted.hideNames)
    try {
      const page = await api.logEntries(source, { ...wanted, limit: PAGE })
      if (current !== reading) return
      await replaceWith(page)
    } catch (cause) {
      if (current === reading) error = message(cause)
    } finally {
      if (current === reading) loading = false
    }
  }

  async function replaceWith(page: LogPage) {
    entries = page.entries
    logState = page.state
    earlierText = page.earlierText
    start = page.start
    end = page.end
    hasEarlier = page.hasEarlier
    problems = page.problems
    following = true
    await toLatest()
  }

  // One request at a time, and none while the tab is in the background.
  $effect(() => {
    if (!live) return
    let stopped = false
    let timer: number | undefined
    const next = async () => {
      if (!document.hidden && !loading && !loadingEarlier) await loadNew()
      if (!stopped) timer = window.setTimeout(next, FOLLOW_EVERY_MS)
    }
    timer = window.setTimeout(next, FOLLOW_EVERY_MS)
    return () => { stopped = true; window.clearTimeout(timer) }
  })

  // The last lines of a job are often written as it finishes, so look once more when it does.
  let wasLive = false
  $effect(() => {
    if (wasLive && !live) void loadNew()
    wasLive = live
  })

  async function loadNew() {
    const current = reading
    try {
      const page = await api.logEntries(source, { ...query, after: end ?? undefined, limit: end ? 2000 : PAGE })
      if (current !== reading) return
      error = null
      if (end === null || page.restarted) {
        if (page.entries.length > 0 || page.state !== logState || page.restarted) await replaceWith(page)
        return
      }
      // More arrived than one page holds: start again from the end rather than leave a gap.
      if (page.hasEarlier) { await load(query, current); return }
      end = page.end ?? end
      problems += page.problems
      if (page.entries.length === 0) return
      const all = [...entries, ...page.entries]
      if (following && all.length > MOST_ON_SCREEN) {
        await load(query, current)
        return
      }
      entries = all
      if (following) await toLatest()
    } catch (cause) {
      if (current === reading) error = message(cause)
    }
  }

  async function loadEarlier() {
    if (!start || loadingEarlier) return
    const current = reading
    loadingEarlier = true
    try {
      const page = await api.logEntries(source, { ...query, before: start, limit: PAGE })
      if (current !== reading) return
      if (page.restarted) { await replaceWith(page); return }
      const fromEnd = scroller ? scroller.scrollHeight - scroller.scrollTop : 0
      following = false
      entries = [...page.entries, ...entries]
      start = page.start
      hasEarlier = page.hasEarlier
      await tick()
      // Keep the line being read where it was.
      if (scroller) scroller.scrollTop = scroller.scrollHeight - fromEnd
    } catch (cause) {
      if (current === reading) error = message(cause)
    } finally {
      loadingEarlier = false
    }
  }

  async function toLatest() {
    await tick()
    if (scroller) scroller.scrollTop = scroller.scrollHeight
  }

  function onscroll() {
    if (scroller) following = scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight < 40
  }

  async function copy() {
    actionError = null
    copied = false
    try {
      const text = api.logFile(source, query).then(file => file.text())
      // Safari only allows copying while the click is being handled, so it is given the promise.
      if (navigator.clipboard && 'ClipboardItem' in window)
        await navigator.clipboard.write([new ClipboardItem({ 'text/plain': text.then(value => new Blob([value], { type: 'text/plain' })) })])
      else copyWithSelection(await text)
      copied = true
      window.setTimeout(() => (copied = false), 3000)
    } catch (cause) {
      actionError = cause instanceof DOMException ? i18n.m.log.copy_failed : message(cause)
    }
  }

  // Browsers offer the clipboard only over HTTPS, and most home servers are opened over HTTP.
  function copyWithSelection(text: string) {
    const area = document.createElement('textarea')
    area.value = text
    area.setAttribute('readonly', '')
    area.style.cssText = 'position:fixed;opacity:0;pointer-events:none'
    const focused = document.activeElement
    scroller?.append(area)
    area.select()
    const worked = document.execCommand('copy')
    area.remove()
    if (focused instanceof HTMLElement) focused.focus({ preventScroll: true })
    if (!worked) throw new DOMException('Copying was blocked')
  }

  async function download(format: 'text' | 'json') {
    actionError = null
    try {
      const url = URL.createObjectURL(await api.logFile(source, { ...query, format }))
      const link = document.createElement('a')
      link.href = url
      link.download = `optimisarr-${job !== null ? `job-${job}` : workerId !== null ? `worker-${workerId}` : 'server'}.${format === 'json' ? 'jsonl' : 'log'}`
      link.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 1000)
    } catch (cause) {
      actionError = message(cause)
    }
  }

  const message = (cause: unknown) => cause instanceof Error ? cause.message : String(cause)

  const clock = $derived(new Intl.DateTimeFormat(i18n.locale, { hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' }))
  const full = $derived(new Intl.DateTimeFormat(i18n.locale, { dateStyle: 'medium', timeStyle: 'medium' }))
  const day = $derived(new Intl.DateTimeFormat(i18n.locale, { dateStyle: 'medium' }))

  const empty = $derived(
    logState === 'BeforeLogs' ? i18n.m.log.before_logs
    : logState === 'Removed' ? i18n.m.log.removed
    : logState === 'Unavailable' ? i18n.m.log.unavailable
    : logState === 'Available' && (shown === 'problems' || search.trim()) ? i18n.m.log.no_match
    : i18n.m.log.empty)

  const outcomes = $derived({
    completed: i18n.m.log.outcome_completed, ready: i18n.m.log.outcome_ready, failed: i18n.m.log.outcome_failed,
    cancelled: i18n.m.log.outcome_cancelled, waiting: i18n.m.log.outcome_waiting, requeued: i18n.m.log.outcome_requeued,
    interrupted: i18n.m.log.outcome_interrupted, returned: i18n.m.log.outcome_returned,
  })
  const categories = $derived({
    queue: i18n.m.log.cat_queue, encode: i18n.m.log.cat_encode, check: i18n.m.log.cat_check,
    worker: i18n.m.log.cat_worker, replace: i18n.m.log.cat_replace, note: i18n.m.log.cat_note,
  })

  function outcome(attempt: LogAttempt, last: boolean): { text: string; tone: string } | null {
    if (attempt.outcome && attempt.outcome in outcomes)
      return {
        text: outcomes[attempt.outcome],
        tone: attempt.outcome === 'failed' ? 'tone-bad' : ['interrupted', 'waiting', 'returned', 'requeued'].includes(attempt.outcome) ? 'tone-warn' : 'tone-neutral',
      }
    return last && live && attempt.number > 0 ? { text: i18n.m.log.outcome_running, tone: 'tone-accent' } : null
  }
</script>

<dialog class="app-modal h-[calc(100dvh-2rem)] max-h-[min(60rem,calc(100dvh-2rem))]! w-5xl grid-rows-[auto_auto_minmax(0,1fr)_auto] max-sm:m-0! max-sm:h-dvh max-sm:max-h-none! max-sm:w-screen max-sm:max-w-none! max-sm:rounded-none!" use:modal={onclose} aria-labelledby={`${id}-eyebrow ${id}-title`} data-log-dialog>
  <header class="hairline-b flex items-center justify-between gap-4 py-3.5 pr-4 pl-4 sm:pl-6">
    <div class="min-w-0">
      <p id={`${id}-eyebrow`} class="text-caption font-semibold text-ink-3">{job !== null ? `${i18n.m.log.title} · ${job}` : workerId !== null ? i18n.m.log.worker_title : i18n.m.settings.logging_title}</p>
      <h2 id={`${id}-title`} class="line-clamp-2 text-lg leading-snug font-semibold text-ink wrap-anywhere">{title}</h2>
    </div>
    <button type="button" class="btn btn-lg btn-ghost btn-icon flex-none" onclick={onclose} aria-label={i18n.m.log.close}><Icon name="x" /></button>
  </header>

  <div class="hairline-b flex flex-wrap items-center gap-2.5 px-4 py-3 sm:px-6">
    <Segmented label={i18n.m.log.show} value={shown} onselect={value => (shown = value)}
      items={[{ value: 'all', label: i18n.m.log.all }, { value: 'problems', label: i18n.m.log.problems, count: logState === 'Available' ? problems : null }]} />
    <input class="input w-auto min-w-0 flex-[1_1_12rem]" type="search" maxlength="200" placeholder={i18n.m.log.search} aria-label={i18n.m.log.search} bind:value={typed} />
    <div class="flex flex-none items-center gap-2">
      <button
        type="button"
        class="btn btn-icon"
        onclick={copy}
        disabled={loading || (entries.length === 0 && !earlierText)}
        aria-label={copied ? i18n.m.log.copied : i18n.m.log.copy}
        title={copied ? i18n.m.log.copied : i18n.m.log.copy}
      >
        {#if copied}<OkMark class="h-5 w-5" />{:else}<Icon name="copies" class="h-5 w-5" />{/if}
        <span class="sr-only" aria-live="polite">{copied ? i18n.m.log.copied : ''}</span>
      </button>
      <ActionMenu label={i18n.m.log.download} icon="download" disabled={loading || (entries.length === 0 && !earlierText)} items={[
        { label: i18n.m.log.download_text, onSelect: () => download('text') },
        ...(earlierText ? [] : [{ label: i18n.m.log.download_json, onSelect: () => download('json') }]),
      ]} />
    </div>
    {#if job !== null}
      <div class="basis-full">
        <label class="hit-target flex cursor-pointer items-center gap-2 text-sm font-medium text-ink-2">
          <input type="checkbox" class="checkbox" bind:checked={hideNames} aria-describedby={hideNames ? `${id}-names` : undefined} />
          {i18n.m.log.hide_names}
        </label>
        {#if hideNames}<p id={`${id}-names`} class="text-xs leading-relaxed text-ink-3">{i18n.m.log.hide_names_hint}</p>{/if}
      </div>
    {/if}
  </div>

  <!-- svelte-ignore a11y_no_noninteractive_tabindex -->
  <div class="focus-ring-inset relative min-w-0 overflow-auto overscroll-contain bg-sunken pb-3" bind:this={scroller} {onscroll} tabindex="0" role="region" aria-label={title} aria-busy={loading}>
    {#if error}<Banner kind="error" class="m-4">{error} <button type="button" class="focus-ring rounded font-semibold underline" onclick={() => load(query, ++reading)}>{i18n.m.log.retry}</button></Banner>{/if}
    {#if actionError}<Banner kind="error" class="m-4">{actionError}</Banner>{/if}
    {#if earlierText}
      <p class="mx-auto max-w-[60ch] px-6 py-10 text-center text-sm leading-relaxed text-ink-3">{i18n.m.log.earlier}</p>
      <pre class="px-4 pb-4 font-mono text-xs leading-relaxed whitespace-pre-wrap text-ink-2 wrap-anywhere sm:px-6">{earlierText}</pre>
    {:else if entries.length === 0}
      {#if !error}<p class="mx-auto max-w-[60ch] px-6 py-10 text-center text-sm leading-relaxed text-ink-3" role="status">{loading ? i18n.m.log.loading : empty}</p>{/if}
    {:else}
      {#if hasEarlier}<div class="p-3 text-center"><button type="button" class="btn btn-sm btn-ghost" onclick={loadEarlier} disabled={loadingEarlier}>{loadingEarlier ? i18n.m.log.loading : i18n.m.log.load_earlier}</button></div>{/if}
      {#if job === null}
        {@render lines(serverItems, true)}
      {:else}
        {#each attempts as attempt, index (`${attempt.number}#${index}`)}
          {@const result = outcome(attempt, index === attempts.length - 1)}
          <section aria-label={attempt.number === 0 ? i18n.m.log.before_attempt : t(i18n.m.log.attempt, { number: attempt.number })} data-log-attempt={attempt.number}>
            <div class="sticky top-0 z-1 flex flex-wrap items-center gap-x-3 gap-y-1 bg-sunken px-4 py-2.5 text-label text-ink-3 sm:px-6">
              <h3 class="font-semibold text-ink">{attempt.number === 0 ? i18n.m.log.before_attempt : t(i18n.m.log.attempt, { number: attempt.number })}</h3>
              <span>{[day.format(new Date(attempt.startedAt)), attempt.machine === 'Server' ? i18n.m.log.this_server : attempt.machine, attempt.encoder].filter(Boolean).join(' · ')}</span>
              {#if result}<span class="badge {result.tone} ml-auto">{result.text}</span>{/if}
            </div>
            {@render lines(attempt.items, false)}
          </section>
        {/each}
      {/if}
    {/if}
  </div>

  <footer class="hairline-t flex min-h-12 flex-wrap items-center gap-x-4 gap-y-2 px-4 py-2 text-xs text-ink-3 sm:px-6">
    {#if live}
      <span class="flex items-center gap-2"><span class="h-2 w-2 flex-none rounded-full {following ? 'bg-accent' : 'bg-ink-4'}" aria-hidden="true"></span>{following ? i18n.m.log.live : i18n.m.log.paused}</span>
    {/if}
    {#if !following && entries.length > 0}<button type="button" class="btn btn-sm" onclick={() => { following = true; void toLatest() }}>{i18n.m.log.jump}</button>{/if}
    <span class="ml-auto">{i18n.m.log.times}</span>
  </footer>
</dialog>

{#snippet marked(text: string)}{#each highlight(text) as part}{#if part.strong}<strong class="font-semibold text-accent-strong">{part.text}</strong>{:else}{part.text}{/if}{/each}{/snippet}

{#snippet lines(items: LogAttempt['items'], server: boolean)}
  {#each items as item}
    {#if item.type === 'line'}
      {@const problem = item.entry.level}
      <div class="grid grid-cols-[max-content_minmax(0,1fr)] gap-x-3.5 px-4 py-1 font-mono text-xs leading-relaxed text-ink-2 sm:grid-cols-[max-content_7rem_minmax(0,1fr)] sm:px-6 sm:py-0.5 {problem === 'Error' ? 'bg-bad-soft' : problem === 'Warning' ? 'bg-warn-soft' : ''}" data-log-level={problem}>
        <time class="whitespace-nowrap text-ink-4 tabular-nums" datetime={item.entry.time} title={full.format(new Date(item.entry.time))}>{server ? full.format(new Date(item.entry.time)) : clock.format(new Date(item.entry.time))}</time>
        <span class="flex min-w-0 items-center gap-1 font-semibold wrap-anywhere {problem === 'Error' ? 'text-bad-strong' : problem === 'Warning' ? 'text-warn-strong' : 'text-ink-3'}">{#if problem === 'Error'}<Icon name="x" class="h-3 w-3" />{i18n.m.log.error}{:else if problem === 'Warning'}<Icon name="warning" class="h-3 w-3" />{i18n.m.log.warning}{:else}{server ? item.entry.source : categories[logCategory(item.entry.code)]}{/if}</span>
        <span class="min-w-0 whitespace-pre-wrap wrap-anywhere max-sm:col-span-full">{#if !server && item.entry.source !== 'Server'}<span class="text-ink-3">{item.entry.source}:</span>{' '}{/if}{@render marked(item.entry.text)}</span>
      </div>
    {:else}
      <details class="px-4 py-0.5 font-mono text-xs leading-relaxed sm:px-6">
        <summary class="focus-ring w-fit max-w-full cursor-pointer rounded py-0.5 text-accent wrap-anywhere">{item.title}{#if item.lines > 0}<span class="text-ink-3"> · {plural(item.lines, i18n.m.log.lines_one, i18n.m.log.lines_other, item.lines.toLocaleString())}</span>{/if}</summary>
        <pre class="mt-1 mb-2 max-h-96 overflow-auto rounded-lg bg-panel p-3 whitespace-pre-wrap text-ink-2 wrap-anywhere">{item.entries.map(entry => entry.text).join('\n')}</pre>
      </details>
    {/if}
  {/each}
{/snippet}
