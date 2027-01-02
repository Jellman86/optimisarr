<script lang="ts">
  import InfoTip from '../components/InfoTip.svelte'
  import { tick } from 'svelte'
  import {
    api,
    type EncoderCapability,
    type Settings,
    type SuperResolutionEngine,
    type SuperResolutionSettings,
    type SuperResolutionStatus,
    type SuperResolutionProbe,
    type TimedCleanupPreview,
    type ActivityWatcher,
    type ActivityWatcherType,
    type SaveActivityWatcher,
    type NotificationTarget,
    type NotificationType,
    type SaveNotificationTarget,
    type ArrConnection,
    type ArrConnectionType,
    type ArrTracking,
    type SaveArrConnection,
    type ConnectionTestResult,
    type PlexDiscoveredServer,
  } from '../api'
  import { encoderFormats } from '../encoder-support'
  import { formatSize, formatVersionLabel } from '../format'
  import { isPossibleChoice, noiseLevelsFor, scaleName, scalesFor, toPossibleChoice, withSaved } from '../upscale-choices'
  // `t` is aliased to `tr` here because this component already uses `t`/`c`/`w` as local
  // names for notification-target, connection, and watcher records.
  import { i18n, plural, t as tr } from '../i18n/i18n.svelte'
  import { counts } from '../stores/counts.svelte'
  import { brandAsset } from '../brand-style'
  import { colourSchemes } from '../theme'
  import { router, theme } from '../stores/ui.svelte'
  import { SETTINGS_ROOM_PATHS, settingsRoomFromPath, type SettingsRoomKey } from '../route-meta'
  import { setup } from '../stores/setup.svelte'
  import Toggle from '../components/Toggle.svelte'
  import OptionalNumber from '../components/OptionalNumber.svelte'
  import SettingRow from '../components/SettingRow.svelte'
  import Icon from '../components/Icon.svelte'
  import OkMark from '../components/OkMark.svelte'
  import Banner from '../components/Banner.svelte'
  import Breadcrumbs from '../components/Breadcrumbs.svelte'
  import PageHeader from '../components/PageHeader.svelte'
  import ConfigSection from '../components/ConfigSection.svelte'
  import ToolsPanel from '../components/ToolsPanel.svelte'
  import WorkersPanel from '../components/WorkersPanel.svelte'
  import LoggingPanel from '../components/LoggingPanel.svelte'
  import ArrWebhookPanel from '../components/ArrWebhookPanel.svelte'
  import AboutPanel from '../components/AboutPanel.svelte'

  // Settings is a set of rooms rather than a strip of tabs. The landing page is a grouped list,
  // one row per room, and each row reports what that room is currently set to — so
  // "is Plex still connected?" and "is anything reclaimable?" are answered without opening
  // anything. Opening a room gives that section the page to itself.
  //
  // A tab strip could not do the reporting, and its numbered sections implied a sequence
  // that never existed: nobody configures their encoder before their notifications because
  // it happens to be numbered lower.
  type RoomKey = SettingsRoomKey

  const ROOM_ICONS: Record<RoomKey, string> = {
    encoding: 'gpu', superResolution: 'film', files: 'shield-check', servers: 'tv', downloads: 'download',
    notifications: 'bell', workers: 'server', system: 'sliders', about: 'info',
  }

  const gitHash = typeof __GIT_HASH__ === 'string' ? __GIT_HASH__ : 'unknown'
  let appVersion = $state<string | null>(null)
  $effect(() => {
    api.health().then((health) => (appVersion = health.version)).catch(() => {})
  })
  let aboutRoomState = $derived.by(() => {
    const label = formatVersionLabel(appVersion)
    return label ? `${label} · ${gitHash}` : tr(i18n.m.app.build, { hash: gitHash })
  })

  // Setup shows one room's forms inside its own page, without the Settings frame around them.
  let { embeddedRoom = null, onEmbeddedChange = undefined, embeddedDraft = $bindable(false) }: {
    embeddedRoom?: 'servers' | 'downloads' | null
    /** Called when a connection was saved or removed, so setup can count again at once. */
    onEmbeddedChange?: () => void
    /** True while a connection form holds something typed but not saved. */
    embeddedDraft?: boolean
  } = $props()

  let openRoom = $derived(embeddedRoom ?? settingsRoomFromPath(router.path))

  // Entering or leaving a room stays inside the same Settings mount so unsaved edits survive.
  // Track transitions here (skipping initial mount, which App owns) so click, sidebar, and
  // browser Back/Forward navigation all move focus and scroll cleanly.
  let lastShownRoom: RoomKey | null | undefined = undefined

  $effect(() => {
    const room = openRoom
    if (embeddedRoom) return
    if (lastShownRoom === undefined) {
      lastShownRoom = room
      return
    }
    if (room === lastShownRoom) return
    const previousRoom = lastShownRoom
    lastShownRoom = room
    message = null
    const hasAnchor = room === 'system' && router.path.includes('#logging')
    if (room && !hasAnchor) document.querySelector('main')?.scrollTo({ top: 0 })
    void tick().then(() => {
      if (room !== openRoom) return
      if (room) {
        document.getElementById('room-heading')?.focus({ preventScroll: true })
      } else {
        const row = previousRoom ? document.getElementById(`settings-room-${previousRoom}`) : null
        if (row) row.focus()
        else document.querySelector<HTMLElement>('main [data-page-heading]')?.focus({ preventScroll: true })
      }
    })
  })

  function openRoomAt(key: RoomKey) {
    router.go(`/settings/${SETTINGS_ROOM_PATHS[key]}`)
  }

  const notificationTypes: NotificationType[] = ['Webhook', 'Discord', 'Telegram', 'Ntfy', 'Apprise']
  const emptyTarget = (): SaveNotificationTarget => ({
    name: '', type: 'Webhook', url: '', token: '', enabled: true, notifyOnReplacement: true, notifyOnFailure: true,
  })

  let targets = $state<NotificationTarget[]>([])
  let targetError = $state<string | null>(null)
  let targetMessage = $state<string | null>(null)
  let editingTargetId = $state<number | null>(null)
  let targetDraft = $state<SaveNotificationTarget>(emptyTarget())
  let savingTarget = $state(false)
  let testingTargetId = $state<number | null>(null)
  let restartingSetup = $state(false)
  let hasStoredTelegramToken = $derived(editingTargetId !== null && targets.some(
    (target) => target.id === editingTargetId && target.type === 'Telegram' && target.hasToken,
  ))
  let telegramTokenRequired = $derived(targetDraft.type === 'Telegram' && !hasStoredTelegramToken)

  async function loadTargets() {
    try {
      targets = await api.notificationTargets()
      targetError = null
    } catch (err) {
      targetError = err instanceof Error ? err.message : i18n.m.settings.error_load_targets
    }
  }

  function startAddTarget() {
    editingTargetId = null
    targetDraft = emptyTarget()
  }

  function startEditTarget(t: NotificationTarget) {
    editingTargetId = t.id
    targetDraft = {
      name: t.name, type: t.type, url: t.url, token: '',
      enabled: t.enabled, notifyOnReplacement: t.notifyOnReplacement, notifyOnFailure: t.notifyOnFailure,
    }
  }

  async function saveTarget() {
    savingTarget = true
    targetError = null
    targetMessage = null
    try {
      if (editingTargetId === null) await api.createNotificationTarget(targetDraft)
      else await api.updateNotificationTarget(editingTargetId, targetDraft)
      targetDraft = emptyTarget()
      editingTargetId = null
      await loadTargets()
    } catch (err) {
      targetError = err instanceof Error ? err.message : i18n.m.settings.error_save_target
    } finally {
      savingTarget = false
    }
  }

  async function deleteTarget(t: NotificationTarget) {
    if (!confirm(tr(i18n.m.settings.confirm_remove_target, { name: t.name }))) return
    targetError = null
    try {
      await api.deleteNotificationTarget(t.id)
      if (editingTargetId === t.id) startAddTarget()
      await loadTargets()
    } catch (err) {
      targetError = err instanceof Error ? err.message : i18n.m.settings.error_remove_target
    }
  }

  async function testTarget(t: NotificationTarget) {
    testingTargetId = t.id
    targetError = null
    targetMessage = null
    try {
      const result = await api.testNotificationTarget(t.id)
      if (result.ok) targetMessage = i18n.m.settings.notification_test_success
      else targetError = result.error ?? i18n.m.settings.notification_test_failed
    } catch (err) {
      targetError = err instanceof Error ? err.message : i18n.m.settings.notification_test_failed
    } finally {
      testingTargetId = null
    }
  }

  async function restartSetup() {
    if (!confirm(i18n.m.settings.restart_setup_confirm)) return
    restartingSetup = true
    try {
      await setup.restart()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.settings.error_save
    } finally {
      restartingSetup = false
    }
  }

  const arrTypes: ArrConnectionType[] = ['Sonarr', 'Radarr']
  const emptyArr = (): SaveArrConnection => ({ name: '', type: 'Sonarr', baseUrl: '', apiKey: '', enabled: true, rescanAfterChanges: true, remotePathPrefix: '', localPathPrefix: '' })

  let arrs = $state<ArrConnection[]>([])
  let arrError = $state<string | null>(null)
  let editingArrId = $state<number | null>(null)
  let arrDraft = $state<SaveArrConnection>(emptyArr())
  let savingArr = $state(false)
  let editingArr = $derived(editingArrId === null ? null : arrs.find(c => c.id === editingArrId) ?? null)
  let arrTracking = $state<ArrTracking[] | null>(null)
  let checkingArrTracking = $state(false)

  async function checkArrTracking() {
    checkingArrTracking = true
    arrTracking = null
    arrError = null
    try {
      arrTracking = await api.arrTracking()
    } catch (err) {
      arrError = err instanceof Error ? err.message : i18n.m.settings.error_load_arrs
    } finally {
      checkingArrTracking = false
    }
  }

  async function loadArrs() {
    try {
      arrs = await api.arrConnections()
      arrError = null
      onEmbeddedChange?.()
    } catch (err) {
      arrError = err instanceof Error ? err.message : i18n.m.settings.error_load_arrs
    }
  }

  function startAddArr() {
    editingArrId = null
    arrDraft = emptyArr()
  }

  function startEditArr(c: ArrConnection) {
    editingArrId = c.id
    arrDraft = {
      name: c.name, type: c.type, baseUrl: c.baseUrl, apiKey: '', enabled: c.enabled, rescanAfterChanges: c.rescanAfterChanges,
      remotePathPrefix: c.remotePathPrefix ?? '', localPathPrefix: c.localPathPrefix ?? '',
    }
  }

  async function saveArr() {
    savingArr = true
    arrError = null
    try {
      if (editingArrId === null) await api.createArrConnection(arrDraft)
      else await api.updateArrConnection(editingArrId, arrDraft)
      arrDraft = emptyArr()
      editingArrId = null
      await loadArrs()
    } catch (err) {
      arrError = err instanceof Error ? err.message : i18n.m.settings.error_save_arr
    } finally {
      savingArr = false
    }
  }

  async function deleteArr(c: ArrConnection) {
    if (!confirm(tr(i18n.m.settings.confirm_remove_arr, { type: c.type, name: c.name }))) return
    arrError = null
    try {
      await api.deleteArrConnection(c.id)
      if (editingArrId === c.id) startAddArr()
      await loadArrs()
    } catch (err) {
      arrError = err instanceof Error ? err.message : i18n.m.settings.error_remove_arr
    }
  }

  const watcherTypes: ActivityWatcherType[] = ['Plex', 'Jellyfin', 'Emby']
  const emptyWatcher = (): SaveActivityWatcher => ({ name: '', type: 'Plex', baseUrl: '', apiToken: '', enabled: true, refreshOnReplace: true, showViewerNames: true })

  let watchers = $state<ActivityWatcher[]>([])
  let watcherError = $state<string | null>(null)
  let editingId = $state<number | null>(null)
  let watcherDraft = $state<SaveActivityWatcher>(emptyWatcher())

  // Setup must not move on over something typed into a connection form and never saved.
  $effect(() => {
    const typed = (...values: (string | null | undefined)[]) => values.some((value) => (value ?? '').trim() !== '')
    embeddedDraft = embeddedRoom === 'downloads'
      ? editingArrId !== null || typed(arrDraft.name, arrDraft.baseUrl, arrDraft.apiKey)
      : embeddedRoom === 'servers'
        ? editingId !== null || typed(watcherDraft.name, watcherDraft.baseUrl, watcherDraft.apiToken)
        : false
  })
  let savingWatcher = $state(false)

  // Interactive sign-in (Plex OAuth/PIN, Jellyfin Quick Connect).
  let connecting = $state(false)
  let connectMessage = $state<string | null>(null)
  let jellyfinCode = $state<string | null>(null)
  let connectCancelled = false

  // Discovered Plex servers (after sign-in) and the last "Test connection" result.
  let plexServers = $state<PlexDiscoveredServer[] | null>(null)
  let testing = $state(false)
  let testResult = $state<ConnectionTestResult | null>(null)

  const delay = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms))

  function resetConnect() {
    connectCancelled = true
    connecting = false
    connectMessage = null
    jellyfinCode = null
    plexServers = null
    testResult = null
  }

  async function pollForToken(check: () => Promise<{ authorized: boolean; token: string | null }>) {
    connectCancelled = false
    for (let i = 0; i < 60 && !connectCancelled; i++) {
      await delay(2000)
      if (connectCancelled) return null
      const result = await check()
      if (result.authorized && result.token) return result.token
    }
    if (!connectCancelled) connectMessage = i18n.m.settings.timed_out
    return null
  }

  async function connect() {
    watcherError = null
    if (watcherDraft.type === 'Plex') return connectPlex()
    if (watcherDraft.type === 'Jellyfin') return connectJellyfin()
  }

  async function connectPlex() {
    connecting = true
    jellyfinCode = null
    connectMessage = i18n.m.settings.connect_plex_opening
    try {
      const start = await api.plexConnectStart()
      window.open(start.authUrl, '_blank', 'noopener')
      connectMessage = i18n.m.settings.connect_plex_approve
      const token = await pollForToken(() => api.plexConnectPoll(start.id))
      if (token) {
        watcherDraft.apiToken = token
        connectMessage = i18n.m.settings.connect_plex_finding
        try {
          plexServers = await api.plexServers(token)
          connectMessage = plexServers.length
            ? i18n.m.settings.connect_plex_pick
            : i18n.m.settings.connect_plex_none
        } catch {
          connectMessage = i18n.m.settings.connect_plex_manual
        }
      }
    } catch (err) {
      watcherError = err instanceof Error ? err.message : i18n.m.settings.error_plex
      connectMessage = null
    } finally {
      connecting = false
    }
  }

  // Fill the connection from a discovered Plex server (local URL preferred, its own token).
  function selectPlexServer(server: PlexDiscoveredServer) {
    watcherDraft.baseUrl = server.uri
    if (server.accessToken) watcherDraft.apiToken = server.accessToken
    if (!watcherDraft.name.trim()) watcherDraft.name = server.name
    plexServers = null
    testResult = null
    connectMessage = tr(i18n.m.settings.connect_plex_selected, { name: server.name })
  }

  async function testConnection() {
    testing = true
    testResult = null
    try {
      testResult = await api.testConnection({
        type: watcherDraft.type,
        baseUrl: watcherDraft.baseUrl.trim(),
        token: watcherDraft.apiToken || undefined,
        id: editingId ?? undefined,
      })
    } catch (err) {
      testResult = { ok: false, serverName: null, version: null, error: err instanceof Error ? err.message : i18n.m.settings.error_test }
    } finally {
      testing = false
    }
  }

  async function connectJellyfin() {
    const baseUrl = watcherDraft.baseUrl.trim()
    if (!baseUrl) {
      watcherError = i18n.m.settings.error_jellyfin_url
      return
    }
    connecting = true
    connectMessage = i18n.m.settings.connect_jellyfin_starting
    try {
      const start = await api.jellyfinConnectStart(baseUrl)
      jellyfinCode = start.code
      connectMessage = i18n.m.settings.connect_jellyfin_code
      const token = await pollForToken(() => api.jellyfinConnectPoll(baseUrl, start.secret))
      if (token) {
        watcherDraft.apiToken = token
        jellyfinCode = null
        connectMessage = i18n.m.settings.connect_jellyfin_done
      }
    } catch (err) {
      watcherError = err instanceof Error ? err.message : i18n.m.settings.error_quick_connect
      connectMessage = null
      jellyfinCode = null
    } finally {
      connecting = false
    }
  }

  async function loadWatchers() {
    try {
      watchers = await api.activityWatchers()
      watcherError = null
      onEmbeddedChange?.()
    } catch (err) {
      watcherError = err instanceof Error ? err.message : i18n.m.settings.error_load_watchers
    }
  }

  function startAdd() {
    editingId = null
    watcherDraft = emptyWatcher()
    resetConnect()
  }

  function startEdit(w: ActivityWatcher) {
    editingId = w.id
    // Token is write-only; leave blank to keep the stored secret.
    watcherDraft = { name: w.name, type: w.type, baseUrl: w.baseUrl, apiToken: '', enabled: w.enabled, refreshOnReplace: w.refreshOnReplace, showViewerNames: w.showViewerNames }
    resetConnect()
  }

  async function saveWatcher() {
    savingWatcher = true
    watcherError = null
    try {
      if (editingId === null) {
        await api.createActivityWatcher(watcherDraft)
      } else {
        await api.updateActivityWatcher(editingId, watcherDraft)
      }
      await counts.refreshPlayback()
      watcherDraft = emptyWatcher()
      editingId = null
      resetConnect()
      await loadWatchers()
    } catch (err) {
      watcherError = err instanceof Error ? err.message : i18n.m.settings.error_save_watcher
    } finally {
      savingWatcher = false
    }
  }

  async function deleteWatcher(w: ActivityWatcher) {
    if (!confirm(tr(i18n.m.settings.confirm_remove_watcher, { name: w.name }))) return
    watcherError = null
    try {
      await api.deleteActivityWatcher(w.id)
      await counts.refreshPlayback()
      if (editingId === w.id) startAdd()
      await loadWatchers()
    } catch (err) {
      watcherError = err instanceof Error ? err.message : i18n.m.settings.error_remove_watcher
    }
  }

    // The documented initial super-resolution configuration. The server holds the same defaults;
  // this copy exists so the form can bind before (and regardless of) the first load.
  function defaultSuperResolution(): SuperResolutionSettings {
    return { enabled: false, preset: 'mixed', scale: 2, noiseLevel: 1, device: 'auto', binaryPath: '', modelsPath: '', realEsrganBinaryPath: '', realEsrganModelsPath: '' }
  }

  let engineStatus = $state<SuperResolutionStatus | null>(null)
  let engineError = $state<string | null>(null)
  let engineLoading = $state(false)
  let probingEngine = $state(false)
  let engineProbe = $state<SuperResolutionProbe | null>(null)

  let statusEngine = $state<SuperResolutionEngine>('realcugan')

  /** Clearing the last answer makes the effect below fetch this engine's. */
  function checkEngine(engine: SuperResolutionEngine) {
    statusEngine = engine
    engineStatus = null
    engineError = null
    engineProbe = null
  }

  async function loadEngineStatus() {
    engineLoading = true
    engineError = null
    // The operator can switch engines while this runs, and the answer is not about the new one.
    const engine = statusEngine
    try {
      const status = await api.superResolutionStatus(engine)
      if (engine === statusEngine) engineStatus = status
    } catch (err) {
      if (engine === statusEngine) engineError = err instanceof Error ? err.message : i18n.m.settings.error_load
    } finally {
      engineLoading = false
    }
  }

  async function probeEngine() {
    probingEngine = true
    engineProbe = null
    const engine = statusEngine
    try {
      const probe = await api.probeSuperResolution(engine)
      if (engine === statusEngine) engineProbe = probe
    } catch (err) {
      if (engine === statusEngine) engineError = err instanceof Error ? err.message : i18n.m.settings.error_load
    } finally {
      probingEngine = false
    }
  }

  function restoreSuperResolutionDefaults() {
    // Defaults cover the engine configuration only; the experimental switch stays as the operator left it.
    settings = { ...settings, superResolution: { ...defaultSuperResolution(), enabled: settings.superResolution.enabled } }
    engineProbe = null
  }

  /** The first four Vulkan devices, plus a saved higher index so it is never hidden. */
  function gpuDeviceOptions(value: string): number[] {
    const saved = /^gpu:(\d+)$/.exec(value)
    const indexes = [0, 1, 2, 3]
    if (saved && !indexes.includes(Number(saved[1]))) indexes.push(Number(saved[1]))
    return indexes
  }

let settings = $state<Settings>({
    maxConcurrentJobs: 1,
    minFreeDiskBytes: 10 * 1024 * 1024 * 1024,
    cpuThreadLimit: 0,
    libraryScanIntervalHours: 1,
    encoderMode: 'Auto',
    hardwareDecode: true,
    hdrToneMapMode: 'Software',
    replacementAllowCrossFilesystem: true,
    dryRunMode: false,
    remoteWorkersEnabled: false,
    workerVerificationRequired: true,
    remoteWorkersAvailable: false,
    workloadConcurrencyMode: 'Automatic',
    nonVideoSlots: 0,
    evidenceValidationSlots: 1,
    automaticNonVideoSlots: 0,
    automaticEvidenceValidationSlots: 1,
    replacementQuarantineRetentionDays: 0,
    superResolution: defaultSuperResolution(),
  })

  // The values as the server last confirmed them. Everything the form binds to is a draft
  // over the top of this, which is what lets a row say "was 14 days", lets one field be put
  // back on its own, and lets the save bar count what it is about to write.
  //
  // It has to be a separate snapshot rather than a re-fetch: walking from Encoding to Files
  // and back must not lose an edit, and re-reading the server to find out what changed would
  // do exactly that.
  let savedSettings = $state<Settings | null>(null)
  let savedMinFreeDiskGiB = $state('10')
  let minFreeDiskGiB = $state('10')

  /** Which settings belong to which room, so a row can count its own unsaved edits. */
  const ROOM_FIELDS: Partial<Record<RoomKey, (keyof Settings)[]>> = {
    encoding: ['maxConcurrentJobs', 'workloadConcurrencyMode', 'nonVideoSlots', 'evidenceValidationSlots', 'encoderMode', 'cpuThreadLimit', 'libraryScanIntervalHours', 'hardwareDecode', 'hdrToneMapMode'],
    superResolution: ['superResolution'],
    files: ['dryRunMode', 'remoteWorkersEnabled', 'workerVerificationRequired', 'replacementAllowCrossFilesystem', 'replacementQuarantineRetentionDays'],
  }

  function sameValue(a: unknown, b: unknown): boolean {
    // Number inputs hand back strings, so 5 and '5' are the same answer typed twice.
    if (typeof a === 'number' || typeof b === 'number') return Number(a) === Number(b)
    if (typeof a === 'object' && typeof b === 'object') return JSON.stringify(a) === JSON.stringify(b)
    return a === b
  }

  /**
   * A copy of a settings object that is safe to edit or keep as a snapshot. `superResolution` is
   * the one nested object in `Settings`: a top-level spread alone would leave the draft and its
   * saved copy pointing at the same object, so an edit through a bound control would change both
   * at once — and the change detector, which compares values, would report nothing changed. No
   * save bar, no room badge, no leave-guard, and a save that silently drops the edit.
   */
  function detach(value: Settings): Settings {
    return { ...value, superResolution: { ...value.superResolution } }
  }

  let changedFields = $derived.by(() => {
    if (!savedSettings) return new Set<string>()
    const out = new Set<string>()
    for (const key of Object.keys(settings) as (keyof Settings)[]) {
      if (!sameValue(settings[key], savedSettings[key])) out.add(key)
    }
    // Free disk is edited in GiB and stored in bytes, so it is compared in the unit it is typed in.
    // A number input yields a numeric value once edited, so normalise to string before comparing.
    if (String(minFreeDiskGiB ?? '') !== savedMinFreeDiskGiB) out.add('minFreeDiskBytes')
    return out
  })

  let changedCount = $derived(changedFields.size)

  function roomChangedCount(key: RoomKey): number {
    const fields = ROOM_FIELDS[key]
    if (!fields) return 0
    let n = fields.filter((f) => changedFields.has(f)).length
    if (key === 'files' && changedFields.has('minFreeDiskBytes')) n += 1
    return n
  }

  /** True while this field is holding an unsaved edit — the row lights up and offers a way back. */
  function isChanged(field: keyof Settings | 'minFreeDiskBytes'): boolean {
    return changedFields.has(field)
  }

  function isSrChanged(field: keyof Settings['superResolution']): boolean {
    return savedSettings != null && settings.superResolution[field] !== savedSettings.superResolution[field]
  }

  function revertSr(field: keyof Settings['superResolution']) {
    if (!savedSettings) return
    const saved = savedSettings.superResolution
    const putBack = { ...settings.superResolution, [field]: saved[field] }
    // The saved model, size and noise level belong together: one of them alone may not exist beside the others.
    const { preset, scale, noiseLevel } = saved
    settings = detach({ ...settings, superResolution: isPossibleChoice(putBack) ? putBack : { ...putBack, preset, scale, noiseLevel } })
  }

  function chooseUpscaling(change: Partial<SuperResolutionSettings>) {
    settings.superResolution = toPossibleChoice({ ...settings.superResolution, ...change })
  }

  const upscaleModelNames = $derived<Record<string, string>>({ mixed: i18n.m.settings.sr_preset_mixed, pro: i18n.m.settings.sr_preset_pro, nose: i18n.m.settings.sr_preset_nose })
  const noiseNames = $derived<Record<number, string>>({
    [-1]: i18n.m.settings.sr_noise_conservative, 0: i18n.m.settings.sr_noise_none, 1: i18n.m.settings.sr_noise_1, 2: i18n.m.settings.sr_noise_2, 3: i18n.m.settings.sr_noise_3,
  })
  const upscaleScales = $derived(scalesFor(settings.superResolution.preset))
  const upscaleNoiseLevels = $derived(noiseLevelsFor(settings.superResolution.preset, settings.superResolution.scale))
  // A restored backup can hold a size or noise level its model does not have. It is shown as it is,
  // because the server then refuses to save any setting until another one is chosen.
  const upscaleIsPossible = $derived(isPossibleChoice(settings.superResolution))
  const savedUpscaleIsPossible = $derived(!savedSettings || isPossibleChoice(savedSettings.superResolution))
  const onlyUpscaleChoice = (possible: readonly number[]) => upscaleIsPossible && possible.length === 1
  const upscaleOption = (name: string, possible: readonly number[], value: number) =>
    possible.includes(value) ? name : tr(i18n.m.settings.sr_not_in_model, { choice: name })
  const deviceName = (device: string) => device === 'auto' ? i18n.m.settings.sr_device_auto : device === 'cpu' ? i18n.m.settings.sr_device_cpu : tr(i18n.m.settings.sr_device_gpu, { index: device.replace('gpu:', '') })

  // The server's own test of its encoders. Until it answers, or if it cannot, every encoder is offered.
  let testedEncoders = $state<EncoderCapability[] | null>(null)
  const encoderNames = $derived<Record<string, string>>({
    Auto: i18n.m.settings.encoder_auto, Cpu: i18n.m.settings.encoder_cpu, NvidiaNvenc: i18n.m.settings.encoder_nvenc,
    AmdAmf: i18n.m.settings.encoder_amf, IntelQsv: i18n.m.settings.encoder_qsv, Vaapi: i18n.m.settings.encoder_vaapi,
  })
  const encoderChoices = $derived(Object.entries(encoderNames).map(([mode, name]) => {
    const absent = encoderFormats(mode, testedEncoders)?.works.length === 0
    return { mode, label: absent ? tr(i18n.m.settings.encoder_not_here, { encoder: name }) : name, disabled: absent && mode !== savedSettings?.encoderMode }
  }))
  const chosenFormats = $derived(encoderFormats(settings.encoderMode, testedEncoders))
  const formatList = (names: string[]) => new Intl.ListFormat(i18n.locale, { type: 'conjunction' }).format(names)

  async function loadEncoders() {
    try {
      testedEncoders = (await api.hardware()).encoders
    } catch {
      testedEncoders = null
    }
  }

  function revert(field: keyof Settings | 'minFreeDiskBytes') {
    if (!savedSettings) return
    if (field === 'minFreeDiskBytes') {
      minFreeDiskGiB = savedMinFreeDiskGiB
      return
    }
    settings = detach({ ...settings, [field]: savedSettings[field] })
  }

  function discardAll() {
    if (!savedSettings) return
    settings = detach(savedSettings)
    minFreeDiskGiB = savedMinFreeDiskGiB
    message = null
    error = null
  }

  const workersOn = $derived(settings.remoteWorkersAvailable && settings.remoteWorkersEnabled)

  /** What each row says about its own section without being opened. */
  const retentionDays = $derived(Math.max(0, Math.floor(Number(settings.replacementQuarantineRetentionDays) || 0)))
  const filesState = (checksSpace: boolean, deletesOriginals: boolean) => checksSpace
    ? deletesOriginals ? i18n.m.settings.room_files_state : i18n.m.settings.room_files_state_forever
    : deletesOriginals ? i18n.m.settings.room_files_state_unchecked : i18n.m.settings.room_files_state_unchecked_forever
  let rooms = $derived([
    {
      key: 'encoding' as RoomKey,
      title: i18n.m.settings.room_encoding,
      description: i18n.m.settings.room_encoding_desc,
      state: tr(i18n.m.settings.room_encoding_state, {
        jobs: settings.maxConcurrentJobs,
        encoder: encoderNames[settings.encoderMode] ?? settings.encoderMode,
        hours: settings.libraryScanIntervalHours,
      }),
    },
    {
      key: 'superResolution' as RoomKey,
      title: i18n.m.settings.room_super_resolution,
      description: i18n.m.settings.room_super_resolution_desc,
      state: !upscaleIsPossible ? i18n.m.settings.sr_impossible : settings.superResolution.enabled
        ? tr(i18n.m.settings.room_super_resolution_state_on, {
            preset: upscaleModelNames[settings.superResolution.preset] ?? settings.superResolution.preset,
            scale: settings.superResolution.scale,
            noise: noiseNames[settings.superResolution.noiseLevel] ?? settings.superResolution.noiseLevel,
          })
        : i18n.m.settings.room_super_resolution_state_off,
    },
    {
      key: 'files' as RoomKey,
      title: i18n.m.settings.room_files,
      description: i18n.m.settings.room_files_desc,
      state: settings.dryRunMode
        ? i18n.m.settings.room_files_state_dry_run
        : tr(filesState(gibToBytes(minFreeDiskGiB) > 0, retentionDays > 0), {
            size: formatSize(gibToBytes(minFreeDiskGiB)),
            days: retentionDays,
          }),
    },
    {
      key: 'servers' as RoomKey,
      title: i18n.m.settings.room_servers,
      description: i18n.m.settings.room_servers_desc,
      state: watchers.length
        ? watchers.map((w) => w.name).join(', ')
        : i18n.m.settings.room_none_connected,
    },
    {
      key: 'downloads' as RoomKey,
      title: i18n.m.settings.room_downloads,
      description: i18n.m.settings.room_downloads_desc,
      state: arrs.length ? arrs.map((c) => c.name).join(', ') : i18n.m.settings.room_none_connected,
    },
    {
      key: 'notifications' as RoomKey,
      title: i18n.m.settings.room_notifications,
      description: i18n.m.settings.room_notifications_desc,
      state: targets.length
        ? targets.map((n) => n.name).join(', ')
        : i18n.m.settings.room_none_configured,
    },
    // Keep worker management discoverable when available and enabled.
    // Explicitly disabled installations retain the switch in Files & safety.
    ...(workersOn
      ? [{
          key: 'workers' as RoomKey,
          title: i18n.m.settings.room_workers,
          description: i18n.m.settings.room_workers_desc,
          state: i18n.m.settings.room_workers_state,
        }]
      : []),
    {
      key: 'system' as RoomKey,
      title: i18n.m.settings.room_system,
      description: i18n.m.settings.room_system_desc,
      state: i18n.m.settings.room_system_state,
    },
    {
      key: 'about' as RoomKey,
      title: i18n.m.settings.room_about,
      description: i18n.m.settings.room_about_desc,
      state: aboutRoomState,
    },
  ])

  const roomGroups = $derived([
    { id: 'processing', title: i18n.m.settings.group_processing, rooms: rooms.filter(r => r.key === 'encoding' || r.key === 'files') },
    { id: 'connections', title: i18n.m.settings.group_connections, rooms: rooms.filter(r => r.key !== 'encoding' && r.key !== 'files') },
  ])

  let currentRoom = $derived.by(() => {
    if (!openRoom) return null
    const listed = rooms.find((r) => r.key === openRoom)
    if (listed) return listed
    if (openRoom === 'workers') {
      return {
        key: 'workers' as RoomKey,
        title: i18n.m.settings.room_workers,
        description: i18n.m.settings.room_workers_desc,
        state: i18n.m.settings.room_workers_state,
      }
    }
    return null
  })

  let loading = $state(true)
  let saving = $state(false)
  let error = $state<string | null>(null)
  let message = $state<string | null>(null)
  let cleanupPreview = $state<TimedCleanupPreview | null>(null)
  let cleanupLoading = $state(false)
  let cleaning = $state(false)
  let cleanupError = $state<string | null>(null)
  let cleanupMessage = $state<string | null>(null)

  $effect(() => {
    void load()
    void loadWatchers()
    void loadTargets()
    void loadArrs()
  })

  // Rooms are only safe because the draft outlives them. That holds while you stay inside
  // Settings — but leaving for another page unmounts this component, so an unsaved edit would
  // vanish without a word. The guard asks first.
  //
  // It has to let Settings' own rooms through: all in-app navigation funnels through the hash,
  // so walking from Encoding to Files looks exactly like leaving unless the destination is
  // checked. By the time a guard runs the hash already holds where we are going.
  function confirmLeavingUnsaved(): boolean {
    if (changedCount === 0) return true
    const destination = window.location.hash.replace(/^#/, '')
    if (/^\/(?:settings|tools)(?:\/|$|[?#])/.test(destination)) return true
    return confirm(i18n.m.settings.confirm_discard)
  }

  $effect(() => router.guardLeave(confirmLeavingUnsaved))

  $effect(() => {
    if (!loading && openRoom === 'system' && router.path.endsWith('#logging')) {
      void tick().then(() => document.getElementById('logging')?.scrollIntoView({ block: 'start' }))
    }
  })

  // The status section answers "can this machine run the engine?" — so it detects the first
  // time the room is opened instead of waiting for a Detect button that only exists once a
  // status has come back. The button re-checks whenever the operator wants (after fixing a
  // path or installing a driver), and it stays reachable in the error state below.
  $effect(() => {
    if (openRoom === 'encoding') void loadEncoders()
  })

  $effect(() => {
    if (openRoom === 'superResolution' && savedSettings?.superResolution.enabled && !engineLoading && !engineStatus && !engineError) {
      void loadEngineStatus()
    }
  })

  async function load() {
    loading = true
    error = null
    try {
      // Merged over the current values rather than replacing them outright. A response that omits
      // a field — an older server, a partial payload — would otherwise leave a boolean undefined,
      // and `bind:checked={undefined}` throws hard enough to take the whole page down with it.
      //
      // The merge must happen *after* the await. Spreading `settings` inline in the same
      // expression reads it synchronously, which makes the calling $effect depend on it, so
      // assigning it here would retrigger the effect and loop forever on "Loading…".
      const loaded = await api.settings()
      settings = { ...settings, ...loaded, superResolution: loaded.superResolution ?? defaultSuperResolution() }
      minFreeDiskGiB = bytesToGiB(settings.minFreeDiskBytes)
      savedSettings = detach(settings)
      savedMinFreeDiskGiB = minFreeDiskGiB
      await loadCleanupPreview()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.settings.error_load
    } finally {
      loading = false
    }
  }

  async function save() {
    saving = true
    error = null
    message = null
    try {
      const saved = await api.saveSettings({
        ...settings,
        superResolution: settings.superResolution,
        maxConcurrentJobs: Number(settings.maxConcurrentJobs) || 1,
        nonVideoSlots: Math.min(4, Math.max(0, Number(settings.nonVideoSlots) || 0)),
        evidenceValidationSlots: Math.min(4, Math.max(1, Number(settings.evidenceValidationSlots) || 1)),
        cpuThreadLimit: Math.max(0, Number(settings.cpuThreadLimit) || 0),
        libraryScanIntervalHours: Math.max(1, Number(settings.libraryScanIntervalHours) || 1),
        replacementQuarantineRetentionDays: Math.max(0, Math.floor(Number(settings.replacementQuarantineRetentionDays) || 0)),
        minFreeDiskBytes: gibToBytes(minFreeDiskGiB),
      })
      settings = { ...settings, ...saved }
      minFreeDiskGiB = bytesToGiB(settings.minFreeDiskBytes)
      savedSettings = detach(settings)
      savedMinFreeDiskGiB = minFreeDiskGiB
      message = i18n.m.settings.saved
      await loadCleanupPreview()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.settings.error_save
    } finally {
      saving = false
    }
  }

  async function loadCleanupPreview() {
    cleanupLoading = true
    cleanupError = null
    try {
      cleanupPreview = await api.timedCleanupPreview()
    } catch (err) {
      cleanupPreview = null
      cleanupError = err instanceof Error ? err.message : i18n.m.settings.cleanup_error_load
    } finally {
      cleanupLoading = false
    }
  }

  function cleanupPolicyHasUnsavedChanges() {
    if (!cleanupPreview) return false
    return Math.max(0, Math.floor(Number(settings.replacementQuarantineRetentionDays) || 0)) !== cleanupPreview.retentionDays
      || settings.dryRunMode !== cleanupPreview.dryRunMode
  }

  async function cleanUpNow() {
    if (!cleanupPreview || cleanupPreview.totalCount === 0 || cleanupPolicyHasUnsavedChanges()) return

    const confirmCopy = cleanupPreview.totalCount === 1
      ? i18n.m.settings.cleanup_confirm_one
      : i18n.m.settings.cleanup_confirm_other
    const confirmed = confirm(tr(confirmCopy, {
      space: formatSize(cleanupPreview.totalBytes),
      count: cleanupPreview.totalCount,
      failedCount: cleanupPreview.failedOutputCount,
      failedSpace: formatSize(cleanupPreview.failedOutputBytes),
      quarantineCount: cleanupPreview.quarantinedOriginalCount + cleanupPreview.quarantinedCopyCount,
      quarantineSpace: formatSize(cleanupPreview.quarantinedOriginalBytes + cleanupPreview.quarantinedCopyBytes),
    }))
    if (!confirmed) return

    cleaning = true
    cleanupError = null
    cleanupMessage = null
    try {
      const result = await api.runTimedCleanup(cleanupPreview)
      const completeCopy = result.cleanedCount === 1
        ? i18n.m.settings.cleanup_complete_one
        : i18n.m.settings.cleanup_complete_other
      cleanupMessage = tr(completeCopy, {
        count: result.cleanedCount,
        space: formatSize(result.reclaimedBytes),
      })
      await loadCleanupPreview()
    } catch (err) {
      const failure = err instanceof Error ? err.message : i18n.m.settings.cleanup_error_run
      await loadCleanupPreview()
      cleanupError = failure
    } finally {
      cleaning = false
    }
  }

  function gibToBytes(value: string) {
    const parsed = Number(value)
    if (!Number.isFinite(parsed) || parsed < 0) return 0
    return Math.round(parsed * 1024 * 1024 * 1024)
  }

  function bytesToGiB(value: number) {
    return (value / 1024 / 1024 / 1024).toString()
  }

  function clamp01to100(value: number) {
    return Math.min(100, Math.max(0, Number(value) || 0))
  }

  // Backup & restore: export/import configuration including provider secrets.
  let importing = $state(false)
  let backupError = $state<string | null>(null)
  let backupMessage = $state<string | null>(null)
  let backupWarnings = $state<string[]>([])
  let fileInput = $state<HTMLInputElement>()

  async function exportConfig() {
    backupError = null
    backupMessage = null
    backupWarnings = []
    try {
      const snapshot = await api.exportSettings()
      const blob = new Blob([JSON.stringify(snapshot, null, 2)], { type: 'application/json' })
      const url = URL.createObjectURL(blob)
      const link = document.createElement('a')
      link.href = url
      link.download = `optimisarr-config-${new Date().toISOString().slice(0, 10)}.json`
      link.click()
      URL.revokeObjectURL(url)
      backupMessage = i18n.m.settings.export_done
    } catch (err) {
      backupError = err instanceof Error ? err.message : i18n.m.settings.error_export
    }
  }

  async function importConfig(event: Event) {
    const input = event.currentTarget as HTMLInputElement
    const file = input.files?.[0]
    input.value = '' // let the same file be re-selected later
    if (!file) return
    backupError = null
    backupMessage = null
    backupWarnings = []
    importing = true
    try {
      const text = await file.text()
      let snapshot: Parameters<typeof api.importSettings>[0]
      try {
        snapshot = JSON.parse(text)
      } catch {
        // The browser's own message quotes the text it stopped at, which can be part of a token.
        backupError = i18n.m.settings.validation_import
        return
      }
      const result = await api.importSettings(snapshot)
      await counts.refreshPlayback()
      backupMessage = tr(i18n.m.settings.import_done, {
        libraries: result.librariesCreated + result.librariesUpdated,
        watchers: result.watchersCreated + result.watchersUpdated,
        targets: result.targetsCreated + result.targetsUpdated,
        arrs: result.arrConnectionsCreated + result.arrConnectionsUpdated,
        settings: result.settingsApplied,
      })
      const notice = (text: string, names: string[]) => (names.length > 0 ? [tr(text, { names: names.join(', ') })] : [])
      backupWarnings = [
        ...notice(i18n.m.settings.import_secrets_cleared, result.secretsCleared),
        ...notice(i18n.m.settings.import_added_beside, result.addedBesideSameName),
      ]
      await load()
      await loadWatchers()
      await loadTargets()
      await loadArrs()
    } catch (err) {
      backupError = err instanceof Error ? err.message : i18n.m.settings.error_import
    } finally {
      importing = false
    }
  }
</script>

<!-- A connection's badge with what it means a tap away, rather than in a hover-only title. -->
{#snippet explainedBadge(tone: string, label: string, explanation: string)}
  <span class="inline-flex items-center gap-4"><span class="badge {tone}">{label}</span><InfoTip label={tr(i18n.m.common.about_information, { label })} text={explanation} /></span>
{/snippet}

{#snippet wasChanged(field: keyof Settings | 'minFreeDiskBytes', previous: string)}
  {#if isChanged(field)}
    <span class="mt-1 block font-mono text-micro font-normal normal-case tracking-normal text-ink-3">
      {tr(i18n.m.settings.was_value, { value: previous })}
      <button type="button" class="focus-ring rounded text-accent underline underline-offset-2 hover:no-underline" onclick={() => revert(field)}>
        {i18n.m.settings.put_back}
      </button>
    </span>
  {/if}
{/snippet}

{#snippet wasSrChanged(field: keyof Settings['superResolution'], previous: string)}
  {#if isSrChanged(field)}
    <span class="mt-1 block font-mono text-micro font-normal normal-case tracking-normal text-ink-3">
      {tr(i18n.m.settings.was_value, { value: previous })}
      <button type="button" class="focus-ring rounded text-accent underline underline-offset-2 hover:no-underline" onclick={() => revertSr(field)}>
        {i18n.m.settings.put_back}
      </button>
    </span>
  {/if}
{/snippet}

<div class="settings-layout w-full min-w-0">
{#if !embeddedRoom}
  {#if !openRoom}
    <PageHeader title={i18n.m.nav.settings} subtitle={i18n.m.settings.subtitle} />
  {:else}
    <!-- Inside a room the room is the page: one heading, with the way back above it. -->
    <PageHeader title={currentRoom?.title ?? i18n.m.nav.settings} subtitle={currentRoom?.description ?? ''} headingProps={{ id: 'room-heading' }}>
      {#snippet eyebrow()}
        <Breadcrumbs trail={[{ label: i18n.m.nav.settings, href: '#/settings' }]} current={currentRoom?.title ?? i18n.m.nav.settings} />
      {/snippet}
    </PageHeader>
  {/if}
{/if}

{#if error}
  <Banner kind="error" class="mb-4">{error}</Banner>
{/if}

{#if loading}
  <div class="card p-8 text-center text-ink-4">{i18n.m.common.loading_short}</div>
{:else}
  {#if !openRoom}
    <!-- Each room is one row of a grouped list: what it is, and what it is set to now, in body
         text so the state reads at a glance. The row is the whole target. -->
    <div class="settings-overview grid gap-6">
      {#each roomGroups as group (group.id)}
        <section aria-labelledby={`settings-${group.id}-heading`}>
          <h2 id={`settings-${group.id}-heading`} class="mb-2 ml-4 text-label font-semibold text-ink-3">{group.title}</h2>
          <div class="card @container overflow-hidden" data-settings-group={group.id}>
            <ul class="divide-y divide-line-soft">
              {#each group.rooms as room (room.key)}
                <li class="group">
                  <button
                    type="button"
                    id={`settings-room-${room.key}`}
                    class="focus-ring-inset flex min-h-(--control-lg) w-full items-start gap-3 px-4 py-3.5 text-left transition-colors hover:bg-lit group-first:rounded-t-panel group-last:rounded-b-panel sm:px-6 @2xl:items-center"
                    data-settings-room={room.key}
                    onclick={() => openRoomAt(room.key)}
                  >
                    <span class="mt-0.5 flex h-8 w-8 flex-none items-center justify-center rounded-lg bg-accent-soft text-accent-strong @2xl:mt-0" aria-hidden="true">
                      <Icon name={ROOM_ICONS[room.key]} class="h-4 w-4" />
                    </span>
                    <span class="flex min-w-0 flex-1 flex-col gap-1.5 @2xl:flex-row @2xl:items-center @2xl:gap-8">
                      <span class="block min-w-0 @2xl:w-1/2 @2xl:max-w-prose @2xl:flex-none">
                        <span class="flex flex-wrap items-center gap-2">
                          <span class="text-body font-semibold text-ink">{room.title}</span>
                          {#if roomChangedCount(room.key) > 0}
                            <span class="badge tone-accent tabular-nums" data-room-changes title={i18n.m.settings.unsaved_here}>
                              {roomChangedCount(room.key)}
                            </span>
                            <span class="sr-only">{i18n.m.settings.unsaved_here}</span>
                          {/if}
                        </span>
                        <span class="mt-0.5 block text-caption text-ink-3">{room.description}</span>
                      </span>
                      <span class="block min-w-0 flex-1 text-body text-ink-2 [overflow-wrap:anywhere] @2xl:max-w-prose" data-room-state>{room.state}</span>
                    </span>
                    <Icon name="chevron" class="mt-2 ml-auto h-4 w-4 flex-none -rotate-90 text-ink-4 @2xl:mt-0" />
                  </button>
                </li>
              {/each}
            </ul>
          </div>
        </section>
      {/each}
    </div>
  {/if}

  <div class="settings-detail {openRoom !== null ? 'settings-detail-open grid w-full grid-cols-1 gap-5' : ''}">

  {#if openRoom === 'encoding'}
  <div class="min-w-0 space-y-5">
  <ConfigSection
    id="global-workload"
    title={i18n.m.nav.queue}
    description={i18n.m.settings.queue_desc}
  >
    <div>
      <SettingRow label={i18n.m.settings.max_jobs} sentence={i18n.m.settings.concurrency_hint} controlId="max-jobs" tip={i18n.m.settings.max_jobs_tip} changed={isChanged('maxConcurrentJobs')}>
        <input id="max-jobs" class="input" type="number" min="1" bind:value={settings.maxConcurrentJobs} />
        {@render wasChanged('maxConcurrentJobs', String(savedSettings?.maxConcurrentJobs ?? ''))}
      </SettingRow>

      <details class="workload-details hairline-t py-2">
        <summary class="focus-ring -ml-2 w-fit cursor-pointer rounded-md p-2 text-label font-semibold text-accent transition-colors hover:bg-lit">{i18n.m.settings.workload_advanced}</summary>
        <p class="mt-2 mb-4 text-caption leading-relaxed text-ink-3">{i18n.m.settings.workload_intro}</p>
        <SettingRow label={i18n.m.settings.workload_mode} sentence={i18n.m.settings.workload_mode_hint} controlId="workload-mode" tip={i18n.m.settings.workload_mode_tip} changed={isChanged('workloadConcurrencyMode')}>
          <select id="workload-mode" class="input" bind:value={settings.workloadConcurrencyMode}>
            <option value="Automatic">{i18n.m.settings.workload_automatic}</option>
            <option value="Manual">{i18n.m.settings.workload_manual}</option>
          </select>
          {@render wasChanged('workloadConcurrencyMode', String(savedSettings?.workloadConcurrencyMode ?? ''))}
        </SettingRow>
        {#if settings.workloadConcurrencyMode === 'Manual'}
          <SettingRow label={i18n.m.settings.workload_nonvideo} sentence={i18n.m.settings.workload_nonvideo_hint} controlId="non-video-slots" tip={i18n.m.settings.workload_nonvideo_tip} changed={isChanged('nonVideoSlots')}>
            <input id="non-video-slots" class="input" type="number" min="0" max="4" step="1" bind:value={settings.nonVideoSlots} />
            {@render wasChanged('nonVideoSlots', String(savedSettings?.nonVideoSlots ?? ''))}
          </SettingRow>
          {#if workersOn}
          <SettingRow label={i18n.m.settings.workload_evidence} sentence={i18n.m.settings.workload_evidence_hint} controlId="evidence-slots" tip={i18n.m.settings.workload_evidence_tip} changed={isChanged('evidenceValidationSlots')}>
            <input id="evidence-slots" class="input" type="number" min="1" max="4" step="1" bind:value={settings.evidenceValidationSlots} />
            {@render wasChanged('evidenceValidationSlots', String(savedSettings?.evidenceValidationSlots ?? ''))}
          </SettingRow>
          {/if}
        {/if}
        <div class="surface-sunken mt-4 grid gap-1.5 p-4" aria-live="polite" data-workload-preview>
          <span class="text-caption text-ink-3">{i18n.m.settings.workload_effective}</span>
          <strong class="text-body font-semibold text-ink">{tr(workersOn ? i18n.m.settings.workload_preview : i18n.m.settings.workload_preview_local, { video: Math.max(1, Number(settings.maxConcurrentJobs) || 1), nonvideo: settings.workloadConcurrencyMode === 'Automatic' ? settings.automaticNonVideoSlots : Math.min(4, Math.max(0, Number(settings.nonVideoSlots) || 0)), evidence: settings.workloadConcurrencyMode === 'Automatic' ? settings.automaticEvidenceValidationSlots : Math.min(4, Math.max(1, Number(settings.evidenceValidationSlots) || 1)) })}</strong>
          {#if workersOn}<small class="text-caption text-ink-3">{i18n.m.settings.workload_preview_note}</small>{/if}
        </div>
      </details>

      <SettingRow label={i18n.m.settings.encoder_mode} sentence={i18n.m.settings.encoder_hint} controlId="encoder-mode" tip={i18n.m.settings.encoder_mode_tip} changed={isChanged('encoderMode')}>
        <select id="encoder-mode" class="input" bind:value={settings.encoderMode}>
          {#each encoderChoices as choice (choice.mode)}<option value={choice.mode} disabled={choice.disabled}>{choice.label}</option>{/each}
        </select>
        {#if chosenFormats && chosenFormats.works.length === 0}
          <p class="mt-2 text-xs leading-relaxed text-warn" data-encoder-formats>{i18n.m.settings.encoder_absent}</p>
        {:else if chosenFormats}
          <p class="mt-2 text-xs leading-relaxed {chosenFormats.missing.length ? 'text-warn' : 'text-ink-3'}" data-encoder-formats>
            {tr(i18n.m.settings.encoder_works, { formats: formatList(chosenFormats.works) })}
            {#if chosenFormats.missing.length}{tr(i18n.m.settings.encoder_cannot, { formats: formatList(chosenFormats.missing) })}{/if}
          </p>
        {/if}
        {@render wasChanged('encoderMode', encoderNames[savedSettings?.encoderMode ?? ''] ?? '')}
      </SettingRow>

      <SettingRow label={i18n.m.settings.cpu_threads} sentence={i18n.m.settings.threads_hint} controlId="cpu-threads" tip={i18n.m.settings.cpu_threads_tip} changed={isChanged('cpuThreadLimit')}>
        <OptionalNumber id="cpu-threads" bind:value={settings.cpuThreadLimit} offLabel={i18n.m.settings.threads_off} onLabel={i18n.m.settings.threads_on}
          numberLabel={i18n.m.settings.cpu_threads} unit={i18n.m.settings.threads_unit} startAt={savedSettings?.cpuThreadLimit || 4} />
        {@render wasChanged('cpuThreadLimit', savedSettings?.cpuThreadLimit ? `${savedSettings.cpuThreadLimit} ${i18n.m.settings.threads_unit}` : i18n.m.settings.threads_off)}
      </SettingRow>

      <SettingRow label={i18n.m.settings.scan_interval} sentence={i18n.m.settings.scan_hint} controlId="scan-interval" tip={i18n.m.settings.scan_interval_tip} changed={isChanged('libraryScanIntervalHours')}>
        <div class="flex min-w-0 items-center gap-2">
          <input id="scan-interval" class="input min-w-0 flex-1" type="number" min="1" step="1" bind:value={settings.libraryScanIntervalHours} />
          <span class="flex-none text-sm text-ink-3">{i18n.m.settings.hours}</span>
        </div>
        {@render wasChanged('libraryScanIntervalHours', String(savedSettings?.libraryScanIntervalHours ?? ''))}
      </SettingRow>

      <SettingRow label={i18n.m.settings.hardware_decode} sentence={i18n.m.settings.hardware_decode_hint} changed={isChanged('hardwareDecode')}>
        <Toggle bind:checked={settings.hardwareDecode} label={i18n.m.settings.hardware_decode} bare />
        {@render wasChanged('hardwareDecode', savedSettings?.hardwareDecode ? i18n.m.settings.enabled : i18n.m.common.off)}
      </SettingRow>

      <SettingRow label={i18n.m.settings.hdr_tone_map_mode} sentence={i18n.m.settings.hdr_tone_map_mode_tip} more={i18n.m.settings.hdr_tone_map_more} controlId="hdr-tone-map-mode" changed={isChanged('hdrToneMapMode')}>
        <select id="hdr-tone-map-mode" class="input" bind:value={settings.hdrToneMapMode}>
          <option value="Software">{i18n.m.settings.hdr_tone_map_software}</option>
          <option value="Hardware">{i18n.m.settings.hdr_tone_map_hardware}</option>
        </select>
        {@render wasChanged('hdrToneMapMode', savedSettings?.hdrToneMapMode === 'Hardware' ? i18n.m.settings.hdr_tone_map_hardware : i18n.m.settings.hdr_tone_map_software)}
      </SettingRow>
    </div>

    <p class="hairline-t mt-4 pt-4 text-caption text-ink-3">
      {i18n.m.settings.auto_run_before}<button type="button" class="focus-ring rounded text-accent hover:underline" onclick={() => router.go('/libraries')}>{i18n.m.nav.libraries}</button>{i18n.m.settings.auto_run_after}
    </p>
  </ConfigSection>
  </div>
  {/if}

  {#if openRoom === 'superResolution'}
  <div class="min-w-0 space-y-5">
  <ConfigSection
    id="super-resolution-engine"
    title={i18n.m.settings.sr_engine_title}
    description={i18n.m.settings.sr_engine_desc}
  >
    <div>
      <SettingRow label={i18n.m.settings.sr_enable} sentence={i18n.m.settings.sr_enable_hint} changed={isSrChanged('enabled')}>
        <Toggle bind:checked={settings.superResolution.enabled} label={i18n.m.settings.sr_enable} bare />
        {@render wasSrChanged('enabled', savedSettings?.superResolution.enabled ? i18n.m.settings.enabled : i18n.m.common.off)}
      </SettingRow>

      <!-- Every engine setting stays hidden until the experimental switch is on, except a saved
           choice that stops every save: it stays visible until another one is saved. -->
      {#if settings.superResolution.enabled || !savedUpscaleIsPossible}
      <SettingRow label={i18n.m.settings.sr_preset} sentence={i18n.m.settings.sr_preset_hint} controlId="sr-preset" tip={i18n.m.settings.sr_preset_tip} changed={isSrChanged('preset')}>
        <select id="sr-preset" class="input" value={settings.superResolution.preset} onchange={(event) => chooseUpscaling({ preset: event.currentTarget.value as SuperResolutionSettings['preset'] })}>
          {#each Object.entries(upscaleModelNames) as [model, name] (model)}<option value={model}>{name}</option>{/each}
        </select>
        {@render wasSrChanged('preset', upscaleModelNames[savedSettings?.superResolution.preset ?? ''] ?? '')}
      </SettingRow>

      <!-- Only the sizes and noise levels the chosen model has: the server refuses to save the rest. -->
      <SettingRow label={i18n.m.settings.sr_scale} sentence={i18n.m.settings.sr_scale_hint} controlId="sr-scale" changed={isSrChanged('scale')}
        disabledReason={onlyUpscaleChoice(upscaleScales) ? i18n.m.settings.sr_only_choice : null}>
        <select id="sr-scale" class="input" aria-describedby={upscaleIsPossible ? undefined : 'sr-impossible'} value={settings.superResolution.scale} disabled={onlyUpscaleChoice(upscaleScales)} onchange={(event) => chooseUpscaling({ scale: Number(event.currentTarget.value) })}>
          {#each withSaved(upscaleScales, settings.superResolution.scale) as scale (scale)}<option value={scale}>{upscaleOption(scaleName(scale), upscaleScales, scale)}</option>{/each}
        </select>
        {#if !upscaleIsPossible}<p id="sr-impossible" class="mt-2 text-xs text-warn" data-upscale-impossible>{i18n.m.settings.sr_impossible}</p>{/if}
        {@render wasSrChanged('scale', `${savedSettings?.superResolution.scale ?? 2}×`)}
      </SettingRow>

      <SettingRow label={i18n.m.settings.sr_noise} sentence={i18n.m.settings.sr_noise_hint} controlId="sr-noise" tip={i18n.m.settings.sr_noise_tip} changed={isSrChanged('noiseLevel')}
        disabledReason={onlyUpscaleChoice(upscaleNoiseLevels) ? i18n.m.settings.sr_only_choice : null}>
        <select id="sr-noise" class="input" aria-describedby={upscaleIsPossible ? undefined : 'sr-impossible'} value={settings.superResolution.noiseLevel} disabled={onlyUpscaleChoice(upscaleNoiseLevels)} onchange={(event) => chooseUpscaling({ noiseLevel: Number(event.currentTarget.value) })}>
          {#each withSaved(upscaleNoiseLevels, settings.superResolution.noiseLevel) as level (level)}<option value={level}>{upscaleOption(noiseNames[level], upscaleNoiseLevels, level)}</option>{/each}
        </select>
        {@render wasSrChanged('noiseLevel', noiseNames[savedSettings?.superResolution.noiseLevel ?? 0] ?? '')}
      </SettingRow>
      {/if}

      {#if settings.superResolution.enabled}

      <SettingRow label={i18n.m.settings.sr_device} sentence={i18n.m.settings.sr_device_hint} controlId="sr-device" tip={i18n.m.settings.sr_device_tip} changed={isSrChanged('device')}>
        <select id="sr-device" class="input" bind:value={settings.superResolution.device}>
          <option value="auto">{i18n.m.settings.sr_device_auto}</option>
          <option value="cpu">{i18n.m.settings.sr_device_cpu}</option>
          {#each gpuDeviceOptions(settings.superResolution.device) as index (index)}
            <option value={`gpu:${index}`}>{tr(i18n.m.settings.sr_device_gpu, { index })}</option>
          {/each}
        </select>
        {#if settings.superResolution.device === 'cpu'}<p class="text-xs text-warn mt-2">{i18n.m.settings.sr_device_no_cpu}</p>{/if}
        {@render wasSrChanged('device', deviceName(savedSettings?.superResolution.device ?? 'auto'))}
      </SettingRow>

      <SettingRow label={i18n.m.settings.sr_binary} sentence={i18n.m.settings.sr_binary_hint} controlId="sr-binary" changed={isSrChanged('binaryPath')}>
        <input id="sr-binary" class="input" bind:value={settings.superResolution.binaryPath} placeholder="realcugan-ncnn-vulkan" />
        {@render wasSrChanged('binaryPath', String(savedSettings?.superResolution.binaryPath ?? ''))}
      </SettingRow>

      <SettingRow label={i18n.m.settings.sr_models} sentence={i18n.m.settings.sr_models_hint} controlId="sr-models" changed={isSrChanged('modelsPath')}>
        <input id="sr-models" class="input" bind:value={settings.superResolution.modelsPath} placeholder="/opt/realcugan-ncnn-vulkan/models" />
        {@render wasSrChanged('modelsPath', String(savedSettings?.superResolution.modelsPath ?? ''))}
      </SettingRow>

      <SettingRow label={i18n.m.settings.sr_esrgan_binary} sentence={i18n.m.settings.sr_esrgan_binary_hint} controlId="sr-esrgan-binary" changed={isSrChanged('realEsrganBinaryPath')}>
        <input id="sr-esrgan-binary" class="input" bind:value={settings.superResolution.realEsrganBinaryPath} placeholder="realesrgan-ncnn-vulkan" />
        {@render wasSrChanged('realEsrganBinaryPath', String(savedSettings?.superResolution.realEsrganBinaryPath ?? ''))}
      </SettingRow>

      <SettingRow label={i18n.m.settings.sr_esrgan_models} sentence={i18n.m.settings.sr_esrgan_models_hint} controlId="sr-esrgan-models" changed={isSrChanged('realEsrganModelsPath')}>
        <input id="sr-esrgan-models" class="input" bind:value={settings.superResolution.realEsrganModelsPath} placeholder="/opt/realesrgan" />
        {@render wasSrChanged('realEsrganModelsPath', String(savedSettings?.superResolution.realEsrganModelsPath ?? ''))}
      </SettingRow>

      <div class="hairline-t pt-4">
        <button type="button" class="btn btn-ghost" onclick={restoreSuperResolutionDefaults}>{i18n.m.settings.sr_restore_defaults}</button>
      </div>
      {/if}
    </div>
  </ConfigSection>

  <!-- Engine checks run against the saved configuration, so they wait for the switch to be saved on. -->
  {#if savedSettings?.superResolution.enabled}
  <ConfigSection
    id="super-resolution-status"
    title={i18n.m.settings.sr_status_title}
    description={i18n.m.settings.sr_status_desc}
  >
    <div class="mb-4 max-w-sm">
      <label class="label" for="sr-status-engine">{i18n.m.settings.sr_status_engine}</label>
      <select id="sr-status-engine" class="input" value={statusEngine} onchange={event => checkEngine(event.currentTarget.value as SuperResolutionEngine)}>
        <option value="realcugan">Real-CUGAN</option>
        <option value="realesrgan">Real-ESRGAN</option>
      </select>
    </div>
    {#if engineLoading || (!engineStatus && !engineError)}
      <div class="surface-sunken p-6 text-center text-ink-4">{i18n.m.common.loading_short}</div>
    {:else}
      <div class="space-y-3">
        {#if engineError}
          <Banner kind="error">{engineError}</Banner>
        {/if}
        {#if engineStatus}
          <div class="surface-sunken space-y-3 p-4 text-sm" data-engine-status>
            <p>
              <span class="font-medium">{i18n.m.settings.sr_status_readiness}</span>
              {engineStatus.readiness === 'Ready' ? i18n.m.settings.sr_status_ready
                : engineStatus.readiness === 'NotInstalled' ? i18n.m.settings.sr_status_not_installed
                : engineStatus.readiness === 'VulkanUnavailable' ? i18n.m.settings.sr_status_no_vulkan
                : i18n.m.settings.sr_status_misconfigured}
            </p>
            <p class="text-ink-3">{tr(i18n.m.settings.sr_status_models, {
              dir: engineStatus.modelDirectory ?? '—',
              root: engineStatus.modelsRoot ?? '—',
            })}</p>
            <p class="text-ink-3">{i18n.m.settings.sr_status_vulkan}: {engineStatus.vulkanLoaderAvailable ? i18n.m.settings.sr_status_vulkan_ok : i18n.m.settings.sr_status_vulkan_missing}</p>
            {#if engineStatus.problems.length}
              <ul class="list-disc pl-5 text-ink-3">
                {#each engineStatus.problems as problem}
                  <li>{problem}</li>
                {/each}
              </ul>
            {/if}
          </div>
        {/if}
        {#if engineProbe}
          <Banner kind={!engineProbe.success ? 'error' : engineProbe.warning ? 'warn' : 'success'}>{!engineProbe.success
            ? (engineProbe.error ?? i18n.m.settings.sr_probe_failed)
            : (engineProbe.warning ?? tr(i18n.m.settings.sr_probe_ok, { device: engineProbe.detectedDevice || engineProbe.deviceUsed || '' }))}</Banner>
          {#if engineProbe.outputTail}
            <details class="min-w-0 text-xs text-ink-3">
              <summary class="focus-ring cursor-pointer rounded font-medium">{i18n.m.wizard.details}</summary>
              <pre class="mt-2 max-h-64 overflow-auto whitespace-pre-wrap break-words rounded-md bg-sunken p-3 font-mono text-ink-2">{engineProbe.outputTail}</pre>
            </details>
          {/if}
        {/if}
        <div class="flex gap-3">
          <button type="button" class="btn btn-ghost" onclick={loadEngineStatus}>{i18n.m.settings.sr_detect}</button>
          <button type="button" class="btn btn-ghost" onclick={probeEngine} disabled={probingEngine}>
            {probingEngine ? i18n.m.settings.sr_probing : i18n.m.settings.sr_probe}
          </button>
        </div>
      </div>
    {/if}
  </ConfigSection>

  <ConfigSection
    id="super-resolution-output"
    title={i18n.m.settings.sr_output_title}
    description={i18n.m.settings.sr_output_desc}
  >
    <p class="text-sm leading-relaxed text-ink-3">{tr(i18n.m.settings.sr_output_math, { scale: settings.superResolution.scale, height: 1080 * settings.superResolution.scale })}</p>
    <p class="text-xs leading-relaxed text-ink-3">{i18n.m.settings.sr_output_limit}</p>
  </ConfigSection>
  {:else if settings.superResolution.enabled}
    <Banner kind="info">{i18n.m.settings.sr_save_to_test}</Banner>
  {/if}
  </div>
  {/if}

  {#if openRoom === 'files'}
  <div class="min-w-0 space-y-5">
  <ConfigSection
    id="global-replacement"
    title={i18n.m.settings.replacement_title}
    description={i18n.m.settings.replacement_desc}
  >
    <div>
      <SettingRow label={i18n.m.settings.dry_run} sentence={i18n.m.settings.dry_run_hint} changed={isChanged('dryRunMode')}>
        <Toggle bind:checked={settings.dryRunMode} label={i18n.m.settings.dry_run} bare />
        {@render wasChanged('dryRunMode', savedSettings?.dryRunMode ? i18n.m.settings.enabled : i18n.m.common.off)}
      </SettingRow>
      {#if !settings.remoteWorkersAvailable}
        <SettingRow label={i18n.m.settings.remote_workers} sentence={i18n.m.settings.remote_workers_hint} disabledReason={tr(i18n.m.settings.set_by_variable, { variable: 'OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS' })}>
          <Toggle checked={false} label={i18n.m.settings.remote_workers} bare disabled />
        </SettingRow>
      {:else}
        <SettingRow label={i18n.m.settings.remote_workers} sentence={i18n.m.settings.remote_workers_hint} changed={isChanged('remoteWorkersEnabled')}>
          <Toggle bind:checked={settings.remoteWorkersEnabled} label={i18n.m.settings.remote_workers} bare />
          {@render wasChanged('remoteWorkersEnabled', savedSettings?.remoteWorkersEnabled ? i18n.m.settings.enabled : i18n.m.common.off)}
        </SettingRow>
        {#if settings.remoteWorkersEnabled}
          <SettingRow label={i18n.m.settings.worker_verification} sentence={i18n.m.settings.worker_verification_hint} changed={isChanged('workerVerificationRequired')}>
            <Toggle bind:checked={settings.workerVerificationRequired} label={i18n.m.settings.worker_verification} bare />
            {@render wasChanged('workerVerificationRequired', savedSettings?.workerVerificationRequired ? i18n.m.settings.enabled : i18n.m.common.off)}
          </SettingRow>
        {/if}
      {/if}
      <SettingRow label={i18n.m.settings.cross_fs} sentence={i18n.m.settings.cross_fs_hint} changed={isChanged('replacementAllowCrossFilesystem')}>
        <Toggle bind:checked={settings.replacementAllowCrossFilesystem} label={i18n.m.settings.cross_fs} bare />
        {@render wasChanged('replacementAllowCrossFilesystem', savedSettings?.replacementAllowCrossFilesystem ? i18n.m.settings.enabled : i18n.m.common.off)}
      </SettingRow>
      <SettingRow label={i18n.m.settings.free_disk} sentence={i18n.m.settings.free_disk_tip} controlId="free-disk" changed={isChanged('minFreeDiskBytes')}>
        <OptionalNumber id="free-disk" bind:value={() => Number(minFreeDiskGiB), (gib) => (minFreeDiskGiB = String(gib))} offLabel={i18n.m.settings.free_disk_off} onLabel={i18n.m.settings.free_disk_on}
          numberLabel={i18n.m.settings.free_disk} unit={i18n.m.settings.gib} startAt={Number(savedMinFreeDiskGiB) || 10} />
        {@render wasChanged('minFreeDiskBytes', Number(savedMinFreeDiskGiB) > 0 ? `${savedMinFreeDiskGiB} ${i18n.m.settings.gib}` : i18n.m.settings.free_disk_off)}
      </SettingRow>
      <SettingRow label={i18n.m.settings.cleanup_retention} sentence={i18n.m.settings.cleanup_retention_tip} controlId="cleanup-retention" changed={isChanged('replacementQuarantineRetentionDays')}>
        <OptionalNumber id="cleanup-retention" bind:value={settings.replacementQuarantineRetentionDays} offLabel={i18n.m.settings.keep_until_approved} onLabel={i18n.m.settings.keep_for_days}
          numberLabel={i18n.m.settings.cleanup_retention} unit={i18n.m.settings.days} startAt={savedSettings?.replacementQuarantineRetentionDays || 30} />
        {@render wasChanged('replacementQuarantineRetentionDays', savedSettings?.replacementQuarantineRetentionDays ? `${savedSettings.replacementQuarantineRetentionDays} ${i18n.m.settings.days}` : i18n.m.settings.keep_until_approved)}
      </SettingRow>
    </div>

    <div class="surface-sunken mt-4 p-4" aria-live="polite" data-cleanup-preview>
      <div class="flex flex-wrap items-center justify-between gap-3">
        <div class="min-w-0">
          <p class="text-xs font-medium text-ink-3">{i18n.m.settings.cleanup_reclaimable}</p>
          {#if cleanupLoading}
            <p class="mt-1 text-sm text-ink-3">{i18n.m.settings.cleanup_calculating}</p>
          {:else if cleanupPreview}
            <p class="mt-0.5 text-xl font-semibold tabular-nums text-ink">{formatSize(cleanupPreview.totalBytes)}</p>
            <p class="mt-1 text-xs text-ink-3">
              {tr(i18n.m.settings.cleanup_breakdown, {
                failedCount: cleanupPreview.failedOutputCount,
                failedSpace: formatSize(cleanupPreview.failedOutputBytes),
                quarantineCount: cleanupPreview.quarantinedOriginalCount + cleanupPreview.quarantinedCopyCount,
                quarantineSpace: formatSize(cleanupPreview.quarantinedOriginalBytes + cleanupPreview.quarantinedCopyBytes),
              })}
            </p>
          {/if}
        </div>
        <button
          class="btn btn-danger"
          onclick={cleanUpNow}
          disabled={cleanupLoading || cleaning || !cleanupPreview || cleanupPreview.totalCount === 0 || cleanupPolicyHasUnsavedChanges()}
        >
          {cleaning ? i18n.m.settings.cleanup_running : i18n.m.settings.cleanup_now}
        </button>
      </div>

      {#if cleanupPreview?.retentionDays === 0}
        <p class="mt-2 text-xs text-ink-3">{i18n.m.settings.cleanup_indefinite}</p>
      {:else if cleanupPreview && cleanupPreview.totalCount === 0}
        <p class="mt-2 text-xs text-ink-3">{i18n.m.settings.cleanup_none}</p>
      {/if}
      {#if cleanupPolicyHasUnsavedChanges()}
        <p class="mt-2 text-xs text-warn">{i18n.m.settings.cleanup_save_first}</p>
      {/if}
      {#if cleanupPreview?.dryRunMode}
        <p class="mt-2 text-xs text-ink-3">{i18n.m.settings.cleanup_dry_run}</p>
      {/if}
      {#if cleanupError}<p class="mt-2 text-xs text-bad">{cleanupError}</p>{/if}
      {#if cleanupMessage}<p class="mt-2 flex items-center gap-1.5 text-xs text-ink-2"><OkMark class="h-3 w-3" />{cleanupMessage}</p>{/if}
    </div>
  </ConfigSection>

  </div>
  {/if}

  {#if openRoom === 'servers'}
  <div class="min-w-0 space-y-5">
    <!-- Media servers (Plex/Jellyfin/Emby): playback-aware pause + post-replacement re-scan. -->
    <ConfigSection
      id="global-media-servers"
      title={i18n.m.settings.media_servers}
      description={i18n.m.settings.media_servers_summary}
    >
      <p class="mb-4 max-w-4xl text-sm leading-relaxed text-ink-3">
        {i18n.m.settings.media_servers_desc}
      </p>

      {#if watcherError}
        <div class="callout tone-bad mb-3">{watcherError}</div>
      {/if}

      {#if watchers.length > 0}
        <ul class="mb-4 divide-y divide-line-soft">
          {#each watchers as w (w.id)}
            <li class="flex flex-wrap items-center gap-x-3 gap-y-2 py-2">
              <span class="badge tone-neutral">{w.type}</span>
              <div class="min-w-0 flex-1">
                <div class="truncate text-sm font-medium text-ink-2">{w.name}</div>
                <div class="truncate font-mono text-caption text-ink-4" title={w.baseUrl}>{w.baseUrl}</div>
              </div>
              <div class="flex flex-wrap items-center gap-2">
                {#if !w.enabled}<span class="badge tone-muted">{i18n.m.settings.disabled}</span>{/if}
                {#if w.refreshOnReplace}{@render explainedBadge('tone-accent', i18n.m.settings.badge_refresh, i18n.m.settings.badge_refresh_title)}{/if}
                {#if !w.showViewerNames}{@render explainedBadge('tone-neutral', i18n.m.settings.badge_viewers_hidden, i18n.m.settings.badge_viewers_hidden_title)}{/if}
                {#if !w.hasToken}{@render explainedBadge('tone-warn', i18n.m.settings.badge_no_token, i18n.m.settings.badge_no_token_title)}{/if}
                <button class="btn btn-sm btn-ghost" onclick={() => startEdit(w)}>{i18n.m.settings.edit}</button>
                <button class="btn btn-sm btn-ghost text-bad" onclick={() => deleteWatcher(w)}>{i18n.m.settings.remove}</button>
              </div>
            </li>
          {/each}
        </ul>
      {:else}
        <p class="mb-4 text-sm text-ink-4">{i18n.m.settings.media_servers_empty}</p>
      {/if}

      <div class="surface-sunken p-4">
        <h3 class="mb-3 text-sm font-semibold text-ink-2">
          {editingId === null ? i18n.m.settings.add_media_server : i18n.m.settings.edit_media_server}
        </h3>
        <div class="grid gap-3 sm:grid-cols-2">
          <div>
            <label class="label" for="watcher-name">{i18n.m.settings.name}</label>
            <input id="watcher-name" class="input" placeholder={i18n.m.settings.media_server_name_ph} bind:value={watcherDraft.name} />
          </div>
          <div>
            <label class="label" for="watcher-type">{i18n.m.settings.type}</label>
            <select id="watcher-type" class="input" bind:value={watcherDraft.type}>
              {#each watcherTypes as t}<option value={t}>{t}</option>{/each}
            </select>
          </div>
          <div>
            <label class="label" for="watcher-url">{i18n.m.settings.base_url}</label>
            <input id="watcher-url" class="input" placeholder="http://192.168.1.10:32400" bind:value={watcherDraft.baseUrl} />
            {#if watcherDraft.type === 'Plex'}
              <p class="mt-2 text-xs text-ink-3">{i18n.m.settings.plex_pick_hint}</p>
            {/if}
          </div>
          <div>
            <label class="label" for="watcher-token">
              {watcherDraft.type === 'Plex' ? i18n.m.settings.plex_token : i18n.m.settings.api_key}
            </label>
            <!-- The sign-in button wraps under the field when a longer label would crush it. -->
            <div class="flex min-w-0 flex-col items-stretch gap-2 sm:flex-row sm:flex-wrap sm:items-center">
              <input
                id="watcher-token"
                class="input min-w-0 sm:flex-[1_1_12rem]"
                type="password"
                placeholder={editingId === null ? '' : i18n.m.settings.keep_current}
                bind:value={watcherDraft.apiToken}
              />
              {#if watcherDraft.type !== 'Emby'}
                {#if connecting}
                  <button class="btn btn-sm btn-ghost whitespace-nowrap" onclick={resetConnect}>{i18n.m.common.cancel}</button>
                {:else}
                  <button class="btn btn-sm whitespace-nowrap" onclick={connect}>
                    {watcherDraft.type === 'Plex' ? i18n.m.settings.sign_in_plex : i18n.m.settings.quick_connect}
                  </button>
                {/if}
              {/if}
            </div>
            {#if connectMessage}
              <p class="mt-2 text-xs text-ink-3">{connectMessage}</p>
            {/if}
            {#if jellyfinCode}
              <p class="mt-1 font-mono text-lg font-semibold tracking-widest text-ink">{jellyfinCode}</p>
            {/if}
            {#if plexServers && plexServers.length}
              <ul class="mt-2 divide-y divide-line-soft overflow-hidden rounded-xl bg-panel">
                {#each plexServers as server}
                  <li>
                    <button
                      class="focus-ring-inset flex min-h-(--control-lg) w-full items-center justify-between gap-3 px-3 py-2 text-left text-sm hover:bg-lit"
                      onclick={() => selectPlexServer(server)}
                    >
                      <span class="min-w-0">
                        <span class="font-medium text-ink-2">{server.name}</span>
                        <span class="block truncate font-mono text-caption text-ink-4">{server.uri}</span>
                      </span>
                      <span class="badge flex-shrink-0 {server.local ? 'tone-accent' : 'tone-muted'}">
                        {server.local ? i18n.m.settings.badge_local : i18n.m.settings.badge_remote}
                      </span>
                    </button>
                  </li>
                {/each}
              </ul>
            {/if}
          </div>
        </div>
        <div class="mt-3 grid gap-3">
          <Toggle bind:checked={watcherDraft.enabled} label={i18n.m.settings.pause_streaming} hint={i18n.m.settings.pause_streaming_hint} />
          <Toggle bind:checked={watcherDraft.refreshOnReplace} label={i18n.m.settings.refresh_replace} hint={i18n.m.settings.refresh_replace_hint} />
          <Toggle bind:checked={watcherDraft.showViewerNames} label={i18n.m.settings.show_viewer_names} hint={i18n.m.settings.show_viewer_names_hint} />
        </div>
        {#if testResult}
          <p class="mt-3 text-sm {testResult.ok ? 'flex items-center gap-1.5 text-ink-2' : 'text-bad'}">
            {#if testResult.ok}
              <OkMark />
              {tr(i18n.m.settings.test_ok, { name: testResult.serverName ?? '' })}{testResult.version ? tr(i18n.m.settings.test_ok_version, { version: testResult.version }) : ''}
            {:else}
              {tr(i18n.m.settings.test_fail, { error: testResult.error ?? '' })}
            {/if}
          </p>
        {/if}
        <div class="mt-4 flex flex-wrap items-center gap-2">
          <button class="btn btn-primary" onclick={saveWatcher} disabled={savingWatcher}>
            {savingWatcher ? i18n.m.settings.saving : editingId === null ? i18n.m.settings.add_media_server_btn : i18n.m.settings.save_changes}
          </button>
          <button
            class="btn"
            onclick={testConnection}
            disabled={testing || (!watcherDraft.baseUrl.trim())}
          >
            {testing ? i18n.m.settings.testing : i18n.m.settings.test_connection}
          </button>
          {#if editingId !== null}
            <button class="btn btn-ghost" onclick={startAdd} disabled={savingWatcher}>{i18n.m.common.cancel}</button>
          {/if}
        </div>
      </div>
    </ConfigSection>
  </div>
  {/if}

  {#if openRoom === 'downloads'}
  <div class="min-w-0 space-y-5">
    <!-- Download managers (Sonarr/Radarr): hold files back while an import is in progress. -->
    <ConfigSection
      id="global-download-managers"
      title={i18n.m.settings.download_managers}
      description={i18n.m.settings.download_managers_summary}
    >
      <p class="mb-4 max-w-4xl text-sm leading-relaxed text-ink-3">
        {i18n.m.settings.download_managers_desc}
      </p>

      {#if arrError}
        <div class="callout tone-bad mb-3">{arrError}</div>
      {/if}

      {#if arrs.length > 0}
        <ul class="mb-4 divide-y divide-line-soft">
          {#each arrs as c (c.id)}
            <li class="flex flex-wrap items-center gap-x-3 gap-y-2 py-2">
              <span class="badge tone-neutral">{c.type}</span>
              <div class="min-w-0 flex-1">
                <div class="truncate text-sm font-medium text-ink-2">{c.name}</div>
                <div class="truncate font-mono text-caption text-ink-4" title={c.baseUrl}>{c.baseUrl}</div>
              </div>
              <div class="flex flex-wrap items-center gap-2">
                {#if !c.enabled}<span class="badge tone-muted">{i18n.m.settings.disabled}</span>{/if}
                {#if c.enabled && c.rescanAfterChanges}{@render explainedBadge('tone-neutral', i18n.m.settings.badge_rescans, i18n.m.settings.arr_rescan_hint)}{/if}
                {#if c.enabled && c.webhookEnabled}{@render explainedBadge('tone-neutral', i18n.m.settings.badge_webhook, i18n.m.settings.badge_webhook_title)}{/if}
                {#if !c.hasApiKey}{@render explainedBadge('tone-warn', i18n.m.settings.badge_no_key, i18n.m.settings.badge_no_key_title)}{/if}
                <button class="btn btn-sm btn-ghost" onclick={() => startEditArr(c)}>{i18n.m.settings.edit}</button>
                <button class="btn btn-sm btn-ghost text-bad" onclick={() => deleteArr(c)}>{i18n.m.settings.remove}</button>
              </div>
            </li>
          {/each}
        </ul>
        <div class="mb-4">
          <button type="button" class="btn btn-ghost" onclick={checkArrTracking} disabled={checkingArrTracking}>{checkingArrTracking ? i18n.m.settings.arr_tracking_checking : i18n.m.settings.arr_tracking_check}</button>
          <p class="mt-1 text-xs text-ink-4">{i18n.m.settings.arr_tracking_hint}</p>
          {#if arrTracking}
            <ul class="mt-2 space-y-1 text-sm" data-testid="arr-tracking" role="status">
              {#each arrTracking as result (result.id)}
                <li class={result.reachable ? 'text-ink-2' : 'text-bad'}>
                  {result.reachable
                    ? tr(i18n.m.settings.arr_tracking_result, { name: result.name, tracked: result.trackedFiles, found: result.foundInLibraries, unclear: result.unclear, notFound: result.notFound })
                    : tr(i18n.m.settings.arr_tracking_unreachable, { name: result.name })}
                </li>
              {/each}
            </ul>
          {/if}
        </div>
      {:else}
        <p class="mb-4 text-sm text-ink-4">{i18n.m.settings.download_managers_empty}</p>
      {/if}

      <div class="surface-sunken p-4">
        <h3 class="mb-3 text-sm font-semibold text-ink-2">
          {editingArrId === null ? i18n.m.settings.add_download_manager : i18n.m.settings.edit_download_manager}
        </h3>
        <div class="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <div>
            <label class="label" for="arr-name">{i18n.m.settings.name}</label>
            <input id="arr-name" class="input" placeholder={i18n.m.settings.arr_name_ph} bind:value={arrDraft.name} />
          </div>
          <div>
            <label class="label" for="arr-type">{i18n.m.settings.type}</label>
            <select id="arr-type" class="input" bind:value={arrDraft.type}>
              {#each arrTypes as t}<option value={t}>{t}</option>{/each}
            </select>
          </div>
          <div>
            <label class="label" for="arr-url">{i18n.m.settings.base_url}</label>
            <input id="arr-url" class="input" placeholder="http://192.168.1.10:8989" bind:value={arrDraft.baseUrl} />
          </div>
          <div>
            <label class="label" for="arr-key">{i18n.m.settings.api_key}</label>
            <input
              id="arr-key"
              class="input"
              type="password"
              placeholder={editingArrId === null ? '' : i18n.m.settings.keep_current}
              bind:value={arrDraft.apiKey}
            />
          </div>
        </div>
        <div class="mt-3">
          <Toggle bind:checked={arrDraft.enabled} label={i18n.m.settings.enabled} hint={i18n.m.settings.arr_enabled_hint} />
        </div>
        <div class="mt-3">
          <Toggle bind:checked={arrDraft.rescanAfterChanges} label={i18n.m.settings.arr_rescan} hint={i18n.m.settings.arr_rescan_hint} />
        </div>
        <fieldset class="mt-4">
          <legend class="text-sm font-semibold text-ink-2">{i18n.m.settings.arr_webhook_mapping_title}</legend>
          <p class="mt-1 max-w-3xl text-xs text-ink-4">{tr(i18n.m.settings.arr_webhook_mapping_hint, { type: arrDraft.type })}</p>
          <div class="mt-2 grid gap-3 sm:grid-cols-2">
            <div>
              <label class="label" for="arr-remote-path">{tr(i18n.m.settings.arr_webhook_mapping_remote, { type: arrDraft.type })}</label>
              <input id="arr-remote-path" class="input font-mono" placeholder="/tv" bind:value={arrDraft.remotePathPrefix} />
            </div>
            <div>
              <label class="label" for="arr-local-path">{i18n.m.settings.arr_webhook_mapping_local}</label>
              <input id="arr-local-path" class="input font-mono" placeholder="/data/tv" bind:value={arrDraft.localPathPrefix} />
            </div>
          </div>
        </fieldset>
        <div class="mt-4 flex flex-wrap items-center gap-2">
          <button class="btn btn-primary" onclick={saveArr} disabled={savingArr}>
            {savingArr ? i18n.m.settings.saving : editingArrId === null ? i18n.m.settings.add_download_manager_btn : i18n.m.settings.save_changes}
          </button>
          {#if editingArrId !== null}
            <button class="btn btn-ghost" onclick={startAddArr} disabled={savingArr}>{i18n.m.common.cancel}</button>
          {/if}
        </div>
        {#if editingArr}
          {#key editingArr.id}
            <ArrWebhookPanel connection={editingArr} onChange={loadArrs} />
          {/key}
        {:else}
          <p class="mt-4 border-t border-line-soft pt-4 text-xs text-ink-4">{i18n.m.settings.arr_webhook_save_first}</p>
        {/if}
      </div>
    </ConfigSection>
  </div>
  {/if}

  {#if openRoom === 'notifications'}
  <div
    class="min-w-0"
  >
  <ConfigSection
    id="global-notifications"
    title={i18n.m.settings.room_notifications}
    description={i18n.m.settings.notifications_desc}
  >

    {#if targetError}
      <div class="callout tone-bad mb-3">{targetError}</div>
    {/if}
    {#if targetMessage}
      <div class="callout tone-ok mb-3" aria-live="polite">{targetMessage}</div>
    {/if}

    {#if targets.length > 0}
      <ul class="mb-4 divide-y divide-line-soft">
        {#each targets as t (t.id)}
          <li class="flex flex-wrap items-center gap-x-3 gap-y-2 py-2">
            <span class="badge tone-neutral">{t.type}</span>
            <div class="min-w-0 flex-1">
              <div class="truncate text-sm font-medium text-ink-2">{t.name}</div>
              <div class="truncate font-mono text-caption text-ink-4" title={t.url}>{t.url}</div>
            </div>
            <div class="flex flex-wrap items-center gap-2">
              {#if !t.enabled}<span class="badge tone-muted">{i18n.m.settings.disabled}</span>{/if}
              {#if t.type === 'Telegram' && !t.hasToken}<span class="badge tone-warn">{i18n.m.settings.badge_no_token}</span>{/if}
              {#if t.notifyOnReplacement}<span class="badge tone-accent">{i18n.m.settings.badge_replaced}</span>{/if}
              {#if t.notifyOnFailure}<span class="badge tone-warn">{i18n.m.settings.badge_failed}</span>{/if}
              <button class="btn btn-sm btn-ghost" onclick={() => testTarget(t)} disabled={testingTargetId !== null}>
                {testingTargetId === t.id ? i18n.m.settings.testing : i18n.m.settings.send_test}
              </button>
              <button class="btn btn-sm btn-ghost" onclick={() => startEditTarget(t)}>{i18n.m.settings.edit}</button>
              <button class="btn btn-sm btn-ghost text-bad" onclick={() => deleteTarget(t)}>{i18n.m.settings.remove}</button>
            </div>
          </li>
        {/each}
      </ul>
    {:else}
      <p class="mb-4 text-sm text-ink-4">{i18n.m.settings.targets_empty}</p>
    {/if}

    <div class="surface-sunken p-4">
      <h3 class="mb-3 text-sm font-semibold text-ink-2">
        {editingTargetId === null ? i18n.m.settings.add_target : i18n.m.settings.edit_target}
      </h3>
      <div class="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <div>
          <label class="label" for="target-name">{i18n.m.settings.name}</label>
          <input id="target-name" class="input" placeholder={i18n.m.settings.target_name_ph} bind:value={targetDraft.name} />
        </div>
        <div>
          <label class="label" for="target-type">{i18n.m.settings.type}</label>
          <select id="target-type" class="input" bind:value={targetDraft.type}>
            {#each notificationTypes as t}<option value={t}>{t}</option>{/each}
          </select>
        </div>
        <div>
          <label class="label" for="target-url">{targetDraft.type === 'Telegram' ? i18n.m.settings.chat_id : i18n.m.settings.url}</label>
          <input
            id="target-url"
            class="input"
            placeholder={targetDraft.type === 'Telegram'
              ? i18n.m.settings.telegram_chat_id_ph
              : targetDraft.type === 'Discord'
                ? i18n.m.settings.discord_url_ph
                : i18n.m.settings.ntfy_url_ph}
            bind:value={targetDraft.url}
          />
          {#if targetDraft.type === 'Discord'}
            <p class="mt-1 text-caption text-ink-4">{i18n.m.settings.discord_hint}</p>
          {:else if targetDraft.type === 'Telegram'}
            <p class="mt-1 text-caption text-ink-4">{i18n.m.settings.telegram_hint}</p>
          {/if}
        </div>
        <div>
          <label class="label" for="target-token">
            {targetDraft.type === 'Telegram' ? i18n.m.settings.bot_token : i18n.m.settings.token}
            {#if targetDraft.type !== 'Telegram'}<span class="text-ink-4">{i18n.m.settings.optional}</span>{/if}
          </label>
          <input
            id="target-token"
            class="input"
            type="password"
            required={telegramTokenRequired}
            placeholder={editingTargetId === null ? '' : i18n.m.settings.keep_current}
            bind:value={targetDraft.token}
          />
        </div>
      </div>
      <div class="mt-3 grid gap-3">
        <Toggle bind:checked={targetDraft.enabled} label={i18n.m.settings.enabled} />
        <Toggle bind:checked={targetDraft.notifyOnReplacement} label={i18n.m.settings.notify_replaced} />
        <Toggle bind:checked={targetDraft.notifyOnFailure} label={i18n.m.settings.notify_failed} />
      </div>
      <div class="mt-4 flex flex-wrap items-center gap-2">
        <button class="btn btn-primary" onclick={saveTarget} disabled={savingTarget || (telegramTokenRequired && !targetDraft.token.trim())}>
          {savingTarget ? i18n.m.settings.saving : editingTargetId === null ? i18n.m.settings.add_target_btn : i18n.m.settings.save_changes}
        </button>
        {#if editingTargetId !== null}
          <button class="btn btn-ghost" onclick={startAddTarget} disabled={savingTarget}>{i18n.m.common.cancel}</button>
        {/if}
      </div>
    </div>
  </ConfigSection>
  </div>
  {/if}

  {#if openRoom === 'system'}
    <ConfigSection id="appearance" title={i18n.m.settings.appearance_title} description={i18n.m.settings.appearance_desc}>
      <fieldset class="mb-4 min-w-0">
        <legend class="mb-2 text-sm font-medium text-ink-2">{i18n.m.settings.colour_scheme}</legend>
        <div class="grid max-w-md gap-2 sm:grid-cols-3">
          {#each colourSchemes as scheme (scheme)}
            <label class="choice flex min-h-(--control-lg) items-center gap-2 rounded-field px-3 py-2" class:choice-selected={theme.scheme === scheme}>
              <input type="radio" name="colour-scheme" class="radio" value={scheme} checked={theme.scheme === scheme} onchange={() => { theme.scheme = scheme; void api.saveAppearance(scheme).catch(() => {}) }} />
              <img src={brandAsset(theme.isDark, false, true, scheme)} width="28" height="28" alt="" />
              <span class="min-w-0 text-sm font-medium wrap-anywhere">{i18n.m.settings[`scheme_${scheme}`]}</span>
            </label>
          {/each}
        </div>
      </fieldset>
      <div class="max-w-md">
        <Toggle bind:checked={theme.enhanced} label={i18n.m.settings.colour_blind_mode} describedBy="colour-blind-description" />
        <p id="colour-blind-description" class="text-caption text-ink-3">{i18n.m.settings.colour_blind_desc}</p>
      </div>
    </ConfigSection>
    <LoggingPanel />
    <div
        class="min-w-0"
    >
      <ToolsPanel />
    </div>
  {/if}

  {#if openRoom === 'workers'}
    <div
        class="min-w-0"
    >
      <WorkersPanel />
    </div>
  {/if}

  {#if openRoom === 'system'}
  <div
    class="min-w-0 space-y-5"
  >
  <ConfigSection
    id="global-backup"
    title={i18n.m.settings.backup_title}
    description={i18n.m.settings.backup_summary}
  >
    <p class="mb-4 max-w-4xl text-sm leading-relaxed text-ink-3">
      {i18n.m.settings.backup_desc}
    </p>

    {#if backupError}
      <div class="callout tone-bad mb-3 whitespace-pre-line [overflow-wrap:anywhere]">{backupError}</div>
    {/if}
    {#if backupMessage}
      <div class="callout tone-ok mb-3">{backupMessage}</div>
    {/if}
    {#each backupWarnings as warning (warning)}
      <div class="callout tone-warn mb-3 [overflow-wrap:anywhere]">{warning}</div>
    {/each}

    <div class="flex flex-wrap items-center gap-3">
      <button class="btn" onclick={exportConfig}>{i18n.m.settings.export_config}</button>
      <button class="btn" onclick={() => fileInput?.click()} disabled={importing}>
        {importing ? i18n.m.settings.importing : i18n.m.settings.import_config}
      </button>
      <input bind:this={fileInput} type="file" accept="application/json,.json" class="hidden" onchange={importConfig} />
    </div>

  </ConfigSection>

  <ConfigSection
    id="global-first-run"
    title={i18n.m.settings.restart_setup_title}
    description={i18n.m.settings.restart_setup_desc}
  >
    <button class="btn w-full sm:w-auto" onclick={restartSetup} disabled={restartingSetup}>
      <Icon name="retry" class="h-4 w-4 {restartingSetup ? 'animate-spin' : ''}" />
      {restartingSetup ? i18n.m.settings.restarting_setup : i18n.m.settings.restart_setup}
    </button>
  </ConfigSection>
  </div>
  {/if}

  {#if openRoom === 'about'}
    <div class="min-w-0">
      <AboutPanel />
    </div>
  {/if}

  </div>

  {#if changedCount > 0 || message}
    <div class="card mt-6 flex flex-wrap items-center gap-3 p-4 {changedCount > 0 ? 'sticky-actions' : ''}" data-settings-actions>
      {#if changedCount > 0}
        <span class="text-sm font-semibold text-ink">
          {plural(changedCount, i18n.m.settings.unsaved_changes_one, i18n.m.settings.unsaved_changes_other)}
        </span>
      {/if}
      {#if message}<span class="inline-flex items-center gap-1.5 text-sm text-ink-2" role="status"><OkMark />{message}</span>{/if}
      <span class="flex-1"></span>
      {#if changedCount > 0}
        <button class="btn btn-lg btn-ghost" onclick={discardAll} disabled={saving}>
          {i18n.m.settings.discard}
        </button>
        <button class="btn btn-lg btn-primary" onclick={save} disabled={saving}>
          {saving ? i18n.m.settings.saving : i18n.m.settings.save_settings}
        </button>
      {/if}
    </div>
  {/if}
{/if}

</div>
