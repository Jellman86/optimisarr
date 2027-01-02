// Fabricated documentation fixtures. No production endpoints, credentials, media or artwork.
export const duplicateArchive = { id: 5, name: 'Film archive', path: '/data/archive', mediaType: 'Film' }
export const duplicateReport = {
  libraryId: 1, status: 'Completed', startedAt: '2026-09-17T11:30:00Z', finishedAt: '2026-09-17T11:47:00Z',
  libraries: [{ id: 1, name: 'Documentary films', root: '/data/films', mediaType: 'Film' }, { ...duplicateArchive, root: duplicateArchive.path }],
  progress: { checked: 12, skipped: 1, total: 13, bytesRead: 4_200_000_000, reused: 6 }, error: null,
  result: { checked: 12, skipped: 1, total: 13, bytesRead: 4_200_000_000, reused: 6, truncated: false, totalGroups: 2, page: 0, hasMore: false, groups: [
    { sha256: 'a'.repeat(64), reviewKey: 'c'.repeat(64), canDecide: true, decision: null, totalCopies: 2,
      sizeBytes: 2_100_000_000, extraCopyBytes: 2_100_000_000, copies: [
      { id: 1, libraryId: 1, libraryName: 'Documentary films', libraryType: 'Film', relativePath: 'Lumen Coast/Lumen Coast.mkv', hardLinkCount: 1, checkedAt: '2026-09-17T11:42:00Z', reused: false },
      { id: 3, libraryId: 5, libraryName: 'Film archive', libraryType: 'Film', relativePath: 'Archive/Lumen Coast copy.mkv', hardLinkCount: 1, checkedAt: '2026-09-17T11:42:00Z', reused: false }] },
    { sha256: 'b'.repeat(64), reviewKey: 'd'.repeat(64), canDecide: true, decision: null, totalCopies: 2,
      sizeBytes: 780_000_000, extraCopyBytes: null, copies: [
      { id: 2, libraryId: 1, libraryName: 'Documentary films', libraryType: 'Film', relativePath: 'Night Survey/Night Survey.mkv', hardLinkCount: 2, checkedAt: '2026-09-16T10:00:00Z', reused: true,
        aliases: [{ id: 9, libraryId: 5, libraryName: 'Film archive', relativePath: 'Linked/Night Survey.mkv' }] },
      { id: 4, libraryId: 5, libraryName: 'Film archive', libraryType: 'Film', relativePath: 'Shared/Night Survey.mkv', hardLinkCount: 1, checkedAt: '2026-09-16T10:00:00Z', reused: true }] }
  ] }
}
import { readFileSync } from 'node:fs'
export const applicationVersion = readFileSync(new URL('../../Directory.Build.props', import.meta.url), 'utf8').match(/<Version>([^<]+)<\/Version>/)?.[1]
if (!applicationVersion) throw new Error('Application version is missing from Directory.Build.props')
export const library = {
  id: 1, name: 'Documentary films', path: '/data/films', mediaType: 'Film', ruleProfile: 'ConservativeHevc',
  enabled: true, priority: 0, minFileSizeBytes: null, maxHeight: null,
  reencodeSameCodecAboveBytes: null, skipEfficientSources: true, targetVideoCodec: null,
  targetContainer: null, hdrHandling: null, optimiseDolbyVision: false, excludePaths: null,
  qualityCrf: null, encoderPreset: null, audioTargetCodec: null, audioBitrateKbps: null,
  videoAudioCodec: null, videoAudioBitrateKbps: null, downmixToStereo: false,
  keepAudioLanguages: null, keepSubtitleLanguages: null, reencodeLossyAudio: false,
  targetImageFormat: null, imageQuality: null, reencodeLossyImages: false,
  imageDownscaleMode: 'None', imageDownscaleValue: 0, moveOnComplete: false,
  targetFolder: null, moveOverwrite: false, minVmafHarmonicMean: null, minVmafMin: null,
  vmafQualityGateEnabled: false, minVmafCatastrophicMin: null, clipVmafEnabled: null,
  vmafFrameSubsample: null, durationTolerancePercent: 1, requireAudioRetained: true,
  requireSubtitlesRetained: false, requireSizeReduction: true,
  audioLoudnessGateEnabled: false, maxLoudnessDriftLufs: 1,
  audioClippingGateEnabled: false, maxTruePeakDbtp: 0,
  imageQualityGateEnabled: true, minimumImageSsim: 0.95, imageMetadataGateEnabled: true,
  autoEnqueueEnabled: false, autoEnqueueWindowStart: '00:00',
  autoEnqueueWindowEnd: '00:00', autoReplace: false, videoQualityStrategy: 'Fixed',
  lastAutoEnqueueAt: null, fileCount: 48,
}

export const settings = {
  maxConcurrentJobs: 1,
  minFreeDiskBytes: 10_737_418_240,
  cpuThreadLimit: 0,
  libraryScanIntervalHours: 1,
  encoderMode: 'Auto',
  hardwareDecode: true,
  hdrToneMapMode: 'Software',
  replacementAllowCrossFilesystem: false,
  dryRunMode: true,
  replacementQuarantineRetentionDays: 14,
  remoteWorkersEnabled: true,
  remoteWorkersAvailable: true,
  workerVerificationRequired: true,
  workloadConcurrencyMode: 'Automatic',
  nonVideoSlots: 0,
  evidenceValidationSlots: 1,
  automaticNonVideoSlots: 1,
  automaticEvidenceValidationSlots: 2,
}

export const tools = [
  {
    name: 'FFmpeg',
    command: '/usr/lib/jellyfin-ffmpeg/ffmpeg',
    available: true,
    required: true,
    version: 'ffmpeg version 7.1.4-Jellyfin Copyright (c) 2000-2026 the FFmpeg developers',
    error: null,
  },
  {
    name: 'FFmpeg (VMAF)',
    command: '/usr/local/lib/optimisarr/ffmpeg-vmaf',
    available: true,
    required: false,
    version: 'libvmaf filter available',
    error: null,
  },
  {
    name: 'ffprobe',
    command: '/usr/lib/jellyfin-ffmpeg/ffprobe',
    available: true,
    required: true,
    version: 'ffprobe version 7.1.4-Jellyfin Copyright (c) 2007-2026 the FFmpeg developers',
    error: null,
  },
]

export const hardware = {
  hardwareAccelerators: ['cuda', 'vaapi', 'qsv', 'drm', 'opencl', 'vulkan'],
  encoders: [
    { name: 'libx264', codec: 'h264', mode: 'CPU', available: true },
    { name: 'libx265', codec: 'hevc', mode: 'CPU', available: true },
    { name: 'libsvtav1', codec: 'av1', mode: 'CPU', available: true },
    { name: 'h264_qsv', codec: 'h264', mode: 'Intel QSV', available: true },
    { name: 'hevc_qsv', codec: 'hevc', mode: 'Intel QSV', available: true },
    { name: 'av1_qsv', codec: 'av1', mode: 'Intel QSV', available: false },
  ],
  nvidiaRuntimeAvailable: false,
  driDeviceAvailable: true,
  error: null,
}

export const when = '2026-09-17T12:00:00Z'
export const titles = ['Lumen Coast', 'The Glass Observatory', 'Amber Transit', 'Signal Garden', 'The Quiet Meridian', 'Paper Satellites', 'Silver Canopy', 'Tidal Atlas']
export const libraries = [library,
  { ...library, id: 2, name: 'Nature series', path: '/data/series', mediaType: 'Tv', fileCount: 126, autoEnqueueEnabled: true, autoEnqueueWindowStart: '01:00', autoEnqueueWindowEnd: '06:00' },
  { ...library, id: 3, name: 'Field recordings', path: '/data/audio', mediaType: 'Music', fileCount: 64, audioTargetCodec: 'opus', audioBitrateKbps: 128, audioQualityGateEnabled: true, maximumAudioQualityDistance: 0.002 },
  { ...library, id: 4, name: 'Landscape studies', path: '/data/photos', mediaType: 'Photo', fileCount: 240, targetImageFormat: 'webp', imageQuality: 82, imagePerceptualReportingEnabled: true, imagePerceptualGateEnabled: true, minimumImagePerceptualScore: 80 },
]
export const options = {
  mediaTypes: ['Film', 'TV', 'Music', 'Photo', 'Other'],
  ruleProfiles: ['CompatibilityH264', 'ConservativeHevc', 'ExperimentalAv1', 'ScottsSettings', 'RemuxCleanup', 'TrackCleanup'],
  ruleProfileSpecs: [
    { profile: 'CompatibilityH264', codec: 'h264', container: 'mp4', crf: 20, hdrHandling: 'Exclude', videoAudioCodec: 'aac', videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 209_715_200, skipsEfficientSources: true },
    { profile: 'ConservativeHevc', codec: 'hevc', container: 'mp4', crf: 24, hdrHandling: 'Exclude', videoAudioCodec: 'aac', videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 209_715_200, skipsEfficientSources: true },
    { profile: 'ExperimentalAv1', codec: 'av1', container: 'mkv', crf: 30, hdrHandling: 'Preserve', videoAudioCodec: null, videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 209_715_200, skipsEfficientSources: false },
    { profile: 'ScottsSettings', codec: 'hevc', container: 'mp4', crf: 24, hdrHandling: 'TonemapToSdr', videoAudioCodec: 'aac', videoAudioBitrateKbps: 96, downmixToStereo: true, minFileSizeBytes: 209_715_200, skipsEfficientSources: true },
    { profile: 'RemuxCleanup', codec: null, container: 'mkv', crf: null, hdrHandling: 'Preserve', videoAudioCodec: null, videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 0, skipsEfficientSources: false },
    { profile: 'TrackCleanup', codec: null, container: null, crf: null, hdrHandling: 'Preserve', videoAudioCodec: null, videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 0, skipsEfficientSources: false },
  ],
  hdrHandlings: ['Exclude', 'Preserve', 'TonemapToSdr'], videoCodecs: ['h264', 'hevc', 'av1'], containers: ['mp4', 'mkv'],
  encoderPresets: ['quick', 'balanced', 'efficient'], legacyEncoderPresets: [], imageFormats: ['webp', 'avif', 'jpeg'],
}
export const files = titles.map((title, i) => ({ id: i + 1, libraryId: 1, relativePath: `${title} (2026)/${title}.mkv`, sizeBytes: (8 + i * 2.1) * 1e9, status: 'Probed', mediaKind: 'Video', container: 'matroska', videoCodec: i === 2 ? 'hevc' : 'h264', width: 1920, height: 1080, durationSeconds: 4200 + i * 160, audioCodecs: 'aac', audioLanguages: 'eng', audioTrackCount: 1, subtitleTrackCount: 2, probedAt: when, probeError: null, optimisedMarker: null }))
export const checks = [
  { name: 'Decode health', outcome: 'Passed', detail: 'Complete decode finished without errors.' },
  { name: 'Duration', outcome: 'Passed', detail: '4,200 seconds retained; difference below 1%.' },
  { name: 'Audio tracks', outcome: 'Passed', detail: 'Required audio and subtitle tracks retained.' },
  { name: 'Perceptual quality (VMAF)', outcome: 'Passed', detail: 'Harmonic mean 96.2 · fifth percentile 94.1 · minimum 88.4.' },
  { name: 'Size saving', outcome: 'Passed', detail: 'Output is 62% smaller than the original.' },
]
export const jobs = files.slice(0, 6).map((file, i) => ({ id: file.id, mediaFileId: file.id, libraryId: 1, relativePath: file.relativePath,
  status: ['Transcoding', 'ReadyToReplace', 'Queued', 'Queued', 'Completed', 'Failed'][i], priority: 0, progress: i === 0 ? .68 : [1,4].includes(i) ? 1 : 0,
  errorMessage: i === 5 ? 'The output did not meet the configured quality target. Original retained.' : null,
  enqueueReason: null, failureCategory: i === 5 ? 'Verification' : null,
  ffmpegArguments: '-i /data/films/Lumen Coast.mkv -c:v hevc_qsv -global_quality 24 /work/job-1/output.mp4',
  videoEncoder: 'hevc_qsv', requestedVideoQuality: 24, effectiveVideoQuality: 24, videoQualityMode: 'icq', qualityRetryCount: 0,
  outputSizeBytes: [1,4].includes(i) ? 3_040_000_000 : null, verificationPassed: [1,4].includes(i) ? true : i === 5 ? false : null,
  verificationReportJson: [1,4].includes(i) ? JSON.stringify({checks}) : null, verifiedAt: [1,4].includes(i) ? when : null,
  enqueuedAt: '2026-09-17T11:00:00Z', startedAt: i === 0 ? '2026-09-17T11:50:00Z' : null, finishedAt: [1,4].includes(i) ? when : null,
  clearable: i === 4 || i === 5, workerName: null, remoteStage: null, waitingForWorker: false,
}))
export const queue = { ...settings, canStart: true, blockedReason: null, manuallyPaused: false, manualPauseMode: 'inactive', runningEncodesSuspended: false, suspendedEncodeCount: 0, pauseFailedEncodeCount: 0, runningJobs: 1, hardwareAccelerated: true, freeDiskBytes: 680e9, workRoot: '/work', waitingReason: null,
  workloadLanes: [
    { lane: 'Video', active: 1, capacity: 1, waiting: 2, reason: 'All video slots are busy.' },
    { lane: 'NonVideo', active: 0, capacity: 1, waiting: 0, reason: null },
    { lane: 'Evidence', active: 0, capacity: 2, waiting: 0, reason: null },
    { lane: 'Workers', active: 0, capacity: 2, waiting: 0, reason: null },
  ] }
export const stats = {
  bytesSaved: 184e9, originalBytes: 320e9, optimisedBytes: 136e9, filesOptimised: 84, averageSavingPercent: 57.5,
  inQuarantine: 3, quarantineReclaimableBytes: 28e9, queued: 2, running: 1, readyToReplace: 1, failed: 1,
  libraries: 4, enabledLibraries: 4, discoveredFiles: 478,
  byLibrary: [
    { libraryId: 1, libraryName: 'Documentary films', mediaType: 'Film', bytesSaved: 112e9, originalBytes: 192e9, optimisedBytes: 80e9, filesOptimised: 32 },
    { libraryId: 2, libraryName: 'Nature series', mediaType: 'Tv', bytesSaved: 54e9, originalBytes: 96e9, optimisedBytes: 42e9, filesOptimised: 38 },
    { libraryId: 4, libraryName: 'Landscape studies', mediaType: 'Photo', bytesSaved: 12e9, originalBytes: 22e9, optimisedBytes: 10e9, filesOptimised: 9 },
    { libraryId: 3, libraryName: 'Field recordings', mediaType: 'Music', bytesSaved: 6e9, originalBytes: 10e9, optimisedBytes: 4e9, filesOptimised: 5 },
  ],
}
export const watcher = { id: 1, name: 'Living room media', type: 'Jellyfin', baseUrl: 'https://media.example.com', hasToken: true, enabled: true, refreshOnReplace: true, showViewerNames: true, createdAt: when, updatedAt: when }
export const playbackQueue = { ...queue, canStart: false, runningJobs: 0, workloadLanes: queue.workloadLanes.map(lane=>({...lane,active:0,waiting:lane.lane==='Video'?3:0,reason:null})), blockedReason: 'Paused while Living room media is active (3 streams).', playbackHolds: [
  { watcher: watcher.name, kind: 'Movie', title: 'Lumen Coast', year: 2026, artworkUrl: '/api/playback/1/artwork', user: 'Taylor', device: 'Living room TV', paused: false },
  { watcher: watcher.name, kind: 'Episode', series: 'Night Survey', season: 1, episode: 2, title: 'The Signal', artworkUrl: '/api/playback/2/artwork', user: 'Morgan', device: 'Tablet', paused: true },
  { watcher: watcher.name, kind: 'Track', title: 'Blue Hour', artist: 'Studio Arc', artworkUrl: '/api/playback/3/artwork', user: 'Casey', device: 'Kitchen speaker', paused: false },
] }
export const results = files.slice(6, 8).map((file, i) => ({
  jobId: 20 + i, mediaFileId: file.id, relativePath: file.relativePath, libraryId: 1,
  libraryName: library.name, sourceSizeBytes: file.sizeBytes, outputSizeBytes: Math.round(file.sizeBytes * .38),
  vmafHarmonicMean: 96.2, videoEncoder: i ? 'hevc_videotoolbox' : 'hevc_qsv',
  workerName: i ? 'Studio Mac' : null, finishedAt: when,
}))
export const dailyResults = Array.from({ length: 30 }, (_, i) => ({
  date: new Date(Date.parse(when) - (29 - i) * 86_400_000).toISOString().slice(0, 10),
  bytesSaved: i % 4 === 0 ? 0 : (i % 7 + 1) * 1e9,
  files: i % 4 === 0 ? 0 : i % 5 + 1,
}))
export const replacements = files.slice(0,3).map((f,i) => ({id:f.id,jobId:f.id,mediaFileId:f.id, originalPath:'/data/films/'+f.relativePath, finalPath:'/data/films/'+f.relativePath.replace('.mkv','.mp4'), quarantinePath:`/trash/job-${f.id}/${titles[i]}.mkv`, originalSizeBytes:f.sizeBytes,newSizeBytes:Math.round(f.sizeBytes*.38),crossFilesystem:false,status:'Replaced',replacedAt:when,rolledBackAt:null,purgedAt:null,mediaKind:'Video',verificationPassed:true,verificationReportJson:JSON.stringify({checks})}))
// What "Optimise this file…" shows for the first title: a re-encode into the preset's MP4, so the name changes.
export const plan = {
  mediaFileId: 1, libraryId: 1, eligible: true, reason: 'Video qualifies for the library’s HEVC target.',
  kind: 'Video', action: 'Encode',
  source: { relativePath: files[0].relativePath, sizeBytes: files[0].sizeBytes, container: 'matroska', videoCodec: 'h264', width: 1920, height: 1080,
    durationSeconds: files[0].durationSeconds, isHdr: false, isDolbyVision: false, interlaced: false,
    audioCodecs: 'eac3', maxAudioChannels: 6, audioTrackCount: 2, subtitleTrackCount: 2 },
  picture: { codec: 'hevc', crf: 24, width: null, height: null, shrinkToHeight: null, frameRateCap: null, tonemapToSdr: false, deinterlace: false, cropBlackBars: false, noiseReduction: 'Off', upscales: false },
  image: null,
  sound: { codec: 'aac', bitrateKbps: 160, downmixToStereo: false },
  audioTracks: [{ index: 0, language: 'eng', kept: true }, { index: 1, language: 'fra', kept: true }],
  subtitleTracks: [{ index: 0, language: 'eng', kept: true }, { index: 1, language: 'fra', kept: true }],
  file: { container: 'mp4', fileName: 'Lumen Coast.mp4', renamed: true, mayBecomeMatroska: true },
}
// What unlocking dry-run would start on the documentation server: nothing is pending.
export const unlockEffects = { retentionDays: 14, originalsToDelete: 0, originalBytes: 0, duplicatesToDelete: 0, duplicateBytes: 0, librariesCleaningDuplicatesDaily: 0, jobsToReplace: 0, needsConfirmation: false }
export const candidates = files.map(f => ({ mediaFileId:f.id, libraryId:1, relativePath:f.relativePath,sizeBytes:f.sizeBytes,videoCodec:f.videoCodec,ruleProfile:'ConservativeHevc',eligible:f.id!==3,reason:f.id===3?'Already uses the target codec.':'Video qualifies for the library’s HEVC target.',mediaKind:'Video' }))
export const workers = ['Studio Mac', 'Studio PC'].map((name,i)=>({id:i+1,name,operatingSystem:i?'Windows':'macOS',architecture:i?'x64':'arm64',protocolVersion:5,sidecarVersion:applicationVersion,cpuBusyFraction:.12,gpuBusyFraction:.08,loadReportedAt:when,videoEncoders:[i?'hevc_nvenc':'hevc_videotoolbox'],audioEncoders:['aac'],hardwareDecoders:[i?'cuda':'videotoolbox'],vmaf:'Cpu',freeScratchBytes:400e9,maxConcurrency:1,pairedAt:when,lastSeenAt:when,revokedAt:null,online:true,drainRequestedAt:null,heldLeases:0,activeJobs:[],lastProblem:null,lastProblemAt:null}))
// Original vector illustrations created for documentation, not posters from a media provider.
export function artwork(id,wide=false) {
 const i=(Number(id)-1)%titles.length, color=['#387c81','#8b6075','#bc9250','#46735a'][i%4]
 if(wide) return `<svg xmlns="http://www.w3.org/2000/svg" width="1200" height="675"><defs><linearGradient id="sky" x2="0" y2="1"><stop stop-color="#2b6583"/><stop offset="1" stop-color="#c2b890"/></linearGradient></defs><rect width="1200" height="675" fill="url(#sky)"/><circle cx="875" cy="188" r="81" fill="#e6daba"/><path d="M0 400L150 300l200 130 200-160 200 115 250-85v375H0" fill="#426779"/><path d="M0 510L180 375l260 155 220-145 230 150 310-100v240H0" fill="#284d61"/><path d="M0 540l200-75 250 160 220-70 240 65 290-100v155H0" fill="#163345"/><text x="38" y="637" font-family="sans-serif" font-size="21" fill="#dce8df">LUMEN LANDSCAPE · FABRICATED DOCUMENTATION MEDIA</text></svg>`
 return `<svg xmlns="http://www.w3.org/2000/svg" width="${wide?1200:400}" height="${wide?675:600}" viewBox="0 0 400 600"><defs><linearGradient id="s" x2="1" y2="1"><stop stop-color="${color}"/><stop offset="1" stop-color="#0b1323"/></linearGradient></defs><rect width="400" height="600" fill="url(#s)"/><circle cx="260" cy="190" r="115" fill="#e3d9b7" opacity=".75"/><path d="M0 380L125 270l100 95 100-85 75 95v225H0" fill="#193947"/><path d="M0 440l130-90 130 80 140-60v230H0" fill="#0d2434"/><path d="M0 470q100-35 210 0t190 0M0 495q100-35 210 0t190 0" fill="none" stroke="#bde2d2" opacity=".3"/><text x="28" y="535" font-family="sans-serif" font-size="22" fill="#f2eee2">${titles[i]}</text><text x="28" y="567" font-family="sans-serif" font-size="10" letter-spacing="3" fill="#b9d0d8">DOCUMENTATION FICTION</text></svg>`
}

export const audioJob = { ...jobs[1], id: 31, mediaFileId: 31, libraryId: 3,
  relativePath: 'Field recording.opus', videoEncoder: null, requestedVideoQuality: null,
  effectiveVideoQuality: null, videoQualityMode: null, workerName: 'Audio worker',
  verificationReportJson: JSON.stringify({ checks: [{ name: 'Decode health', outcome: 'Passed', detail: 'Decoded cleanly.' }],
    audioQuality: { measurementLocation: 'Worker', unavailableReason: null,
      evidence: { metric: 'zimtohrli', revision: 'f9e7364df2f6a41f761f513b7ea6be7e2d6f2ce3', preparation: 'audio-f32le-48k-native-defaults-v1',
        assessment: { measured: true, coveredSeconds: 90, elapsedSeconds: 2,
          windows: [0,45,90].map(start => ({ window: { startSeconds: start, durationSeconds: 30 },
            distances: { frames: 1440000, channelDistances: [0.001234,0.005678] } })) } } } }) }

export const audioGatedJob = { ...audioJob, verificationReportJson: JSON.stringify({
  ...JSON.parse(audioJob.verificationReportJson),
  checks: [{ name: 'Perceptual audio quality (Zimtohrli)', outcome: 'Failed', detail: 'Largest measured audio difference 0.005678; maximum allowed 0.005. Above the selected limit. The original is unchanged.' }],
  audioQuality: { ...JSON.parse(audioJob.verificationReportJson).audioQuality, gateEnabled: true, gatePassed: false, maximumDistance: 0.005 }
}) }

export const soundtrackJob = { ...jobs[1], id: 41, mediaFileId: 41, status: "Verifying", verificationPassed: false, relativePath: "Lumen Coast soundtrack.mkv", verificationReportJson: JSON.stringify({ checks: [
  { name: 'Decode health', outcome: 'Passed', detail: 'Decoded cleanly.' },
  { name: 'Soundtrack 2: Perceptual audio quality', outcome: 'Failed', detail: 'Commentary exceeds the selected limit. The original is unchanged.' }
], soundtrackQuality: { gateEnabled: true, gatePassed: false, maximumDistance: 0.005, unavailableReason: null,
  tracks: ['Main soundtrack', 'Director commentary'].map((title, i) => ({
    track: { sourceAudioIndex: i, candidateAudioIndex: i, language: i ? 'fra' : 'eng', title },
    report: { ...JSON.parse(audioJob.verificationReportJson).audioQuality, gateEnabled: true,
      gatePassed: !i, maximumDistance: 0.005, evidence: {
        ...JSON.parse(audioJob.verificationReportJson).audioQuality.evidence,
        preparation: 'audio-f32le-48k-video-timeline-v1', assessment: {
          ...JSON.parse(audioJob.verificationReportJson).audioQuality.evidence.assessment,
          windows: [0,45,90].map(start => ({ window: {startSeconds:start,durationSeconds:30},
            distances: {frames:1440000,channelDistances:i ? [0.003,0.008] : [0.002,0.004]} }))
        }
      }
    }
  }))
} }) }

export const imageQualityJob = { ...jobs[1], id: 42, mediaFileId: 42, status: 'Verifying', relativePath: 'Lumen landscape.webp',
 verificationReportJson: JSON.stringify({ checks: [{name:'Decode health',outcome:'Passed',detail:'Decoded cleanly.'}],
 imagePerceptualQuality: {measurement:{width:1920,height:1080,alpha:true,maximumAlphaError:0,score:86.412,backgroundScores:[86.412,87.008]},
 error:null,gateEnabled:true,minimumScore:80,gatePassed:true,measurementLocation:'Server'} }) }

const logSetting = (value, variable) => ({ value, source: 'Default', variable, variableInvalid: false })
export const loggingSettings = {
  level: logSetting('Normal', 'OPTIMISARR_LOG_LEVEL'), folder: logSetting('/config/logs', 'OPTIMISARR_LOG_DIR'),
  keepDays: logSetting(90, 'OPTIMISARR_LOG_KEEP_DAYS'), maxMegabytes: logSetting(500, 'OPTIMISARR_LOG_MAX_MB'),
  defaultFolder: '/config/logs', storage: { folder: '/config/logs', usingFallback: false, unavailable: false, usedBytes: 39_845_888 },
}

const logLine = (time, attempt, code, text, extra = {}) =>
  ({ time: `2026-09-17T${time}Z`, attempt, source: 'Server', level: 'Info', kind: 'Step', code, text, values: null, ...extra })
const run = (tool, id) => ({ values: { tool, run: id } })
export const jobLog = {
  state: 'Available', start: 'job-2.jsonl@0', end: 'job-2.jsonl@4096', hasEarlier: false, restarted: false, problems: 2, attempts: 2, earlierText: null,
  entries: [
    logLine('10:02:11', 0, 'job.queued', 'Queued: Eligible for optimisation'),
    logLine('10:02:14', 1, 'lease.claimed', 'Studio Mac took the job', { values: { machine: 'Studio Mac' } }),
    logLine('10:02:15', 1, 'stage.FetchingSource', 'Studio Mac: receiving the original'),
    logLine('10:04:40', 1, 'quality.chosen', 'Quality 29 chosen: VMAF 94.1, target 93', { source: 'Studio Mac' }),
    logLine('10:04:40', 1, 'encode.started', 'Encoding with hevc_videotoolbox at quality 29', { values: { encoder: 'hevc_videotoolbox' } }),
    logLine('10:21:07', 1, 'lease.expired', 'Studio Mac stopped responding, so its claim ended. The original is untouched', { level: 'Warning', values: { outcome: 'interrupted' } }),
    logLine('10:21:10', 2, 'attempt.started', 'Started on this server', { values: { machine: 'Server' } }),
    logLine('10:21:12', 2, 'encode.started', 'Encoding with libx265 at crf 22', { values: { encoder: 'libx265' } }),
    logLine('10:21:12', 2, 'tool.started', "ffmpeg -i '/data/films/Northern Lights (2024).mkv' -c:v libx265 -crf 22 -c:a copy output.mkv", { kind: 'Command', ...run('ffmpeg', '7') }),
    logLine('10:21:13', 2, 'tool.output', 'Stream #0:0 -> #0:0 (h264 (native) -> hevc (libx265))\nStream #0:1 -> #0:1 (copy)', { kind: 'Output', ...run('ffmpeg', '7') }),
    logLine('11:08:30', 2, 'tool.finished', 'ffmpeg finished in 2837.4 s', { kind: 'Command', ...run('ffmpeg', '7') }),
    logLine('11:08:31', 2, 'verify.started', 'Checking the new file against the original'),
    logLine('11:12:02', 2, 'verify.size', 'Original 8.4 GB, new file 3.1 GB (63.1% smaller)', { kind: 'Result' }),
    logLine('11:12:02', 2, 'verify.passed', 'Decode health passed: Every frame decoded', { kind: 'Result' }),
    logLine('11:12:02', 2, 'verify.failed', 'Video quality failed: VMAF 91.2 is below 93', { kind: 'Result', level: 'Error' }),
    logLine('11:12:03', 2, 'job.failed', 'Failed: Video quality was below the target. The original is untouched', { level: 'Error', values: { outcome: 'failed' } }),
  ],
}
jobLog.problems = jobLog.entries.filter(entry => entry.level !== 'Info').length
