<script lang="ts">
  // How much is logged, where, and for how long. A setting held by an environment variable keeps its
  // place and shows the value in use, so nobody has to guess why it cannot be changed.
  import { api, type LoggingSettings, type LogSetting, type Worker } from '../api'
  import { formatSize } from '../format'
  import { i18n, plural, t } from '../i18n/i18n.svelte'
  import Banner from './Banner.svelte'
  import ConfigSection from './ConfigSection.svelte'
  import FolderPicker from './FolderPicker.svelte'
  import LogDialog from './LogDialog.svelte'
  import OkMark from './OkMark.svelte'
  import PresetNumber from './PresetNumber.svelte'
  import Segmented from './Segmented.svelte'
  import SettingRow from './SettingRow.svelte'

  const MB = 1024 * 1024

  // Laid out but not shown while the answer is on its way, so the page below does not move.
  const unset = { source: 'Default', variable: '', variableInvalid: false } as const
  const pending: LoggingSettings = {
    level: { value: 'Normal', ...unset }, folder: { value: '', ...unset }, keepDays: { value: 90, ...unset }, maxMegabytes: { value: 500, ...unset },
    defaultFolder: '', storage: { folder: '', usingFallback: false, unavailable: false, usedBytes: 0 },
  }

  let saved = $state<LoggingSettings | null>(null)
  let level = $state<'Normal' | 'Verbose'>('Normal')
  let folder = $state('')
  let keepDays = $state<number | null>(90)
  let maxMegabytes = $state<number | null>(500)
  let saving = $state(false)
  let error = $state<string | null>(null)
  let message = $state<string | null>(null)
  let picking = $state(false)
  let logOpen = $state(false)
  let workers = $state<Worker[]>([])
  let logWorker = $state<Worker | null>(null)

  $effect(() => { void load() })

  async function load() {
    try {
      const [settings, workerList] = await Promise.all([
        api.loggingSettings(),
        api.workers().catch(() => [] as Worker[]),
      ])
      adopt(settings)
      workers = workerList
      error = null
    }
    catch (cause) { error = cause instanceof Error ? cause.message : String(cause) }
  }

  function adopt(settings: LoggingSettings) {
    saved = settings
    level = settings.level.value
    folder = settings.folder.value
    keepDays = settings.keepDays.value
    maxMegabytes = settings.maxMegabytes.value
  }

  const changes = $derived(saved ? {
    ...(level !== saved.level.value ? { level } : {}),
    ...(folder.trim() !== saved.folder.value ? { folder: folder.trim() } : {}),
    // An emptied box is sent as a value the server refuses, so it explains the range.
    ...(keepDays !== saved.keepDays.value ? { keepDays: keepDays ?? -1 } : {}),
    ...(maxMegabytes !== saved.maxMegabytes.value ? { maxMegabytes: maxMegabytes ?? 0 } : {}),
  } : {})
  const changed = $derived(Object.keys(changes).length > 0)

  async function save() {
    saving = true
    error = null
    message = null
    try {
      adopt(await api.saveLoggingSettings(changes))
      message = i18n.m.settings.logging_saved
    } catch (cause) {
      error = cause instanceof Error ? cause.message : String(cause)
    } finally {
      saving = false
    }
  }

  const locked = (setting: LogSetting<unknown>) => setting.source === 'Environment'
  const reason = (setting: LogSetting<unknown>) =>
    locked(setting) ? t(i18n.m.settings.set_by_variable, { variable: setting.variable })
    : setting.variableInvalid ? t(i18n.m.settings.variable_invalid, { variable: setting.variable }) : null
  const days = (count: number) => plural(count, i18n.m.settings.logging_days_one, i18n.m.settings.logging_days_other, count.toLocaleString())
</script>

<ConfigSection id="logging" title={i18n.m.settings.logging_title} description={i18n.m.settings.logging_desc}>
  {#if error}<Banner kind="error" class="mb-4">{error}</Banner>{/if}
  {#if saved || !error}
    {@const shown = saved ?? pending}
    {#if !saved}<p class="sr-only" role="status">{i18n.m.common.loading_short}</p>{/if}
    <div class:invisible={!saved} inert={!saved}>
    {#if shown.storage.unavailable}
      <Banner kind="error" class="mb-4">{i18n.m.log.unavailable}</Banner>
    {:else if shown.storage.usingFallback}
      <Banner kind="warn" class="mb-4">{t(i18n.m.settings.logging_fallback, { folder: shown.folder.value, fallback: shown.storage.folder })}</Banner>
    {/if}

    <SettingRow label={i18n.m.settings.logging_level} sentence={i18n.m.settings.logging_level_hint} changed={level !== shown.level.value} disabledReason={reason(shown.level)}>
      <Segmented label={i18n.m.settings.logging_level} value={level} onselect={value => (level = value)} items={[
        { value: 'Normal', label: i18n.m.settings.logging_normal, disabled: locked(shown.level) },
        { value: 'Verbose', label: i18n.m.settings.logging_verbose, disabled: locked(shown.level) },
      ]} />
    </SettingRow>

    <SettingRow label={i18n.m.settings.logging_folder} sentence={i18n.m.settings.logging_folder_hint} controlId="logging-folder" changed={folder.trim() !== shown.folder.value} disabledReason={reason(shown.folder)}>
      <div class="flex gap-2">
        <input id="logging-folder" class="input min-w-0 flex-1 font-mono" spellcheck="false" autocomplete="off" bind:value={folder} disabled={locked(shown.folder)} />
        {#if !locked(shown.folder)}<button type="button" class="btn flex-none" onclick={() => (picking = true)}>{i18n.m.setup.browse}</button>{/if}
      </div>
      {#if !locked(shown.folder) && folder.trim() !== shown.defaultFolder}
        <button type="button" class="focus-ring hit-target mt-1 rounded text-xs font-medium text-accent underline" onclick={() => (folder = shown.defaultFolder)}>{i18n.m.settings.logging_folder_default}</button>
      {/if}
    </SettingRow>

    <SettingRow label={i18n.m.settings.logging_keep} sentence={i18n.m.settings.logging_keep_hint} controlId="logging-keep" changed={keepDays !== shown.keepDays.value} disabledReason={reason(shown.keepDays)}>
      <PresetNumber id="logging-keep" label={i18n.m.settings.logging_keep} bind:value={keepDays} min={1} max={3650} customLabel={i18n.m.settings.logging_custom_days} disabled={locked(shown.keepDays)}
        options={[...[7, 30, 90, 365].map(value => ({ value, label: days(value) })), { value: 0, label: i18n.m.settings.logging_until_deleted }]} />
    </SettingRow>

    <SettingRow label={i18n.m.settings.logging_max} sentence={i18n.m.settings.logging_max_hint} controlId="logging-max" changed={maxMegabytes !== shown.maxMegabytes.value} disabledReason={reason(shown.maxMegabytes)}>
      <PresetNumber id="logging-max" label={i18n.m.settings.logging_max} bind:value={maxMegabytes} min={50} max={102400} customLabel={i18n.m.settings.logging_custom_mb} disabled={locked(shown.maxMegabytes)}
        options={[250, 500, 1024, 2048, 5120].map(value => ({ value, label: formatSize(value * MB) }))} />
      <p class="mt-2 text-xs text-ink-3">{t(i18n.m.settings.logging_used, { used: formatSize(shown.storage.usedBytes) })}</p>
    </SettingRow>

    <SettingRow label={i18n.m.settings.logging_server} sentence={i18n.m.settings.logging_server_hint}>
      <button type="button" class="btn" onclick={() => (logOpen = true)} aria-label={`${i18n.m.log.open}: ${i18n.m.settings.logging_server}`}>{i18n.m.log.open}</button>
    </SettingRow>

    {#if workers.length > 0}
      <SettingRow label={i18n.m.settings.logging_workers} sentence={i18n.m.settings.logging_workers_hint}>
        <div class="flex flex-wrap gap-2" data-worker-log-buttons>
          {#each workers as worker (worker.id)}
            <button type="button" class="btn" onclick={() => (logWorker = worker)} aria-label={`${i18n.m.log.open}: ${worker.name}`}>{worker.name}</button>
          {/each}
        </div>
      </SettingRow>
    {/if}

    {#if changed || message}
      <div class="hairline-t mt-4 flex flex-wrap items-center justify-end gap-2 pt-4">
        {#if message && !changed}<span class="mr-auto inline-flex items-center gap-1.5 text-sm text-ink-2" role="status"><OkMark />{message}</span>{/if}
        {#if changed}
          <button type="button" class="btn btn-ghost" onclick={() => { adopt(saved!); error = null }} disabled={saving}>{i18n.m.settings.discard}</button>
          <button type="button" class="btn btn-primary" onclick={save} disabled={saving}>{saving ? i18n.m.settings.saving : i18n.m.settings.save_changes}</button>
        {/if}
      </div>
    {/if}
    </div>
  {/if}
</ConfigSection>

{#if picking}<FolderPicker initialPath={folder} onSelect={path => { folder = path; picking = false }} onClose={() => (picking = false)} />{/if}
{#if logOpen}<LogDialog source="server" live onclose={() => (logOpen = false)} />{/if}
{#if logWorker}<LogDialog source={{ worker: logWorker.id }} name={logWorker.name} live={logWorker.online} onclose={() => (logWorker = null)} />{/if}
