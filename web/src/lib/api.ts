// Typed client for the Optimisarr API. All HTTP lives here, not in components.
import type { DailySaving } from './savings-chart'
import { i18n, t } from './i18n/i18n.svelte'

const ADMIN_TOKEN_KEY = 'optimisarr.adminToken'

let authRequiredHandler: (() => void) | null = null

export class AuthRequiredError extends Error {
  constructor(message = 'Admin token required.') {
    super(message)
    this.name = 'AuthRequiredError'
  }
}

export function getAdminToken(): string | null {
  if (typeof localStorage === 'undefined') return null
  const token = localStorage.getItem(ADMIN_TOKEN_KEY)
  return token && token.trim().length > 0 ? token : null
}

export function setAdminToken(token: string) {
  if (typeof localStorage === 'undefined') return
  localStorage.setItem(ADMIN_TOKEN_KEY, token)
}

export function clearAdminToken() {
  if (typeof localStorage === 'undefined') return
  localStorage.removeItem(ADMIN_TOKEN_KEY)
}

export function setAuthRequiredHandler(handler: (() => void) | null) {
  authRequiredHandler = handler
}

export type Health = {
  status: string
  service: string
  version: string | null
  checkedAt: string
}

export type AuthStatus = {
  required: boolean
}

export type SetupState = {
  version: number
  completedStep: number
  currentStep: number
  stepCount: number
  completed: boolean
}

export type SetupPath = {
  name: string
  role: 'config' | 'work' | 'quarantine' | 'library'
  libraryId: number | null
  path: string
  exists: boolean
  readable: boolean
  writable: boolean
  issue: 'none' | 'missing' | 'unreadable' | 'unwritable' | 'lowSpace'
  fileSystemId: string | null
  mountId: string | null
  mountPoint: string | null
  fileSystemType: string | null
  availableBytes: number | null
  totalBytes: number | null
  requiredFreeBytes: number | null
}

export type SetupStorageRelationship = {
  libraryId: number
  libraryName: string
  workAtomic: boolean | null
  quarantineAtomic: boolean | null
}

export type SetupReadiness = {
  databaseAvailable: boolean
  ready: boolean
  platform: 'local' | 'compose' | 'unraid' | 'truenas'
  paths: SetupPath[]
  storageRelationships: SetupStorageRelationship[]
  tools: ToolCheck[]
  recommendation: SetupRecommendation
}

export type SetupRecommendation = {
  encoderMode: 'Cpu' | 'NvidiaNvenc' | 'IntelQsv' | 'Vaapi' | 'AmdAmf'
  hardwareDecode: boolean
  vmafTier: 'Off' | 'Balanced' | 'Keep'
  scheduleStart: string
  scheduleEnd: string
  encoderReason: 'nvidia' | 'amd' | 'intel' | 'vaapi' | 'cpu'
  vmafReason: 'cuda-balanced' | 'cpu-cost' | 'unavailable'
}

export type SetupApplyReceipt = {
  state: SetupState
  libraryCount: number
  settingsApplied: boolean
  recommendationsApplied: boolean
  alreadyApplied: boolean
}

export type ToolCheck = {
  name: string
  command: string
  available: boolean
  required: boolean
  version: string | null
  error: string | null
}

export type EncoderCapability = {
  name: string
  codec: string
  mode: string
  available: boolean
}

export type HardwareCapability = {
  hardwareAccelerators: string[]
  encoders: EncoderCapability[]
  nvidiaRuntimeAvailable: boolean
  driDeviceAvailable: boolean
  error: string | null
}

export type WorkPlacement = 'Anywhere' | 'LocalOnly' | 'PreferWorker' | 'WorkerOnly'
/** How a library judges upscaled results: VMAF measures closeness to the original, which upscaling changes on purpose. */
export type SuperResolutionQualityCheck = 'BrokenFramesOnly' | 'FullGate' | 'Off'

export type LibraryRules = {
  priority: number
  minFileSizeBytes: number | null
  maxHeight: number | null
  videoDownscaleHeight: number | null
  maxFrameRate: number | null
  cropBlackBars: boolean
  reencodeSameCodecAboveBytes: number | null
  skipEfficientSources: boolean
  targetVideoCodec: string | null
  targetContainer: string | null
  hdrHandling: string | null
  optimiseDolbyVision: boolean
  /** Deinterlace sources reported as interlaced instead of leaving them untouched. */
  deinterlaceVideo: boolean
  /** How strongly video re-encodes reduce noise, such as tape grain. */
  noiseReduction: NoiseReduction
  /** The longest gap between keyframes, in whole seconds; null keeps the encoder default. Absent from servers before it existed. */
  keyframeIntervalSeconds?: number | null
  excludePaths: string | null
  excludeHardLinkedFiles: boolean
  skipSourceCodecs: string | null
  contentTune: string | null
  maxBitrateKbps: number | null
  minBitrateKbps: number | null
  strongerAdaptiveQuantisation: boolean
  qualityCrf: number | null
  encoderPreset: string | null
  audioTargetCodec: string | null
  audioBitrateKbps: number | null
  videoAudioCodec: string | null
  videoAudioBitrateKbps: number | null
  downmixToStereo: boolean
  /** Map a 5.1(side) source onto the standard 5.1 order Opus writes. */
  normalizeOpusChannelLayout: boolean
  /** Trim silence from the very start and end of music files. Absent from servers before it existed. */
  trimAudioSilence?: boolean
  /** Quieter than this, in dB, counts as silence. */
  audioSilenceThresholdDb?: number
  /** The shortest silence, in seconds, that is trimmed from an edge. */
  audioSilenceMinimumSeconds?: number
  /** Also trim music files the library does not convert, keeping their format. Absent from servers before it existed. */
  trimSilenceWithoutConverting?: boolean
  /** Video jobs in this library run through the super-resolution pipeline. */
  superResolutionEnabled: boolean
  superResolutionQualityCheck: SuperResolutionQualityCheck
  /** All null means Real-CUGAN with the server's settings. */
  superResolutionEngine: SuperResolutionEngine | null
  superResolutionModel: string | null
  superResolutionScale: number | null
  keepAudioLanguages: string | null
  keepSubtitleLanguages: string | null
  /**
   * A job that only removes tracks rewrites the file only when they are at least this share of it.
   * Null sets no minimum. Absent from servers before it existed.
   */
  minimumTrackRemovalSavingPercent?: number | null
  /** As the percentage, in bytes; with both set a file must meet both. */
  minimumTrackRemovalSavingBytes?: number | null
  reencodeLossyAudio: boolean
  targetImageFormat: string | null
  imageQuality: number | null
  reencodeLossyImages: boolean
  imageDownscaleMode: string
  imageDownscaleValue: number
  moveOnComplete: boolean
  targetFolder: string | null
  moveOverwrite: boolean
  minVmafHarmonicMean: number | null
  minVmafMin: number | null
  vmafQualityGateEnabled: boolean | null
  minVmafCatastrophicMin: number | null
  clipVmafEnabled: boolean | null
  vmafFrameSubsample: number | null
  durationTolerancePercent: number
  requireAudioRetained: boolean
  requireSubtitlesRetained: boolean
  requireSizeReduction: boolean
  minimumSizeSavingPercent: number | null
  maximumSizeSavingPercent: number | null
  audioLoudnessGateEnabled: boolean
  maxLoudnessDriftLufs: number
  adaptiveAudioQuality?: boolean
  adaptiveImageQuality?: boolean
  adaptiveSoundtrackQuality?: boolean
  imagePerceptualReportingEnabled?: boolean
  imagePerceptualGateEnabled?: boolean
  minimumImagePerceptualScore?: number | null
  soundtrackQualityReportingEnabled?: boolean
  soundtrackQualityGateEnabled?: boolean
  maximumSoundtrackQualityDistance?: number | null
  audioQualityReportingEnabled?: boolean
  audioQualityGateEnabled?: boolean
  maximumAudioQualityDistance?: number | null
  audioClippingGateEnabled: boolean
  maxTruePeakDbtp: number
  imageQualityGateEnabled: boolean
  minimumImageSsim: number
  imageMetadataGateEnabled: boolean
  videoQualityStrategy: 'Fixed' | 'AdaptiveVmaf'
  /** Where this library's video re-encodes may run once remote workers are on. Ignored while they are off. */
  workPlacement: WorkPlacement
  autoEnqueueEnabled: boolean
  autoEnqueueWindowStart: string
  autoEnqueueWindowEnd: string
  autoReplace: boolean
}

export type LibraryAccess = {
  path: string
  exists: boolean
  readable: boolean
  writable: boolean
  ok: boolean
  message: string
  issue: 'none' | 'missing' | 'unreadable' | 'unwritable'
  fileSystemId: string | null
  mountId: string | null
  mountPoint: string | null
  fileSystemType: string | null
  availableBytes: number | null
  totalBytes: number | null
  atomicWithWork: boolean | null
  atomicWithQuarantine: boolean | null
}

/** The server's answer about a folder for "save optimised files in another folder". */
export type TargetFolderCheck = {
  path: string
  allowed: boolean
  reason: 'none' | 'insideLibrary' | 'workFolder' | 'quarantine' | 'missing' | 'unwritable'
  libraryName: string | null
  message: string
  availableBytes: number | null
}

export type Library = LibraryRules & {
  id: number
  name: string
  path: string
  mediaType: string
  ruleProfile: string
  enabled: boolean
  lastAutoEnqueueAt: string | null
  fileCount: number
  createdAt: string
  updatedAt: string
}

export type SaveLibrary = LibraryRules & {
  name: string
  path: string
  mediaType: string
  ruleProfile: string
  enabled: boolean
}

export { newLibraryDefaults } from './library-defaults'

export type RuleProfileSpec = {
  profile: string
  codec: string | null
  container: string | null
  crf: number | null
  hdrHandling: string
  videoAudioCodec: string | null
  videoAudioBitrateKbps: number
  audioTargetCodec?: string
  audioBitrateKbps?: number
  downmixToStereo: boolean
  minFileSizeBytes: number
  /** Whether the preset leaves files alone that are already small for their picture. AV1 tries them. */
  skipsEfficientSources: boolean
}

export type LibraryOptions = {
  mediaTypes: string[]
  ruleProfiles: string[]
  ruleProfileSpecs: RuleProfileSpec[]
  hdrHandlings: string[]
  videoCodecs: string[]
  containers: string[]
  encoderPresets: string[]
  legacyEncoderPresets: string[]
  imageFormats: string[]
  hardwareQualityHeadroom: number
}

/** The Real-CUGAN super-resolution engine section. The engine itself is fixed — these
 * fields configure it: the preset names the engine's model directory (mixed → models-se, the
 * upstream default set; pro → models-pro; nose → models-nose), the scale is the upscale factor,
 * the noise level is the engine's denoise level (-1 conservative, 0 none, 1-3 strength), and the
 * device is 'auto', 'cpu', or 'gpu:<index>' for a verified Vulkan device. Paths point at the
 * engine executable and its model directory; empty resolves the binary on PATH and the models
 * beside it. */
export type SuperResolutionSettings = {
  enabled: boolean
  preset: 'mixed' | 'pro' | 'nose'
  scale: number
  noiseLevel: number
  device: string
  binaryPath: string
  modelsPath: string
  realEsrganBinaryPath: string
  realEsrganModelsPath: string
}

export type SuperResolutionEngine = 'realcugan' | 'realesrgan'

export type SuperResolutionReadiness = 'NotInstalled' | 'Misconfigured' | 'VulkanUnavailable' | 'Ready'

export type SuperResolutionStatus = {
  engine: string
  readiness: SuperResolutionReadiness
  binaryFound: boolean
  binaryPath: string | null
  modelsFound: boolean
  modelsRoot: string | null
  modelDirectory: string | null
  missingModelFile: string | null
  vulkanLoaderAvailable: boolean
  enabled: boolean
  preset: string
  scale: number
  noiseLevel: number
  device: string
  problems: string[]
}

export type SuperResolutionProbe = {
  success: boolean
  exitCode: number | null
  error: string | null
  outputTail: string | null
  deviceUsed: string | null
  detectedDevice?: string | null
  usingSoftwareVulkan?: boolean
  warning?: string | null
}

export type Settings = {
  maxConcurrentJobs: number
  minFreeDiskBytes: number
  cpuThreadLimit: number
  libraryScanIntervalHours: number
  encoderMode: string
  hardwareDecode: boolean
  hdrToneMapMode: 'Software' | 'Hardware'
  replacementAllowCrossFilesystem: boolean
  dryRunMode: boolean
  replacementQuarantineRetentionDays: number
  /** Opt-in. Off by default: one container stays the complete, uncomplicated way to run this. */
  remoteWorkersEnabled: boolean
  workerVerificationRequired: boolean
  /** Groundwork only in this release: the switch and the Workers tab exist only when the server
   * was started with OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS=true. */
  remoteWorkersAvailable: boolean
  workloadConcurrencyMode: 'Automatic' | 'Manual'
  nonVideoSlots: number
  evidenceValidationSlots: number
  automaticNonVideoSlots: number
  automaticEvidenceValidationSlots: number
  superResolution: SuperResolutionSettings
}

export type WorkloadLaneStatus = {
  lane: 'Video' | 'NonVideo' | 'Evidence' | 'Finalization' | 'Workers'
  active: number
  capacity: number
  waiting: number
  reason: string | null
}

export type QuarantinedCopy = { path: string; quarantinePath: string; sizeBytes: number }

/** Spare copies from one duplicate group, and the copies kept in their place. */
export type QuarantinedDuplicates = {
  id: string
  state: 'Quarantined' | 'Purging' | 'NeedsAttention'
  heldSince: string
  attentionReason: string | null
  keptPaths: string[]
  copies: QuarantinedCopy[]
}

export type DuplicateCleanupRefusal = 'ManagerUnavailable' | 'Ignored' | 'LibraryType' | 'PossiblyTracked' | 'NamesDiffer' | 'SeparateLibraries' | 'SharedExtra' | 'NothingToMove'

export type DuplicateCleanupPreview = {
  ready: boolean
  groups: number
  copies: number
  bytesToFree: number
  leftAlone: Partial<Record<DuplicateCleanupRefusal, number>>
}

export type AutoDuplicateCleanupOutcome = 'Cleaned' | 'NothingToClean' | 'DryRun' | 'TooManyFiles' | 'ScanFailed' | 'PartlyCleaned' | 'CleanupFailed' | 'ManagerUnavailable' | 'Stopped'

export type AutoDuplicateCleanup = {
  libraryId: number
  enabled: boolean
  supported: boolean
  dryRun: boolean
  lastRunAt: string | null
  lastOutcome: AutoDuplicateCleanupOutcome | null
  lastMoved: number
  lastBytes: number
  nextRunAfter: string | null
}

export type DuplicateCleanupStatus = {
  libraryId: number
  running: boolean
  total: number
  done: number
  moved: number
  bytesHeld: number
  failures: { path: string; reason: string }[]
  interrupted?: boolean
}

export type TimedCleanupPreview = {
  retentionDays: number
  dryRunMode: boolean
  failedOutputCount: number
  failedOutputBytes: number
  quarantinedOriginalCount: number
  quarantinedOriginalBytes: number
  quarantinedCopyCount: number
  quarantinedCopyBytes: number
  planToken: string
  totalCount: number
  totalBytes: number
}

export type TimedCleanupRunResult = {
  preview: TimedCleanupPreview
  cleanedCount: number
  reclaimedBytes: number
}

export type ConfigSnapshot = {
  version: number
  exportedAt: string
  settings: Record<string, string>
  libraries: unknown[]
  activityWatchers: unknown[]
  notificationTargets: unknown[]
  arrConnections: unknown[]
}

export type ConfigImportResult = {
  applied: boolean
  errors: string[]
  librariesCreated: number
  librariesUpdated: number
  watchersCreated: number
  watchersUpdated: number
  targetsCreated: number
  targetsUpdated: number
  arrConnectionsCreated: number
  arrConnectionsUpdated: number
  settingsApplied: number
  // Entries as "Name (Provider)", for the person to look at.
  secretsCleared: string[]
  addedBesideSameName: string[]
}

// Only the settings the server actually repeats in /api/queue/status; the rest live in /api/settings.
export type QueueStatus = Pick<Settings, 'maxConcurrentJobs' | 'minFreeDiskBytes' | 'cpuThreadLimit' | 'encoderMode'> & {
  canStart: boolean
  blockedReason: string | null
  // True only for the operator's durable pause; automatic playback/disk gates never set this.
  manuallyPaused: boolean
  manualPauseMode: 'inactive' | 'suspended' | 'partial' | 'dispatchOnly'
  runningEncodesSuspended: boolean
  suspendedEncodeCount: number
  pauseFailedEncodeCount: number
  runningJobs: number
  // True when at least one running job is using a hardware (GPU) video encoder.
  hardwareAccelerated: boolean
  freeDiskBytes: number | null
  workRoot: string
  // Set when dispatch is ready but nothing starts because every queued job's library auto-optimise
  // window is shut, e.g. "1605 job(s) waiting for the TV optimise window (00:00–05:00)".
  waitingReason: string | null
  workloadLanes?: WorkloadLaneStatus[]
  // What is playing and who is watching while media-server playback holds the queue; empty
  // otherwise. A watcher that hides viewers sends no user or device.
  playbackHolds?: PlaybackHold[]
}

export type PlaybackHold = {
  artworkUrl?: string | null
  watcher: string
  kind: 'Episode' | 'Movie' | 'Track' | 'Other'
  title: string | null
  series: string | null
  season: number | null
  episode: number | null
  year: number | null
  artist: string | null
  user: string | null
  device: string | null
  paused: boolean
}

export type LibrarySaving = {
  libraryId: number
  libraryName: string
  mediaType: string
  bytesSaved: number
  originalBytes: number
  optimisedBytes: number
  filesOptimised: number
}

export type Stats = {
  bytesSaved: number
  originalBytes: number
  optimisedBytes: number
  filesOptimised: number
  averageSavingPercent: number
  inQuarantine: number
  quarantineReclaimableBytes: number
  queued: number
  running: number
  readyToReplace: number
  failed: number
  libraries: number
  enabledLibraries: number
  discoveredFiles: number
  byLibrary?: LibrarySaving[]
}

export type VerificationCheck = {
  name: string
  outcome: 'Passed' | 'Failed'
  detail: string
}

export type SoundtrackSearchSummary = {
  encoder: string | null
  baselineKbps: number
  maximumDistance: number | null
  unavailable: string | null
  tracks: {
    track: { sourceAudioIndex: number; outputIndex: number; language: string | null; title: string | null }
    result: PerceptualSearchSummary['result']
  }[]
}

export type PerceptualSearchSummary = {
  kind: 'Audio' | 'Image'
  encoder: string
  sourceSha256: string
  measurementLocation: string
  retryValue?: number | null
  minimumValue?: number | null
  preparationBlocked?: boolean
  minimumImageScore: number | null
  maximumAudioDistance: number | null
  audioWindows: { startSeconds: number; durationSeconds: number }[]
  result: {
    decision: { nextValue: number | null; selectedValue: number; fellBack: boolean; reason: string }
    probes: { value: number; encodedBytes: number; measurement: { available: boolean; meetsTarget: boolean; score: number | null; error: string | null; imageSsim?: number | null; loudnessDriftLufs?: number | null; targetDetail?: string | null } }[]
  }
}

export type VerificationReport = {
  perceptualSearch?: PerceptualSearchSummary | null
  soundtrackSearch?: SoundtrackSearchSummary | null
  checks: VerificationCheck[]
  imagePerceptualQuality?: ImagePerceptualReport | null
  soundtrackQuality?: SoundtrackQualityReport | null
  audioQuality?: AudioQualityReport | null
  context?: VerificationContext | null
}

export type ImagePerceptualReport = {
  measurement: { width: number; height: number; alpha: boolean; maximumAlphaError: number;
    score: number; backgroundScores: number[] } | null
  error: string | null
  metric?: string
  revision?: string
  preparation?: string
  sourceSha256?: string | null
  candidateSha256?: string | null
  metricSha256?: string | null
  elapsedSeconds?: number
  gateEnabled?: boolean
  minimumScore?: number | null
  gatePassed?: boolean | null
}

export type SoundtrackQualityReport = {
  unavailableReason: string | null
  gateEnabled?: boolean
  maximumDistance?: number | null
  gatePassed?: boolean | null
  tracks: { track: { sourceAudioIndex: number; candidateAudioIndex: number; language: string | null; title: string | null }; report: AudioQualityReport }[]
}

export type AudioQualityReport = {
  measurementLocation: 'Server' | 'Worker'
  gateEnabled?: boolean
  maximumDistance?: number | null
  gatePassed?: boolean | null
  unavailableReason: string | null
  evidence: {
    metric: string
    revision: string
    preparation: string
    assessment: {
      measured: boolean
      elapsedSeconds: number
      coveredSeconds: number
      worstChannelDistance: number | null
      windows: { window: { startSeconds: number; durationSeconds: number }; distances: { frames: number; channelDistances: number[] } }[]
    }
  } | null
}

export type VerificationContext = {
  videoEncoder: string | null
  requestedVideoQuality: number | null
  effectiveVideoQuality: number | null
  videoQualityMode: string | null
  qualityRetryCount: number
  vmafSampling: string | null
  minimumVmafHarmonicMean: number
  minimumVmafFifthPercentile: number
  minimumVmafCatastrophicMin: number
}

// One finished, verified optimisation with its before and after sizes (Dashboard recent results).
export type OptimisationResult = {
  jobId: number
  mediaFileId: number
  relativePath: string | null
  libraryId: number | null
  libraryName: string | null
  sourceSizeBytes: number
  outputSizeBytes: number
  vmafHarmonicMean: number | null
  videoEncoder: string | null
  workerName: string | null
  finishedAt: string
}

export type { DailySaving } from './savings-chart'

export type MediaSideStats = {
  sizeBytes: number | null
  container: string | null
  videoCodec: string | null
  width: number | null
  height: number | null
  durationSeconds: number | null
  audioChannels: number | null
  audioCodec: string | null
  audioBitrateKbps: number | null
}

export type PreviewComparison = {
  originalUrl?: string | null
  jobId: number
  mediaFileId: number
  mediaKind: string
  status: string
  progress: number
  errorMessage: string | null
  original: MediaSideStats | null
  encoded: MediaSideStats | null
  savingPercent: number | null
  clipped: boolean
  clipStartSeconds: number | null
  clipDurationSeconds: number | null
  verificationPassed: boolean | null
  verificationReportJson: string | null
  skippedQualitySearches?: string[]
  sourceInterlaced?: boolean
}

export type CalibrationSource = {
  mediaFileId: number
  relativePath: string
  durationSeconds: number
  width: number | null
  height: number | null
  mediaKind: 'Video' | 'Audio' | 'Image'
  isHdr: boolean
}

export type CalibrationSample = {
  sampleNumber: number
  sampleCount: number
  durationSeconds: number
  url: string
  startSeconds: number
  gainDb: number
}

export type CalibrationVariant = {
  name: string
  isOriginal: boolean
  samples: CalibrationSample[]
  diagnostics: CalibrationVariantDiagnostics | null
}

export type CalibrationVariantDiagnostics = {
  profile: string | null
  codec: string | null
  container: string | null
  requestedQuality: number | null
  encoder: string | null
  qualityMode: string | null
  effectiveQuality: number | null
}

export type CalibrationClassification = 'Indistinguishable' | 'Acceptable' | 'VisiblyWorse'

export type CalibrationVariantResult = {
  name: string
  isOriginal: boolean
  profile: string | null
  codec: string | null
  container: string | null
  quality: number | null
  classification: CalibrationClassification
  encoder: string | null
  qualityMode: string | null
  effectiveQuality: number | null
  estimatedSavingPercent: number | null
  recommended: boolean
  vmaf: CalibrationVmafResult | null
}

export type CalibrationVmafSample = {
  sampleNumber: number
  measured: boolean
  mean: number | null
  harmonicMean: number | null
  fifthPercentile: number | null
  minimum: number | null
  frameCount: number | null
  modelVersion: string | null
  preprocessing: string | null
  error: string | null
}

export type CalibrationVmafResult = {
  measuredSamples: number
  totalSamples: number
  mean: number | null
  harmonicMean: number | null
  fifthPercentile: number | null
  minimum: number | null
  frameCount: number | null
  modelVersion: string | null
  preprocessing: string | null
  samples: CalibrationVmafSample[]
}

export type CalibrationResult = {
  recommendedQuality: number | null
  recommendedProfile: string | null
  encoder: string | null
  qualityMode: string | null
  effectiveQuality: number | null
  estimatedSavingPercent: number | null
  outcome: string
  applied: boolean
  variants: CalibrationVariantResult[]
  currentQuality: number
  currentProfile: string | null
}

export type CalibrationSession = {
  id: string
  libraryId: number
  mediaFileId: number
  source: string
  mediaKind: 'Video' | 'Audio' | 'Image'
  status: 'Preparing' | 'Comparing' | 'Revealed' | 'Applied' | 'Failed'
  preparationProgress: number
  preparationState: 'Waiting' | 'Working'
  error: string | null
  variants: CalibrationVariant[]
  result: CalibrationResult | null
}

export type Job = {
  id: number
  mediaFileId: number
  libraryId: number | null
  relativePath: string | null
  status: string
  priority: number
  progress: number
  errorMessage: string | null
  enqueueReason: string | null
  failureCategory: string | null
  ffmpegArguments: string | null
  /** The audio filter chain the job's command applied, or null when it applied none. */
  appliedAudioFilter: string | null
  videoEncoder: string | null
  requestedVideoQuality: number | null
  effectiveVideoQuality: number | null
  videoQualityMode: string | null
  qualityRetryCount: number
  /** The engine, model and scale that produced this candidate. */
  superResolutionRun?: string | null
  /** The original's size when the job started; null for jobs that predate the record. */
  sourceSizeBytes: number | null
  outputSizeBytes: number | null
  /** Video, Audio, Image or Unknown, so the original and the output can be compared in the right viewer. */
  mediaKind?: string | null
  verificationPassed: boolean | null
  verificationReportJson: string | null
  perceptualSearchJson?: string | null
  soundtrackSearchJson?: string | null
  verifiedAt: string | null
  enqueuedAt: string
  startedAt: string | null
  finishedAt: string | null
  executionAttempt?: number
  retryReason?: string | null
  attemptHistoryJson?: string | null
  clearable: boolean
  /** The remote worker holding, or having delivered, this job; null for local work. */
  workerName: string | null
  /** Where that worker last said it was (Claimed, FetchingSource, Encoding, Delivering); null unless leased. */
  remoteStage: string | null
  /** A queued job its library keeps off this server until a worker takes it. */
  waitingForWorker: boolean
  waitingForUpscaler?: boolean
  waitingForResources?: boolean
  /** The current worker assignment completed the media checks; the container only validates evidence. */
  sidecarVerification?: boolean
  /** The verified output is currently being safely moved into place by the container. */
  finalizing?: boolean
  /** When a person accepted this output although its picture-quality score missed the target. */
  acceptedBelowTargetAt?: string | null
  /** For a failed job whose only miss is picture quality: whether it may be accepted, and by how much it fell short. */
  belowTarget?: BelowTarget | null
  /** True on job detail when a completed save-elsewhere output still exists and can be compared against the original. */
  savedElsewhereOutput?: boolean
}

export type BelowTargetShortfall = { target: 'HarmonicMean' | 'FifthPercentile'; score: number; minimum: number }

export type BelowTarget = {
  eligible: boolean
  /** Why it cannot be accepted; 'None' when it can. */
  refusal: 'None' | 'NotVideo' | 'SuperResolution' | 'SavesToAnotherFolder' | 'NoVerifiedIdentity' | string
  shortfalls: BelowTargetShortfall[]
}

/** One row of a bulk action that could not be completed, with the reason it was refused. */
export type BatchFailure = { id: number; code: string; message: string }

/** The outcome of a bulk action: what was handled, and what was not and why. */
export type BatchResult = { requested: number; succeeded: number[]; failures: BatchFailure[] }

/** What became of one file in a probe batch. */
export type MediaProbeOutcome = 'Succeeded' | 'Failed' | 'Skipped'

/** One file of a probe batch and what became of it. */
export type MediaProbeBatchItem = { mediaFileId: number; outcome: MediaProbeOutcome; error: string | null }

/** How a batch that inspects files again stands, and how far it has got. */
export type MediaProbeBatch = {
  id: number
  total: number
  completed: number
  succeeded: number
  failed: number
  skipped: number
  state: 'Queued' | 'Running' | 'Completed' | 'Cancelled' | 'Failed'
  items: MediaProbeBatchItem[]
}

export type JobAttemptSnapshot = {
  number: number
  workerName: string | null
  videoEncoder: string | null
  hardwareDecoder: string | null
  startedAt: string | null
  endedAt: string
  verificationPassed: boolean | null
  verificationReportJson: string | null
  verifiedAt: string | null
  outputSizeBytes: number | null
  outcome: string
  reason: string
  ffmpegArguments: string | null
  processLog: string | null
}

export type EnqueueResult = {
  enqueued: number
  alreadyQueued: number
  ineligible: number
  importing: number
}

export type FailureSample = {
  jobId: number
  mediaFileId: number
  relativePath: string | null
  jobType: 'Normal' | 'Preview' | 'Calibration'
  errorMessage: string | null
  verificationChecks: FailureVerificationCheck[]
}

export type FailureVerificationCheck = {
  name: string
  outcome: 'Passed' | 'Failed'
  detail: string
}

export type FailureGroup = {
  category: string
  description: string
  count: number
  samples: FailureSample[]
}

export type BulkReplacementResult = {
  attempted: number
  replaced: number
  failures: Array<{ jobId: number; message: string }>
}

export type Replacement = {
  id: number
  jobId: number
  mediaFileId: number
  originalPath: string
  quarantinePath: string
  finalPath: string
  originalSizeBytes: number
  newSizeBytes: number
  crossFilesystem: boolean
  status: 'Replaced' | 'RolledBack' | 'Purged'
  replacedAt: string
  rolledBackAt: string | null
  purgedAt: string | null
}

export type ReplacementDetail = Replacement & {
  mediaKind: string
  verificationPassed: boolean | null
  verificationReportJson: string | null
  acceptedBelowTargetAt?: string | null
}

export type ActivityWatcherType = 'Plex' | 'Jellyfin' | 'Emby'

export type ActivityWatcher = {
  id: number
  name: string
  type: ActivityWatcherType
  baseUrl: string
  hasToken: boolean
  enabled: boolean
  refreshOnReplace: boolean
  showViewerNames: boolean
  createdAt: string
  updatedAt: string
}

export type SaveActivityWatcher = {
  name: string
  type: ActivityWatcherType
  baseUrl: string
  apiToken: string
  enabled: boolean
  refreshOnReplace: boolean
  showViewerNames: boolean
}

export type NotificationType = 'Webhook' | 'Discord' | 'Telegram' | 'Ntfy' | 'Apprise'

export type NotificationTarget = {
  id: number
  name: string
  type: NotificationType
  url: string
  hasToken: boolean
  enabled: boolean
  notifyOnReplacement: boolean
  notifyOnFailure: boolean
  createdAt: string
  updatedAt: string
}

export type SaveNotificationTarget = {
  name: string
  type: NotificationType
  url: string
  token: string
  enabled: boolean
  notifyOnReplacement: boolean
  notifyOnFailure: boolean
}

export type NotificationTestResult = {
  ok: boolean
  error: string | null
}

export type NoiseReduction = 'Off' | 'Light' | 'Strong'

export type ArrConnectionType = 'Sonarr' | 'Radarr'

/**
 * VMAF backends a sidecar can prove. Ordered: CUDA also implies CPU. Sent and received as a name,
 * never an ordinal, so the worker contract cannot shift meaning if the enum is ever renumbered.
 */
export type VmafCapability = 'None' | 'Cpu' | 'Cuda'

export type Worker = {
  id: number
  name: string
  operatingSystem: string
  architecture: string
  protocolVersion: number
  /** The sidecar's own build, as it reported it. Empty when it reports none. */
  sidecarVersion: string
  /** How busy the machine last said it was, 0-1. Null when it has not said — never assume zero. */
  cpuBusyFraction: number | null
  /**
   * Accelerator utilisation, 0-1, or null. Low does not mean unused: a dedicated media engine,
   * Apple silicon's VideoToolbox encoder among them, does not appear here at all.
   */
  gpuBusyFraction: number | null
  /** When those were reported, so a stale reading is not drawn as current. */
  loadReportedAt: string | null
  videoEncoders: string[]
  /** Audio encoders the worker proved. A job that re-encodes audio is only offered to a worker naming its encoder. */
  audioEncoders: string[]
  hardwareDecoders: string[]
  vmaf: VmafCapability
  freeScratchBytes: number
  maxConcurrency: number
  pairedAt: string
  lastSeenAt: string | null
  revokedAt: string | null
  /** Computed by the server from its own liveness rule, so the UI never invents a second one. */
  online: boolean
  /** When an operator asked the worker to finish what it holds and take no more; null while it takes work. */
  drainRequestedAt: string | null
  /** Leases the worker holds right now: what a drain is waiting on. */
  heldLeases: number
  /** The jobs behind those leases, with where the worker says it is on each. */
  activeJobs: WorkerJob[]
  /** The most recent thing the server refused or discarded from this worker; null if nothing yet. */
  lastProblem: string | null
  lastProblemAt: string | null
  /** Whether this sidecar is behind the server's release, and where to get that release. */
  update?: WorkerUpdate
}

/**
 * `releaseUrl` is set only for `updateAvailable`: the release page for the server's version, which
 * carries the matching Mac and Windows downloads. Sidecars never update themselves.
 */
export type WorkerUpdate = {
  state: 'unknown' | 'current' | 'updateAvailable' | 'newer'
  latestVersion: string | null
  releaseUrl: string | null
}

export type WorkerJob = {
  jobId: number
  relativePath: string | null
  /** "Claimed" until the worker first reports, then FetchingSource | Encoding | Measuring | Delivering. */
  stage: string
  progress: number
}

export type WorkerPairingCode = {
  code: string
  expiresUtc: string
  attemptsRemaining: number
}

export type ArrConnection = {
  id: number
  name: string
  type: ArrConnectionType
  baseUrl: string
  hasApiKey: boolean
  enabled: boolean
  rescanAfterChanges: boolean
  createdAt: string
  updatedAt: string
  webhookEnabled: boolean
  // Server-relative; the page joins it to the address the browser reached Optimisarr at.
  webhookPath: string
  remotePathPrefix: string | null
  localPathPrefix: string | null
  webhookLastReceivedAt: string | null
  webhookLastOutcome: ArrWebhookOutcome | null
  webhookLastDetail: string | null
}

export type ArrWebhookOutcome =
  | 'Test'
  | 'Queued'
  | 'NotQueued'
  | 'Settling'
  | 'WaitingForScan'
  | 'NotInLibrary'
  | 'Ignored'
  | 'Refused'
  | 'ConnectionOff'

// Returned once, when the password is made. The server keeps only its fingerprint.
export type ArrWebhookPassword = { username: string; password: string; webhookPath: string }

export type ArrTracking = {
  id: number
  name: string
  reachable: boolean
  trackedFiles: number
  foundInLibraries: number
  unclear: number
  notFound: number
}

export type SaveArrConnection = {
  name: string
  type: ArrConnectionType
  baseUrl: string
  apiKey: string
  enabled: boolean
  rescanAfterChanges: boolean
  // Both blank removes the mapping.
  remotePathPrefix: string
  localPathPrefix: string
}

export type PlexConnectStart = { id: number; code: string; authUrl: string }
export type JellyfinConnectStart = { code: string; secret: string }
export type ConnectResult = { authorized: boolean; token: string | null }
export type ConnectionTestResult = { ok: boolean; serverName: string | null; version: string | null; error: string | null }
export type PlexDiscoveredServer = { name: string; uri: string; local: boolean; accessToken: string | null }

export type MediaFile = {
  id: number
  libraryId: number
  relativePath: string
  sizeBytes: number
  status: string
  mediaKind: string
  container: string | null
  videoCodec: string | null
  width: number | null
  height: number | null
  durationSeconds: number | null
  audioCodecs: string | null
  // Per-track audio languages in stream order (e.g. "eng, jpn, und"); null when not yet captured.
  audioLanguages: string | null
  audioTrackCount: number | null
  subtitleTrackCount: number | null
  probedAt: string | null
  probeError: string | null
  // The Optimisarr version stamped into the file when Optimisarr produced it, or null for a source.
  optimisedMarker: string | null
  // ffprobe's field order ("tt", "bb", "tb", "bt" are interlaced), or null before it was recorded.
  fieldOrder: string | null
}

export type Candidate = {
  mediaFileId: number
  libraryId: number | null
  relativePath: string
  sizeBytes: number
  videoCodec: string | null
  height: number | null
  isHdr: boolean
  mediaKind: string
  codec: string | null
  profile: string
  eligible: boolean
  reason: string
}

export type CandidateSummary = {
  libraryId: number
  eligible: number
  skipped: number
}

export type InventoryFilter = 'all' | 'eligible' | 'skipped' | 'unprobed'

/** A sortable Inventory column and direction; leaving it out keeps the server's path order. */
export type InventorySort = 'name_asc' | 'name_desc' | 'size_asc' | 'size_desc' | 'verdict_asc' | 'verdict_desc'

/** What queueing one file would do, by its library's settings as they are now. */
export type MediaPlan = {
  mediaFileId: number
  libraryId: number | null
  eligible: boolean
  reason: string
  /** The failed job to try again, when an earlier failure is what holds this file back. */
  retryJobId: number | null
  kind: string
  action: 'Encode' | 'Remux' | 'TrackCleanup' | 'Audio' | 'Image'
  source: {
    relativePath: string
    sizeBytes: number
    container: string | null
    videoCodec: string | null
    width: number | null
    height: number | null
    durationSeconds: number | null
    isHdr: boolean
    isDolbyVision: boolean
    interlaced: boolean
    audioCodecs: string | null
    maxAudioChannels: number
    audioTrackCount: number | null
    subtitleTrackCount: number | null
  }
  /** Null unless the video is re-encoded. A null size or cap means it is left as it is. */
  picture: {
    codec: string
    crf: number | null
    width: number | null
    height: number | null
    /** The height limit the new size is worked out from; the exact size is null while black bars are still to be measured. */
    shrinkToHeight: number | null
    /** A rule, not a finding: it only changes a file that runs above it. */
    frameRateCap: number | null
    tonemapToSdr: boolean
    deinterlace: boolean
    cropBlackBars: boolean
    noiseReduction: NoiseReduction
    /** The job would run through AI upscaling, which copies its sound. */
    upscales: boolean
    /** Seconds, as the library sets it; null keeps the encoder default. Absent from servers before it existed. */
    keyframeIntervalSeconds?: number | null
  } | null
  /** Null unless the file is an image. */
  image: { format: string; quality: number; resizeMode: 'None' | 'MaxLongEdge' | 'Percent'; resizeValue: number; recompressesLossy: boolean } | null
  /** A null codec means every kept track is copied untouched. */
  sound: { codec: string | null; bitrateKbps: number | null; downmixToStereo: boolean; trimsSilence?: boolean; trimOnly?: boolean } | null
  /** Null when the file was probed before track languages were recorded. */
  audioTracks: MediaPlanTrack[] | null
  subtitleTracks: MediaPlanTrack[] | null
  file: { container: string; fileName: string; renamed: boolean; mayBecomeMatroska: boolean }
  /**
   * What removing tracks would save, for a job that only removes tracks; null otherwise. A null
   * size means a removed track's size is not known. `meetsMinimum` is null when the library sets no
   * minimum or the saving is not known. `needsReprobe` is true when the file was probed before track
   * sizes were recorded, so a re-probe can still find them. Absent from servers before it existed.
   */
  trackSaving?: {
    bytes: number | null
    percent: number | null
    minimumPercent: number | null
    minimumBytes: number | null
    meetsMinimum: boolean | null
    needsReprobe?: boolean
  } | null
}
export type MediaPlanTrack = { index: number; language: string | null; kept: boolean }

/** What turning dry-run off would start without anyone pressing anything further. */
export type DryRunUnlockEffects = {
  retentionDays: number
  originalsToDelete: number
  originalBytes: number
  duplicatesToDelete: number
  duplicateBytes: number
  librariesCleaningDuplicatesDaily: number
  jobsToReplace: number
  needsConfirmation: boolean
}

export type InventoryRow = {
  file: MediaFile
  eligible: boolean | null
  reason: string | null
  /** The failed job to try again, when an earlier failure is what holds this file back. */
  retryJobId?: number | null
}

export type InventoryCounts = {
  all: number
  eligible: number
  skipped: number
  unprobed: number
  /** Interlaced files in the library and search scope, whichever verdict filter is chosen. */
  interlaced: number
}

export type InventoryPage = {
  items: InventoryRow[]
  total: number
  counts: InventoryCounts
}

export type ScanSummary = {
  discovered: number
  added: number
  updated: number
  skippedUnsettled: number
  unavailableFolders?: string[]
}

export type Exclusion = {
  id: number
  path: string
  libraryId: number | null
  relativePath: string | null
  reason: string | null
  source: string
  createdAt: string
}

export type BrowseResponse = {
  path: string
  parent: string | null
  directories: { name: string; path: string }[]
}

/** One line of a job's log, or of the server's. Attempt 0 is the time before the first attempt. */
export type LogEntry = {
  time: string
  attempt: number
  source: string
  level: 'Info' | 'Warning' | 'Error'
  kind: 'Step' | 'Result' | 'Command' | 'Output'
  code: string
  text: string
  values: Record<string, string> | null
}

export type LogPage = {
  state: 'Available' | 'Empty' | 'Earlier' | 'BeforeLogs' | 'Removed' | 'Unavailable'
  entries: LogEntry[]
  /** Pass as `before` for the lines above these, and `end` as `after` for what comes next. */
  start: string | null
  end: string | null
  hasEarlier: boolean
  /** The position asked for has gone, so this page replaces what is on screen. */
  restarted: boolean
  problems: number
  attempts: number
  earlierText: string | null
}

export type LogQuery = { after?: string; before?: string; limit?: number; problems?: boolean; q?: string; hideNames?: boolean; format?: 'text' | 'json' }

/** A job's log, a worker's operational log, or the server's own. */
export type LogSource = { job: number } | { worker: number } | 'server'

export type LogSetting<T> = { value: T; source: 'Default' | 'Saved' | 'Environment'; variable: string; variableInvalid: boolean }

export type LoggingSettings = {
  level: LogSetting<'Normal' | 'Verbose'>
  folder: LogSetting<string>
  keepDays: LogSetting<number>
  maxMegabytes: LogSetting<number>
  defaultFolder: string
  storage: { folder: string; usingFallback: boolean; unavailable: boolean; usedBytes: number }
}

function logUrl(source: LogSource, query: LogQuery, entries: boolean): string {
  const parameters = new URLSearchParams()
  for (const [key, value] of Object.entries(query))
    if (value !== undefined && value !== false && value !== '') parameters.set(key, String(value))
  const base = source === 'server'
    ? '/api/logs/server'
    : 'job' in source
      ? `/api/jobs/${source.job}/log`
      : `/api/workers/${source.worker}/log`
  return `${base}${entries ? '/entries' : ''}?${parameters}`
}

function authorizedHeaders(init?: RequestInit): Headers {
  const headers = new Headers(init?.headers)
  const token = getAdminToken()
  if (token) headers.set('authorization', `Bearer ${token}`)
  if (init?.body && !headers.has('content-type')) headers.set('content-type', 'application/json')
  return headers
}

function handleAuthRequired(): never {
  clearAdminToken()
  authRequiredHandler?.()
  throw new AuthRequiredError(i18n.m.auth.token_required)
}

function tryParseJson(text: string): unknown {
  try {
    return JSON.parse(text)
  } catch {
    return null
  }
}

/** A failed API request, keeping the server's error code so callers can react to a specific cause. */
export class ApiError extends Error {
  readonly status: number
  readonly code: string | null

  constructor(message: string, status: number, code: string | null) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.code = code
  }
}

function apiErrorCode(payload: unknown): string | null {
  return payload && typeof payload === 'object' && 'code' in payload ? String(payload.code) : null
}

function apiErrorDetails(payload: object): string[] {
  return 'details' in payload && Array.isArray(payload.details)
    ? payload.details.filter(detail => typeof detail === 'string')
    : []
}

function apiErrorMessage(payload: unknown, status: number): string {
  if (!payload || typeof payload !== 'object') return t(i18n.m.common.api_request_failed, { status })
  const error = 'error' in payload ? String(payload.error) : t(i18n.m.common.api_request_failed, { status })
  if (!('code' in payload)) return error
  const args = 'args' in payload && payload.args && typeof payload.args === 'object'
    ? payload.args as Record<string, string | number>
    : {}

  switch (String(payload.code)) {
    case 'filesystem.notDirectory': return t(i18n.m.common.api_not_directory, args)
    case 'filesystem.accessDenied': return t(i18n.m.common.api_access_denied, args)
    case 'library.notFound': return t(i18n.m.common.api_library_not_found, args)
    case 'library.validation': return i18n.m.common.api_library_invalid
    case 'library.pathConflict': return t(i18n.m.common.api_library_conflict, args)
    case 'library.delete.originalsInQuarantine': return t(i18n.m.common.api_library_delete_quarantine, args)
    case 'library.delete.workInUse': return i18n.m.common.api_library_delete_work
    case 'library.pathMissing': return t(i18n.m.common.api_library_path_missing, args)
    case 'library.targetFolder.insideLibrary': return t(i18n.m.filesChoice.folder_inside_library, args)
    case 'library.targetFolder.workFolder': return i18n.m.filesChoice.folder_work
    case 'library.targetFolder.quarantine': return i18n.m.filesChoice.folder_quarantine
    case 'library.targetFolder.missing': return i18n.m.filesChoice.folder_missing
    case 'library.targetFolder.unwritable': return i18n.m.filesChoice.folder_unwritable
    case 'media.notFound': return t(i18n.m.common.api_media_not_found, args)
    case 'media.previewUnavailable': return t(i18n.m.common.api_preview_unavailable, args)
    case 'media.status.invalid': return t(i18n.m.common.api_media_status_invalid, args)
    case 'inventory.filter.invalid': return t(i18n.m.common.api_inventory_filter_invalid, args)
    case 'job.notFound': return t(i18n.m.common.api_job_not_found, args)
    case 'job.cancel.invalidState': return t(i18n.m.common.api_job_cancel_state, args)
    case 'job.remove.active': return i18n.m.common.api_job_remove_active
    case 'job.retry.invalidState': return t(i18n.m.common.api_job_retry_state, args)
    case 'job.retry.alreadyActive': return i18n.m.common.api_job_retry_active
    case 'job.workCleanupFailed': return i18n.m.common.api_job_work_cleanup_failed
    case 'job.status.invalid': return t(i18n.m.common.api_job_status_invalid, args)
    case 'job.failureCategory.invalid': return t(i18n.m.common.api_failure_category_invalid, args)
    case 'replacement.notFound': return t(i18n.m.common.api_replacement_not_found, args)
    case 'replacement.action.notFound': return i18n.m.common.api_replacement_action_not_found
    case 'replacement.action.invalid': return i18n.m.common.api_replacement_action_invalid
    case 'replacement.action.failed': return i18n.m.common.api_replacement_action_failed
    case 'exclusion.notFound': return t(i18n.m.common.api_exclusion_not_found, args)
    case 'watcher.notFound': return t(i18n.m.common.api_watcher_not_found, args)
    case 'watcher.validation': return i18n.m.common.api_watcher_invalid
    case 'watcher.type.invalid': return i18n.m.common.api_watcher_type_invalid
    case 'notification.notFound': return t(i18n.m.common.api_notification_not_found, args)
    case 'notification.validation': return error
    case 'arr.notFound': return t(i18n.m.common.api_arr_not_found, args)
    case 'arr.validation': return i18n.m.common.api_arr_invalid
    case 'arr.pathMapping.invalid': return i18n.m.common.api_arr_path_mapping_invalid
    case 'plex.signIn.start': return i18n.m.common.api_plex_start_failed
    case 'plex.signIn.check': return i18n.m.common.api_plex_check_failed
    case 'plex.signIn.required': return i18n.m.common.api_plex_required
    case 'plex.servers.list': return i18n.m.common.api_plex_servers_failed
    case 'jellyfin.baseUrl.required': return i18n.m.common.api_jellyfin_url_required
    case 'jellyfin.quickConnect.start': return i18n.m.common.api_quick_connect_start_failed
    case 'jellyfin.quickConnect.sessionMissing': return i18n.m.common.api_quick_connect_session_missing
    case 'jellyfin.quickConnect.check': return i18n.m.common.api_quick_connect_check_failed
    case 'settings.maxConcurrentJobs.minimum': return i18n.m.settings.validation_max_jobs
    case 'settings.minFreeDiskBytes.nonNegative': return i18n.m.settings.validation_free_disk
    case 'settings.cpuThreadLimit.nonNegative': return i18n.m.settings.validation_cpu_threads
    case 'settings.libraryScanIntervalHours.minimum': return i18n.m.settings.validation_scan_interval
    case 'settings.verificationDurationTolerance.nonNegative': return i18n.m.settings.validation_duration
    case 'settings.vmaf.range': return i18n.m.settings.validation_vmaf
    case 'settings.vmafFrameSubsample.range': return i18n.m.settings.validation_vmaf_subsample
    case 'settings.loudnessDrift.nonNegative': return i18n.m.settings.validation_loudness
    case 'settings.truePeak.finite': return i18n.m.settings.validation_true_peak
    case 'settings.imageSsim.range': return i18n.m.settings.validation_ssim
    case 'settings.quarantineRetention.nonNegative': return i18n.m.settings.validation_cleanup
    case 'settings.cleanupPreviewChanged': return i18n.m.settings.cleanup_preview_changed
    case 'job.noLog': return i18n.m.log.removed
    case 'settings.logging.setByEnvironment': return t(i18n.m.settings.set_by_variable, args)
    case 'settings.logging.keepDaysInvalid': return t(i18n.m.settings.logging_keep_invalid, args)
    case 'settings.logging.maxMegabytesInvalid': return t(i18n.m.settings.logging_max_invalid, args)
    case 'settings.logging.folderNotAbsolute': return i18n.m.settings.logging_folder_absolute
    case 'settings.logging.folderInLibrary': return i18n.m.settings.logging_folder_library
    case 'settings.logging.folderInWork': return i18n.m.settings.logging_folder_work
    case 'settings.logging.folderNotWritable': return i18n.m.settings.logging_folder_unwritable
    case 'queue.resumeFailed': return i18n.m.queue.error_pause
    case 'settings.encoderMode.invalid': return i18n.m.settings.validation_encoder
    // Which entry is wrong is only in the details, and the file cannot be put right without it.
    case 'settings.import.invalid': return [i18n.m.settings.validation_import, ...apiErrorDetails(payload)].join('\n')
    case 'setup.step.invalid': return i18n.m.setup.error_save
    case 'setup.completion.invalid': return i18n.m.setup.error_save
    case 'setup.tools.required': return t(i18n.m.wizard.tools_refused, args)
    case 'setup.library.required': return i18n.m.setup.library_required_error
    case 'setup.library.unavailable': return i18n.m.setup.required_tools_error
    default: return error
  }
}

async function request<T>(url: string, init?: RequestInit): Promise<T> {
  const response = await fetch(url, {
    ...init,
    headers: authorizedHeaders(init),
  })

  const text = await response.text()
  const payload = text ? tryParseJson(text) : null

  if (response.status === 401) handleAuthRequired()

  if (!response.ok) {
    throw new ApiError(apiErrorMessage(payload, response.status), response.status, apiErrorCode(payload))
  }

  return payload as T
}

export interface ExactDuplicateCopy {
  id: number; relativePath: string; hardLinkCount: number | null; checkedAt: string; reused?: boolean
  libraryId?: number; libraryName?: string; libraryType?: string
  aliases?: { id: number; libraryId: number; libraryName: string; relativePath: string }[]
}
export interface ExactDuplicateGroup {
  sha256: string; sizeBytes: number; extraCopyBytes: number | null; totalCopies?: number
  copies: ExactDuplicateCopy[]; reviewKey?: string | null; canDecide?: boolean
  decision?: { choice: 'Keep' | 'Ignore'; keepIds: number[]; savedAt: string } | null
}
export interface ExactDuplicateStatus {
  libraryId: number
  status: 'NotStarted' | 'Queued' | 'Running' | 'Completed' | 'Cancelled' | 'Failed' | 'Interrupted'
  startedAt: string | null
  finishedAt: string | null
  progress: { checked: number; skipped: number; total: number; bytesRead: number; reused?: number; totalBytes?: number; processedBytes?: number }
  error: string | null
  isStale?: boolean
  libraries?: { id: number; name: string; root: string; mediaType: string }[]
  result: null | { reused?: number; totalGroups?: number; page?: number; hasMore?: boolean; checked: number; skipped: number; total: number; bytesRead: number; truncated: boolean;
    groups: ExactDuplicateGroup[] }
}

export const api = {
  exactDuplicates: (id: number, page = 0) => request<ExactDuplicateStatus>(`/api/libraries/${id}/duplicates${page ? `?page=${page}` : ''}`),
  scanExactDuplicates: (id: number, forceRefresh = false, libraryIds: number[] = []) => {
    const query = new URLSearchParams()
    if (forceRefresh) query.set('forceRefresh', 'true')
    if (libraryIds.length > 1) for (const value of libraryIds) query.append('libraryIds', String(value))
    return request<ExactDuplicateStatus>(`/api/libraries/${id}/duplicates${query.size ? '?' + query : ''}`, { method: 'POST' })
  },
  saveExactDuplicateReview: (id: number, reviewKey: string, choice: 'Keep' | 'Ignore' | 'Review', keepIds: number[] = []) =>
    request<void>(`/api/libraries/${id}/duplicates/review`, { method: 'PUT', body: JSON.stringify({ reviewKey, choice, keepIds }) }),
  cancelExactDuplicates: (id: number) => request<void>(`/api/libraries/${id}/duplicates`, { method: 'DELETE' }),
  health: () => request<Health>('/api/health'),
  authStatus: () => request<AuthStatus>('/api/auth/status'),
  setup: () => request<SetupState>('/api/setup'),
  setupReadiness: () => request<SetupReadiness>('/api/setup/readiness'),
  advanceSetup: (completedStep: number) =>
    request<SetupState>('/api/setup/progress', { method: 'PUT', body: JSON.stringify({ completedStep }) }),
  completeSetup: () => request<SetupState>('/api/setup/complete', { method: 'POST' }),
  applySetup: (body: {
    settings: Settings
    useRecommendedEncoder: boolean
    applyRecommendedVmaf: boolean
    applyRecommendedSchedule: boolean
  }) => request<SetupApplyReceipt>('/api/setup/apply', { method: 'POST', body: JSON.stringify(body) }),
  restartSetup: () => request<SetupState>('/api/setup/restart', { method: 'POST' }),
  tools: () => request<{ tools: ToolCheck[] }>('/api/system/tools').then((r) => r.tools),
  hardware: (refresh = false) =>
    request<{ hardware: HardwareCapability }>(`/api/system/hardware${refresh ? '?refresh=true' : ''}`).then(
      (r) => r.hardware
    ),

  libraryOptions: () => request<LibraryOptions>('/api/library-options'),
  libraries: () => request<Library[]>('/api/libraries'),
  libraryAccess: (id: number) => request<LibraryAccess>(`/api/libraries/${id}/access`),
  checkTargetFolder: (body: { path: string; libraryId?: number | null; libraryName?: string; libraryPath?: string }) =>
    request<TargetFolderCheck>('/api/libraries/target-folder-check', { method: 'POST', body: JSON.stringify(body) }),
  createLibrary: (body: SaveLibrary) =>
    request<Library>('/api/libraries', { method: 'POST', body: JSON.stringify(body) }),
  updateLibrary: (id: number, body: SaveLibrary) =>
    request<Library>(`/api/libraries/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  deleteLibrary: (id: number) =>
    request<void>(`/api/libraries/${id}`, { method: 'DELETE' }),
  scanLibrary: (id: number) =>
    request<ScanSummary>(`/api/libraries/${id}/scan`, { method: 'POST' }),
  scanAll: () => request<ScanSummary>('/api/libraries/scan', { method: 'POST' }),

  browse: (path?: string) =>
    request<BrowseResponse>(`/api/fs/browse${path ? `?path=${encodeURIComponent(path)}` : ''}`),

  media: (libraryId?: number) =>
    request<MediaFile[]>(`/api/media${libraryId ? `?libraryId=${libraryId}` : ''}`),
  probe: (id: number) => request<MediaFile>(`/api/media/${id}/probe`, { method: 'POST' }),

  // Settings preview: a throwaway transcode for original-vs-encoded comparison.
  createPreview: (mediaFileId: number) =>
    request<{ jobId: number }>(`/api/media/${mediaFileId}/preview`, { method: 'POST' }),
  getPreview: (jobId: number) => request<PreviewComparison>(`/api/preview/${jobId}`),
  deletePreview: (jobId: number) => request<void>(`/api/preview/${jobId}`, { method: 'DELETE' }),
  mediaContentUrl: (mediaFileId: number) => `/api/media/${mediaFileId}/content`,
  previewContentUrl: (jobId: number) => `/api/preview/${jobId}/content`,
  /** A verified output that is waiting to replace its original. */
  jobOutputContentUrl: (jobId: number) => `/api/jobs/${jobId}/output/content`,

  calibrationSources: (libraryId: number) =>
    request<CalibrationSource[]>(`/api/libraries/${libraryId}/calibration/sources`),
  startCalibration: (libraryId: number, mediaFileId: number, hdrPlaybackConfirmed = false, diagnosticsEnabled = true, ignoreActiveStreams = false, compareVideoPresets = false) =>
    request<CalibrationSession>(`/api/libraries/${libraryId}/calibration`, {
      method: 'POST', body: JSON.stringify({ mediaFileId, hdrPlaybackConfirmed, diagnosticsEnabled, ignoreActiveStreams, compareVideoPresets }),
    }),
  calibrations: () => request<CalibrationSession[]>('/api/calibration'),
  calibration: (id: string) => request<CalibrationSession>(`/api/calibration/${id}`),
  classifyCalibration: (id: string, classifications: Record<string, CalibrationClassification>) =>
    request<CalibrationSession>(`/api/calibration/${id}/classifications`, {
      method: 'POST', body: JSON.stringify({ classifications }),
    }),
  applyCalibration: (id: string) =>
    request<CalibrationSession>(`/api/calibration/${id}/apply`, { method: 'POST' }),
  deleteCalibration: (id: string) =>
    request<void>(`/api/calibration/${id}`, { method: 'DELETE' }),

  candidates: (libraryId?: number) =>
    request<Candidate[]>(`/api/candidates${libraryId ? `?libraryId=${libraryId}` : ''}`),
  candidateSummary: () => request<CandidateSummary[]>('/api/candidates/summary'),

  /** One file paired with its verdict, for the file's own page. */
  inventoryFile: (id: number) => request<InventoryRow>(`/api/inventory/${id}`),

  // The paginated Inventory view: a page of files with their verdicts, plus per-filter counts.
  inventory: (params: { libraryId?: number; show?: InventoryFilter; search?: string; interlaced?: boolean; sort?: InventorySort; page?: number; pageSize?: number }) => {
    const q = new URLSearchParams()
    if (params.libraryId !== undefined) q.set('libraryId', String(params.libraryId))
    if (params.show && params.show !== 'all') q.set('show', params.show)
    if (params.search) q.set('search', params.search)
    if (params.interlaced) q.set('interlaced', 'true')
    if (params.sort) q.set('sort', params.sort)
    if (params.page !== undefined) q.set('page', String(params.page))
    if (params.pageSize !== undefined) q.set('pageSize', String(params.pageSize))
    const query = q.toString()
    return request<InventoryPage>(`/api/inventory${query ? `?${query}` : ''}`)
  },

  // Exclusions: files the operator never wants optimised again (durable, path-keyed).
  exclusions: (libraryId?: number) =>
    request<Exclusion[]>(`/api/exclusions${libraryId != null ? `?libraryId=${libraryId}` : ''}`),
  excludeFile: (mediaFileId: number, reason?: string) =>
    request<Exclusion>('/api/exclusions', { method: 'POST', body: JSON.stringify({ mediaFileId, reason }) }),
  removeExclusion: (id: number) => request<void>(`/api/exclusions/${id}`, { method: 'DELETE' }),

  settings: () => request<Settings>('/api/settings'),
  superResolutionStatus: (engine: SuperResolutionEngine) => request<SuperResolutionStatus>(`/api/system/super-resolution/${engine}`),
  probeSuperResolution: (engine: SuperResolutionEngine) => request<SuperResolutionProbe>(`/api/system/super-resolution/${engine}/probe`, { method: 'POST' }),
  dryRunUnlockEffects: () => request<DryRunUnlockEffects>('/api/settings/dry-run-unlock'),
  saveSettings: (body: Settings) =>
    request<Settings>('/api/settings', { method: 'PUT', body: JSON.stringify(body) }),
  timedCleanupPreview: () => request<TimedCleanupPreview>('/api/settings/cleanup'),
  runTimedCleanup: (confirmedPreview: TimedCleanupPreview) =>
    request<TimedCleanupRunResult>('/api/settings/cleanup', {
      method: 'POST', body: JSON.stringify(confirmedPreview),
    }),
  queueStatus: () => request<QueueStatus>('/api/queue/status'),
  pauseQueue: () => request<QueueStatus>('/api/queue/pause', { method: 'POST' }),
  resumeQueue: () => request<QueueStatus>('/api/queue/resume', { method: 'POST' }),
  exportSettings: () => request<ConfigSnapshot>('/api/settings/export'),
  importSettings: (snapshot: ConfigSnapshot) =>
    request<ConfigImportResult>('/api/settings/import', { method: 'POST', body: JSON.stringify(snapshot) }),

  activityWatchers: () => request<ActivityWatcher[]>('/api/activity-watchers'),
  createActivityWatcher: (body: SaveActivityWatcher) =>
    request<ActivityWatcher>('/api/activity-watchers', { method: 'POST', body: JSON.stringify(body) }),
  updateActivityWatcher: (id: number, body: SaveActivityWatcher) =>
    request<ActivityWatcher>(`/api/activity-watchers/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  deleteActivityWatcher: (id: number) =>
    request<void>(`/api/activity-watchers/${id}`, { method: 'DELETE' }),

  notificationTargets: () => request<NotificationTarget[]>('/api/notification-targets'),
  createNotificationTarget: (body: SaveNotificationTarget) =>
    request<NotificationTarget>('/api/notification-targets', { method: 'POST', body: JSON.stringify(body) }),
  updateNotificationTarget: (id: number, body: SaveNotificationTarget) =>
    request<NotificationTarget>(`/api/notification-targets/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  deleteNotificationTarget: (id: number) =>
    request<void>(`/api/notification-targets/${id}`, { method: 'DELETE' }),
  testNotificationTarget: (id: number) =>
    request<NotificationTestResult>(`/api/notification-targets/${id}/test`, { method: 'POST' }),

  workers: () => request<Worker[]>('/api/workers'),
  revokeWorker: (id: number) => request<void>(`/api/workers/${id}`, { method: 'DELETE' }),
  /** Removes the record entirely. Revoking keeps it for the audit trail; this is for an orphan. */
  forgetWorker: (id: number) => request<void>(`/api/workers/${id}/forget`, { method: 'POST' }),
  drainWorker: (id: number) => request<Worker>(`/api/workers/${id}/drain`, { method: 'POST' }),
  resumeWorker: (id: number) => request<Worker>(`/api/workers/${id}/drain`, { method: 'DELETE' }),
  issueWorkerPairingCode: () =>
    request<WorkerPairingCode>('/api/workers/pairing-code', { method: 'POST' }),
  /** Null when no code is currently on screen — the ordinary resting state, not an error. */
  activeWorkerPairingCode: () => request<WorkerPairingCode | null>('/api/workers/pairing-code'),
  cancelWorkerPairingCode: () =>
    request<void>('/api/workers/pairing-code', { method: 'DELETE' }),

  arrConnections: () => request<ArrConnection[]>('/api/arr-connections'),
  arrTracking: () => request<ArrTracking[]>('/api/arr-connections/tracking'),
  createArrConnection: (body: SaveArrConnection) =>
    request<ArrConnection>('/api/arr-connections', { method: 'POST', body: JSON.stringify(body) }),
  updateArrConnection: (id: number, body: SaveArrConnection) =>
    request<ArrConnection>(`/api/arr-connections/${id}`, { method: 'PUT', body: JSON.stringify(body) }),
  deleteArrConnection: (id: number) =>
    request<void>(`/api/arr-connections/${id}`, { method: 'DELETE' }),
  createArrWebhookPassword: (id: number) =>
    request<ArrWebhookPassword>(`/api/arr-connections/${id}/webhook-password`, { method: 'POST' }),
  deleteArrWebhookPassword: (id: number) =>
    request<ArrConnection>(`/api/arr-connections/${id}/webhook-password`, { method: 'DELETE' }),

  plexConnectStart: () => request<PlexConnectStart>('/api/connect/plex/start', { method: 'POST' }),
  plexConnectPoll: (id: number) => request<ConnectResult>(`/api/connect/plex/poll?id=${id}`),
  jellyfinConnectStart: (baseUrl: string) =>
    request<JellyfinConnectStart>('/api/connect/jellyfin/start', { method: 'POST', body: JSON.stringify({ baseUrl }) }),
  jellyfinConnectPoll: (baseUrl: string, secret: string) =>
    request<ConnectResult>('/api/connect/jellyfin/poll', { method: 'POST', body: JSON.stringify({ baseUrl, secret }) }),
  plexServers: (token: string) =>
    request<PlexDiscoveredServer[]>('/api/connect/plex/servers', { method: 'POST', body: JSON.stringify({ token }) }),
  testConnection: (body: { type: ActivityWatcherType; baseUrl: string; token?: string; id?: number }) =>
    request<ConnectionTestResult>('/api/connect/test', { method: 'POST', body: JSON.stringify(body) }),

  /** Waiting, finished and cancelled rows come without their report, arguments and attempt history. */
  jobs: () => request<Job[]>('/api/jobs'),
  /** One job with every field, for its details. */
  job: (id: number) => request<Job>(`/api/jobs/${id}`),
  /** Only jobs with work outstanding. The unfiltered call returns the entire job history. */
  liveJobs: () => request<Job[]>('/api/jobs?live=true'),
  jobFailures: () => request<FailureGroup[]>('/api/jobs/failures'),
  logEntries: (source: LogSource, query: LogQuery = {}) => request<LogPage>(logUrl(source, query, true)),
  /** Every matching line as a file or plain text, not only those loaded on screen. */
  logFile: async (source: LogSource, query: LogQuery): Promise<Blob> => {
    const response = await fetch(logUrl(source, query, false), { headers: authorizedHeaders() })
    if (response.status === 401) handleAuthRequired()
    if (!response.ok) throw new Error(apiErrorMessage(tryParseJson(await response.text()), response.status))
    return response.blob()
  },
  loggingSettings: () => request<LoggingSettings>('/api/settings/logging'),
  saveLoggingSettings: (body: { level?: string; folder?: string; keepDays?: number; maxMegabytes?: number }) =>
    request<LoggingSettings>('/api/settings/logging', { method: 'PUT', body: JSON.stringify(body) }),
  appearance: () => request<{ brandStyle: string; colourScheme?: string | null }>('/api/settings/appearance'),
  saveAppearance: (colourScheme: string) =>
    request<{ brandStyle: string; colourScheme?: string | null }>('/api/settings/appearance', {
      method: 'PUT',
      body: JSON.stringify({ brandStyle: 'pulse', colourScheme }),
    }),
  cancelJob: (id: number) => request<{ id: number; status: string }>(`/api/jobs/${id}/cancel`, { method: 'POST' }),
  approveSizePreflight: (id: number) => request<{ id: number; status: string }>(`/api/jobs/${id}/approve-size-preflight`, { method: 'POST' }),
  removeJob: (id: number) => request<void>(`/api/jobs/${id}`, { method: 'DELETE' }),
  retryJob: (id: number, higherQuality = false) =>
    request<{ id: number; status: string }>(`/api/jobs/${id}/retry?higherQuality=${higherQuality}`, { method: 'POST' }),
  clearJobs: (scope?: 'errored' | 'finished' | 'all') =>
    request<{ cleared: number }>(`/api/jobs/clear${scope ? `?scope=${scope}` : ''}`, { method: 'POST' }),
  clearPendingJobs: () => request<{ cleared: number }>('/api/jobs/clear-pending', { method: 'POST' }),
  /** Removes several jobs at once, reporting what happened to each one. */
  batchRemoveJobs: (ids: number[], cancelActive = false) =>
    request<BatchResult>('/api/jobs/batch/remove', {
      method: 'POST', body: JSON.stringify({ ids, cancelActive }),
    }),
  /** Re-queues several failed or cancelled jobs at once. */
  batchRetryJobs: (ids: number[], higherQuality = false) =>
    request<BatchResult>('/api/jobs/batch/retry', {
      method: 'POST', body: JSON.stringify({ ids, higherQuality }),
    }),
  /** Excludes several files from optimisation at once. */
  batchExcludeFiles: (mediaFileIds: number[], reason?: string) =>
    request<BatchResult>('/api/media/batch/exclude', {
      method: 'POST', body: JSON.stringify({ mediaFileIds, reason }),
    }),
  /** Lifts several exclusions at once, so the files are offered for optimisation again. */
  batchRemoveExclusions: (ids: number[]) =>
    request<BatchResult>('/api/exclusions/batch/remove', {
      method: 'POST', body: JSON.stringify({ ids }),
    }),
  /** Starts a batch that inspects several files again; the batch is watched through probeBatch. */
  batchProbeFiles: (ids: number[]) =>
    request<MediaProbeBatch>('/api/media/batch/probe', {
      method: 'POST', body: JSON.stringify({ ids }),
    }),
  /** How a probe batch stands, and what became of every file in it. */
  probeBatch: (id: number) => request<MediaProbeBatch>(`/api/media/batch/probe/${id}`),
  /** Stops a running probe batch; the file it is on finishes. */
  cancelProbeBatch: (id: number) => request<void>(`/api/media/batch/probe/${id}`, { method: 'DELETE' }),
  mediaPlan: (id: number) => request<MediaPlan>(`/api/media/${id}/plan`),
  enqueueFile: (id: number) =>
    request<{ jobId: number; alreadyQueued: boolean }>(`/api/media/${id}/enqueue`, { method: 'POST' }),
  enqueueLibrary: (id: number) =>
    request<EnqueueResult>(`/api/libraries/${id}/enqueue`, { method: 'POST' }),
  replaceReadyJobs: () =>
    request<BulkReplacementResult>('/api/jobs/replace-ready', { method: 'POST' }),
  replaceFromJob: (id: number) =>
    request<Replacement>(`/api/jobs/${id}/replace`, { method: 'POST' }),
  acceptJobBelowTarget: (id: number, executionAttempt: number) =>
    request<Replacement>(`/api/jobs/${id}/accept-below-target`, { method: 'POST', body: JSON.stringify({ executionAttempt }) }),

  replacements: () => request<Replacement[]>('/api/replacements'),
  replacement: (id: number) => request<ReplacementDetail>(`/api/replacements/${id}`),
  // A landscape backdrop for the job's title; 404 when no media server knows it.
  jobArtworkUrl: (jobId: number) => `/api/jobs/${jobId}/artwork`,
  replacementOriginalContentUrl: (id: number) => `/api/replacements/${id}/original/content`,
  replacementReplacementContentUrl: (id: number) => `/api/replacements/${id}/replacement/content`,
  rollbackReplacement: (id: number) =>
    request<Replacement>(`/api/replacements/${id}/rollback`, { method: 'POST' }),
  approveReplacement: (id: number) =>
    request<Replacement>(`/api/replacements/${id}/approve`, { method: 'POST' }),
  clearReplacements: () => request<{ cleared: number }>('/api/replacements/clear', { method: 'POST' }),
  quarantinedDuplicates: () => request<QuarantinedDuplicates[]>('/api/quarantine/duplicates'),
  restoreQuarantinedDuplicates: (id: string) => request<void>(`/api/quarantine/duplicates/${id}/restore`, { method: 'POST' }),
  deleteQuarantinedDuplicates: (id: string) => request<void>(`/api/quarantine/duplicates/${id}`, { method: 'DELETE' }),
  duplicateCleanupPreview: (id: number) => request<DuplicateCleanupPreview>(`/api/libraries/${id}/duplicates/cleanup/preview`),
  duplicateCleanup: (id: number) => request<DuplicateCleanupStatus>(`/api/libraries/${id}/duplicates/cleanup`),
  autoDuplicateCleanup: (id: number) => request<AutoDuplicateCleanup>(`/api/libraries/${id}/duplicates/schedule`),
  setAutoDuplicateCleanup: (id: number, enabled: boolean) =>
    request<AutoDuplicateCleanup>(`/api/libraries/${id}/duplicates/schedule`, { method: 'PUT', body: JSON.stringify({ enabled }) }),
  startDuplicateCleanup: (id: number) => request<DuplicateCleanupStatus>(`/api/libraries/${id}/duplicates/cleanup`, { method: 'POST' }),
  cancelDuplicateCleanup: (id: number) => request<void>(`/api/libraries/${id}/duplicates/cleanup`, { method: 'DELETE' }),
  stats: () => request<Stats>('/api/stats'),
  results: (take = 12) => request<OptimisationResult[]>(`/api/results?take=${take}`),
  // The browser's own offset, so a file finished after local midnight counts on the right day.
  dailySavings: (days = 30) =>
    request<DailySaving[]>(`/api/results/daily?days=${days}&utcOffsetMinutes=${-new Date().getTimezoneOffset()}`),
  // Reset the persistent lifetime "total space saved" tally; returns the freshly zeroed figures.
  clearStats: () => request<Stats>('/api/stats/clear', { method: 'POST' }),
}
