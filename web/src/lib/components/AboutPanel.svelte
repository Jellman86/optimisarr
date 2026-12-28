<script lang="ts">
  import { tick } from 'svelte'
  import { api, type Health, type Stats, type ToolCheck } from '../api'
  import { copyText } from '../clipboard'
  import { contributors } from '../contributors'
  import { formatSize, formatVersionLabel, isSemverVersion, shortToolVersion } from '../format'
  import { AVAILABLE_LOCALES, i18n, plural, t, type LocaleCode } from '../i18n/i18n.svelte'
  import { activity } from '../stores/activity.svelte'
  import { router, theme } from '../stores/ui.svelte'
  import BrandCanvas from './BrandCanvas.svelte'
  import ConfigSection from './ConfigSection.svelte'
  import Icon from './Icon.svelte'
  import LanguageFlag from './LanguageFlag.svelte'

  const REPO_URL = 'https://github.com/Jellman86/optimisarr'
  const gitHash = typeof __GIT_HASH__ === 'string' ? __GIT_HASH__ : 'unknown'

  let panelEl = $state<HTMLDivElement | null>(null)
  let copyButton = $state<HTMLButtonElement | null>(null)
  let manualCopy = $state<HTMLTextAreaElement | null>(null)
  let health = $state<Health | null>(null)
  let stats = $state<Stats | null>(null)
  let tools = $state<ToolCheck[] | null>(null)
  let copyState = $state<'idle' | 'copied' | 'failed'>('idle')
  let lastDiagnostics = $state('')
  let copyTimer: ReturnType<typeof setTimeout> | null = null
  // The language in use, or the one just chosen while its text is still on the way.
  let chosenLocale = $derived(i18n.locale)
  let languageFailed = $state(false)

  $effect(() => {
    let alive = true
    api.health()
      .then((result) => { if (alive) health = result })
      .catch(() => {})
    api.stats()
      .then((result) => { if (alive) stats = result })
      .catch(() => {})
    api.tools()
      .then((result) => { if (alive) tools = result })
      .catch(() => {})
    return () => {
      alive = false
      if (copyTimer) clearTimeout(copyTimer)
    }
  })

  async function chooseLanguage(code: LocaleCode) {
    chosenLocale = code
    languageFailed = false
    // Let the choice reach the page first, so that undoing it moves the radio back too.
    await tick()
    if (await i18n.set(code)) return
    chosenLocale = i18n.locale
    languageFailed = true
  }

  const isSemver = $derived(isSemverVersion(health?.version))
  const versionLabel = $derived(formatVersionLabel(health?.version))
  const commitUrl = $derived(
    gitHash && gitHash !== 'unknown'
      ? `${REPO_URL}/commit/${gitHash}`
      : `${REPO_URL}/commits`,
  )
  // Note: `:dev` images currently report the last released version number without a suffix.
  const releasesUrl = $derived(
    isSemver && versionLabel
      ? `${REPO_URL}/releases/tag/${versionLabel}`
      : `${REPO_URL}/releases`,
  )

  const requiredTools = $derived((tools ?? []).filter((tool) => tool.required))
  const missingRequiredCount = $derived(requiredTools.filter((tool) => !tool.available).length)
  const hasServerSummary = $derived(Boolean(stats && (stats.filesOptimised > 0 || stats.discoveredFiles > 0)))
  const serverReachable = $derived(health !== null)

  function detectedToolVersion(match: string): string | null {
    const found = (tools ?? []).find((tool) => tool.available && tool.name.toLowerCase() === match)
    return shortToolVersion(found?.version)
  }

  const pipeline = $derived([
    {
      step: '01',
      icon: 'search',
      title: i18n.m.about.step_scan_title,
      desc: i18n.m.about.step_scan_desc,
      metric: stats ? `${i18n.m.about.metric_tracked}: ${stats.discoveredFiles.toLocaleString()}` : null,
    },
    {
      step: '02',
      icon: 'gpu',
      title: i18n.m.about.step_encode_title,
      desc: i18n.m.about.step_encode_desc,
      metric: stats
        ? `${i18n.m.about.metric_active}: ${stats.running.toLocaleString()} · ${i18n.m.about.metric_queued}: ${stats.queued.toLocaleString()}`
        : null,
    },
    {
      step: '03',
      icon: 'check',
      title: i18n.m.about.step_verify_title,
      desc: i18n.m.about.step_verify_desc,
      metric: stats ? `${i18n.m.about.metric_ready}: ${stats.readyToReplace.toLocaleString()}` : null,
    },
    {
      step: '04',
      icon: 'shield-check',
      title: i18n.m.about.step_replace_title,
      desc: i18n.m.about.step_replace_desc,
      metric: stats
        ? `${i18n.m.about.metric_quarantine}: ${stats.inQuarantine.toLocaleString()}${stats.quarantineReclaimableBytes > 0 ? ` (${formatSize(stats.quarantineReclaimableBytes)})` : ''}`
        : null,
    },
  ])

  const stack = $derived([
    { name: 'FFmpeg & libvmaf', role: i18n.m.about.stack_ffmpeg, version: detectedToolVersion('ffmpeg') },
    { name: 'ExifTool', role: i18n.m.about.stack_exiftool, version: detectedToolVersion('exiftool') },
    { name: '.NET 10', role: i18n.m.about.stack_dotnet, version: null },
    { name: 'Svelte 5', role: i18n.m.about.stack_svelte, version: null },
    { name: 'SQLite & EF Core', role: i18n.m.about.stack_sqlite, version: null },
    { name: 'SignalR', role: i18n.m.about.stack_signalr, version: null },
  ])

  const links = $derived([
    { label: i18n.m.about.link_source, href: REPO_URL, note: 'Jellman86/optimisarr' },
    { label: i18n.m.about.link_releases, href: releasesUrl, note: versionLabel ?? i18n.m.about.link_releases_note },
    { label: i18n.m.about.link_docs, href: `${REPO_URL}/blob/main/docs/index.md`, note: 'docs/' },
    { label: i18n.m.about.link_issues, href: `${REPO_URL}/issues`, note: i18n.m.about.link_issues_note },
    { label: i18n.m.about.link_license, href: `${REPO_URL}/blob/main/LICENSE`, note: 'GPL-3.0' },
  ])

  const copyAnnouncement = $derived(
    copyState === 'copied'
      ? i18n.m.about.diagnostics_copied
      : copyState === 'failed'
        ? i18n.m.about.diagnostics_failed
        : '',
  )

  function initials(login: string): string {
    return login.replace(/[^a-zA-Z0-9]/g, '').slice(0, 2).toUpperCase()
  }

  // Always English so pasted diagnostics read cleanly in upstream issue reports.
  function diagnosticsText(): string {
    const lines = [
      `Optimisarr: ${versionLabel ?? 'unavailable'}${health?.version && health.version !== versionLabel ? ` (${health.version})` : ''}`,
      `Build: ${gitHash}`,
      `Health endpoint: ${health?.status ?? 'unreachable'}`,
      `Checked: ${new Date().toISOString()}`,
      `Locale: ${i18n.locale}`,
      `Theme: ${theme.mode} / ${theme.scheme}`,
      `Browser: ${typeof navigator !== 'undefined' ? navigator.userAgent : 'unknown'}`,
    ]
    if (tools && tools.length > 0) {
      lines.push(
        `Tools: ${tools.map((tool) => `${tool.name}=${tool.available ? (tool.version ? `ok (${tool.version})` : 'ok') : 'missing'}`).join(', ')}`,
      )
    }
    return lines.join('\n')
  }

  async function copyDiagnostics() {
    if (copyTimer) clearTimeout(copyTimer)
    const text = diagnosticsText()
    lastDiagnostics = text
    try {
      await copyText(text, panelEl)
      copyState = 'copied'
      copyTimer = setTimeout(() => { copyState = 'idle' }, 2500)
    } catch {
      // Keep the manual copy box open until the user copies successfully or dismisses it.
      copyState = 'failed'
      await tick()
      manualCopy?.focus()
      manualCopy?.select()
      // Selecting scrolls to the end, which would hide the version on the first line.
      if (manualCopy) manualCopy.scrollTop = 0
    }
  }

  async function closeManualCopy() {
    copyState = 'idle'
    await tick()
    copyButton?.focus()
  }
</script>

<div bind:this={panelEl} class="min-w-0 space-y-5">
  <section
    class="card relative overflow-hidden p-5 sm:p-6"
    style="background-image: radial-gradient(circle at 0% 0%, var(--accent-soft), transparent 52%);"
    aria-labelledby="about-identity-heading"
  >
    <div class="flex flex-col gap-5 sm:flex-row sm:items-center sm:justify-between">
      <div class="flex min-w-0 items-center gap-4">
        <div class="flex-none" aria-hidden="true">
          <BrandCanvas
            working={activity.brandWorking}
            dark={theme.isDark}
            scheme={theme.scheme}
            class="h-16 w-16 sm:h-20 sm:w-20"
          />
        </div>
        <div class="min-w-0">
          <div class="flex flex-wrap items-center gap-2">
            <h2 id="about-identity-heading" class="text-display font-bold tracking-tight text-ink">Optimisarr</h2>
            {#if versionLabel}
              <span class="badge tone-accent font-mono tabular-nums">{versionLabel}</span>
            {/if}
          </div>
          <p class="mt-1 max-w-2xl text-sm leading-relaxed text-ink-2">{i18n.m.about.tagline}</p>
        </div>
      </div>

      <div class="flex flex-none flex-col items-stretch sm:items-end">
        <button bind:this={copyButton} type="button" class="btn w-full whitespace-nowrap sm:w-auto" onclick={copyDiagnostics}>
          <Icon
            name={copyState === 'failed' ? 'warning' : copyState === 'copied' ? 'check' : 'copies'}
            class="h-4 w-4"
          />
          {#if copyState === 'copied'}
            {i18n.m.about.diagnostics_copied}
          {:else if copyState === 'failed'}
            {i18n.m.about.diagnostics_failed}
          {:else}
            {i18n.m.about.copy_diagnostics}
          {/if}
        </button>
        <span class="sr-only" role="status" aria-live="polite">{copyAnnouncement}</span>
      </div>
    </div>

    {#if copyState === 'failed' && lastDiagnostics}
      <div class="surface-sunken mt-4 p-3.5" data-testid="about-diagnostics-fallback">
        <div class="flex items-start justify-between gap-3">
          <label for="about-diagnostics-text" class="text-caption text-ink-2">{i18n.m.about.diagnostics_manual_hint}</label>
          <button type="button" class="btn flex-none" onclick={closeManualCopy}>{i18n.m.common.close}</button>
        </div>
        <textarea
          bind:this={manualCopy}
          id="about-diagnostics-text"
          class="input mt-2 w-full resize-y font-mono text-caption"
          rows="11"
          readonly
          spellcheck="false"
          value={lastDiagnostics}
        ></textarea>
      </div>
    {/if}

    {#if hasServerSummary && stats}
      <div class="hairline-t mt-5 flex flex-wrap items-baseline justify-between gap-x-6 gap-y-2 pt-4">
        <p class="text-xl font-semibold tracking-tight text-accent-strong tabular-nums" data-testid="about-space-freed">
          {t(i18n.m.dashboard.savings_freed, { size: formatSize(stats.bytesSaved) })}
        </p>
        <div class="flex flex-wrap items-center gap-x-4 gap-y-1 text-xs text-ink-2 tabular-nums">
          <span>{i18n.m.about.metric_optimised}: <strong class="font-semibold text-ink">{stats.filesOptimised.toLocaleString()}</strong></span>
          <span>{i18n.m.about.metric_libraries}: <strong class="font-semibold text-ink">{stats.libraries.toLocaleString()}</strong></span>
          <span>{i18n.m.about.metric_tracked}: <strong class="font-semibold text-ink">{stats.discoveredFiles.toLocaleString()}</strong></span>
        </div>
      </div>
    {/if}

    <dl class="mt-4 grid grid-cols-2 gap-3 text-sm lg:grid-cols-4">
      <div class="surface-sunken px-3.5 py-3">
        <dt class="text-caption text-ink-3">{i18n.m.about.version_label}</dt>
        <dd class="mt-1 font-mono text-ink tabular-nums">
          {health?.version || i18n.m.about.version_unknown}
        </dd>
      </div>
      <div class="surface-sunken px-3.5 py-3">
        <dt class="text-caption text-ink-3">{i18n.m.about.build_label}</dt>
        <dd class="mt-1 font-mono">
          <a
            href={commitUrl}
            target="_blank"
            rel="noopener noreferrer"
            class="focus-ring inline-flex items-center gap-1 rounded text-accent hover:underline"
          >
            {gitHash}
            <Icon name="arrow-up-right" class="h-3.5 w-3.5" />
          </a>
        </dd>
      </div>
      <div class="surface-sunken px-3.5 py-3">
        <dt class="text-caption text-ink-3">{i18n.m.about.status_label}</dt>
        <dd class="mt-1">
          <span class="badge {serverReachable ? 'tone-ok' : 'tone-warn'}">
            {serverReachable ? i18n.m.about.status_reachable : i18n.m.about.status_unreachable}
          </span>
        </dd>
      </div>
      <div class="surface-sunken px-3.5 py-3">
        <dt class="text-caption text-ink-3">{i18n.m.about.license_label}</dt>
        <dd class="mt-1">
          <a
            href="{REPO_URL}/blob/main/LICENSE"
            target="_blank"
            rel="noopener noreferrer"
            class="focus-ring inline-flex items-center gap-1 rounded text-ink hover:text-accent hover:underline"
          >
            GNU GPL v3.0
            <Icon name="arrow-up-right" class="h-3.5 w-3.5" />
          </a>
        </dd>
      </div>
    </dl>
  </section>

  <ConfigSection
    id="about-pipeline"
    title={i18n.m.about.pipeline_title}
    description={i18n.m.about.safety_promise}
  >
    <ol class="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
      {#each pipeline as item, index (item.step)}
        <li class="surface-sunken relative flex flex-col gap-2 p-4">
          <div class="flex items-center justify-between gap-2">
            <span class="flex h-8 w-8 items-center justify-center rounded-lg bg-accent-soft text-accent-strong" aria-hidden="true">
              <Icon name={item.icon} class="h-4 w-4" />
            </span>
            <span class="font-mono text-micro font-semibold text-ink-3 tabular-nums" aria-hidden="true">{item.step}</span>
          </div>
          <p class="text-sm font-semibold text-ink">{item.title}</p>
          <p class="text-caption leading-relaxed text-ink-3">{item.desc}</p>
          {#if item.metric}
            <p class="mt-auto pt-1 font-mono text-micro text-ink-2 tabular-nums">{item.metric}</p>
          {/if}
          {#if index < pipeline.length - 1}
            <span
              class="pointer-events-none absolute -right-2.5 top-1/2 z-10 hidden h-5 w-5 -translate-y-1/2 items-center justify-center rounded-full bg-panel text-ink-3 lg:flex"
              aria-hidden="true"
            >
              <Icon name="arrow-right" class="h-3 w-3" />
            </span>
          {/if}
        </li>
      {/each}
    </ol>
  </ConfigSection>

  {#if missingRequiredCount > 0}
    <div
      class="callout tone-warn flex flex-wrap items-center justify-between gap-3"
      role="alert"
      data-testid="about-missing-tools"
    >
      <p class="text-sm">
        {plural(missingRequiredCount, i18n.m.about.runtime_missing_one, i18n.m.about.runtime_missing_other)}
      </p>
      <button type="button" class="btn" onclick={() => router.go('/settings/system')}>
        {i18n.m.about.open_system}
      </button>
    </div>
  {/if}

  <div class="grid min-w-0 gap-5 lg:grid-cols-2">
    <ConfigSection
      id="about-credits"
      title={i18n.m.about.credits_title}
      description={i18n.m.about.credits_desc}
    >
      <div class="grid grid-cols-1 gap-2 sm:grid-cols-2">
        {#each contributors as person (person.login)}
          <a
            href="https://github.com/{person.login}"
            target="_blank"
            rel="noopener noreferrer"
            class="surface-sunken focus-ring flex min-w-0 items-center gap-2.5 rounded-field px-3 py-2 text-xs transition-colors hover:bg-lit"
          >
            <span
              class="flex h-7 w-7 flex-none items-center justify-center rounded-full font-mono text-micro font-bold {person.role === 'maintainer' ? 'bg-accent-soft text-accent-strong' : 'bg-raised text-ink-2'}"
              aria-hidden="true"
            >{initials(person.login)}</span>
            <span class="min-w-0 flex-1">
              <span class="block truncate font-semibold text-ink">{person.login}</span>
              <span class="block truncate text-micro text-ink-3">
                {person.role === 'maintainer'
                  ? i18n.m.about.role_maintainer
                  : person.role === 'code'
                    ? i18n.m.about.role_code
                    : i18n.m.about.role_testing}
              </span>
            </span>
          </a>
        {/each}
      </div>
    </ConfigSection>

    <ConfigSection
      id="about-links"
      title={i18n.m.about.links_title}
      description={i18n.m.about.links_desc}
    >
      <ul class="divide-y divide-line-soft">
        {#each links as link (link.href)}
          <li>
            <a
              href={link.href}
              target="_blank"
              rel="noopener noreferrer"
              class="focus-ring-inset -mx-2 flex items-center justify-between gap-3 rounded-md px-2 py-2.5 text-sm transition-colors hover:bg-lit"
            >
              <span class="font-medium text-ink">{link.label}</span>
              <span class="flex items-center gap-1.5 text-caption text-ink-3">
                <span class="hidden sm:inline">{link.note}</span>
                <Icon name="arrow-up-right" class="h-3.5 w-3.5 flex-none" />
              </span>
            </a>
          </li>
        {/each}
      </ul>

      {#if missingRequiredCount === 0}
        <div class="mt-2">
          <button
            type="button"
            class="focus-ring inline-flex items-center gap-1.5 rounded text-xs font-medium text-accent hover:underline"
            onclick={() => router.go('/settings/system')}
          >
            {i18n.m.about.open_system}
            <Icon name="arrow-right" class="h-3.5 w-3.5" />
          </button>
        </div>
      {/if}

      <div class="hairline-t mt-4 pt-4">
        <h3 class="text-caption font-semibold text-ink-3">{i18n.m.about.stack_title}</h3>
        <dl class="mt-2.5 grid grid-cols-1 gap-x-4 gap-y-2 sm:grid-cols-2">
          {#each stack as item (item.name)}
            <div class="min-w-0">
              <dt class="flex flex-wrap items-baseline gap-1.5 text-xs font-semibold text-ink">
                <span>{item.name}</span>
                {#if item.version}
                  <span class="font-mono text-micro font-normal text-ink-3 tabular-nums">{item.version}</span>
                {/if}
              </dt>
              <dd class="text-caption text-ink-3">{item.role}</dd>
            </div>
          {/each}
        </dl>
      </div>
    </ConfigSection>
  </div>

  <ConfigSection
    id="about-languages"
    title={t(i18n.m.about.languages_title, { count: AVAILABLE_LOCALES.length })}
    description={i18n.m.about.languages_desc}
  >
    <div
      class="grid grid-cols-2 gap-2 sm:grid-cols-3 lg:grid-cols-4"
      role="radiogroup"
      aria-labelledby="about-languages-heading"
    >
      {#each AVAILABLE_LOCALES as locale (locale.code)}
        {@const active = locale.code === chosenLocale}
        <label class="choice touch-target flex min-w-0 items-center gap-2 rounded-field px-3 py-2 text-xs {active ? 'choice-selected' : 'text-ink'}">
          <input
            class="radio"
            type="radio"
            name="about-language"
            value={locale.code}
            checked={active}
            onchange={() => chooseLanguage(locale.code)}
          />
          <LanguageFlag code={locale.code} />
          <span class="truncate font-medium">{locale.name}</span>
        </label>
      {/each}
    </div>
    {#if languageFailed}<p class="callout tone-bad mt-3" role="alert">{i18n.m.about.languages_failed}</p>{/if}
  </ConfigSection>
</div>
