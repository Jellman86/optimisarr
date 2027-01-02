import assert from 'node:assert/strict'
import test from 'node:test'
import type { RuleProfileSpec, SaveLibrary } from './api.ts'
import { newLibraryDefaults } from './library-defaults.ts'
import { en } from './i18n/en.ts'
import { codecName, encodesVideo, optionalChecks, presetChanges, presetName, summariseLibrary, trackSavingApplies, trackSavingMinimum, vmafLevelName, type SummaryContext } from './library-summary.ts'

const balanced: RuleProfileSpec = {
  profile: 'ConservativeHevc', codec: 'hevc', container: 'mp4', crf: 24, hdrHandling: 'Exclude',
  videoAudioCodec: 'aac', videoAudioBitrateKbps: 160, audioTargetCodec: 'aac', audioBitrateKbps: 128, downmixToStereo: false,
  minFileSizeBytes: 200 * 1024 * 1024, skipsEfficientSources: true,
}
const context: SummaryContext = { m: en, locale: 'en', preset: balanced, retentionDays: 30, dryRun: false }

function library(changes: Partial<SaveLibrary> = {}): SaveLibrary {
  return { ...newLibraryDefaults(), name: 'TV', path: '/data/media/tv', mediaType: 'TV', ...changes }
}

function line(topic: string, changes: Partial<SaveLibrary> = {}, extra: Partial<SummaryContext> = {}) {
  const found = summariseLibrary(library(changes), { ...context, ...extra }).find((candidate) => candidate.topic === topic)
  assert.ok(found, `no ${topic} line`)
  return found
}

const tagTexts = (topic: string, changes: Partial<SaveLibrary> = {}, extra: Partial<SummaryContext> = {}) =>
  line(topic, changes, extra).tags.map((tag) => `${tag.tone}:${tag.text}`)

test('a new TV library reads as five lines with nothing left out', () => {
  const lines = summariseLibrary(library(), context)

  assert.deepEqual(lines.map((entry) => entry.topic), ['files', 'video', 'audio', 'checks', 'schedule'])
  assert.equal(line('files').text, 'Only video files over 200 MB. Skips files already in HEVC (H.265), files that are already small for their picture, HDR files, Dolby Vision files and interlaced video.')
  assert.equal(line('video').text, 'Re-encodes video to HEVC (H.265). Each file gets the smallest size that still scores 93 (Visually lossless) against the original. Picture size, frame rate and colour are kept. MKV and MP4 files keep their container and name. Other types are renamed: AVI, TS and WMV become MKV, and M4V and MOV become MP4. An MP4 holding something MP4 cannot carry becomes MKV.')
  assert.equal(line('video').detail, 'Balanced preset')
  assert.equal(line('audio').text, 'Converts audio to AAC. Keeps surround. Keeps every audio language. Keeps every subtitle.')
  assert.equal(line('checks').text, 'A new file must play from start to end, be the same length, keep every audio track, be smaller and score 93 for picture quality.')
  assert.equal(line('schedule').text, 'You queue files yourself. A file that passes waits for you, then replaces the original. Originals stay in Quarantine for 30 days, then they are deleted.')
})

test('the files line names every skip rule that is on', () => {
  const text = line('files', {
    minFileSizeBytes: 200 * 1024 * 1024, reencodeSameCodecAboveBytes: 1024 ** 3, skipEfficientSources: false,
    maxHeight: 1440, excludePaths: 'Extras\nSamples', excludeHardLinkedFiles: true, skipSourceCodecs: 'vp9, av1', enabled: false,
  }).text

  assert.match(text, /^Only video files over 200 MB\./)
  assert.match(text, /files already in HEVC \(H\.265\) under 1(\.0+)? GB/)
  assert.doesNotMatch(text, /already small for their picture/)
  assert.match(text, /video taller than 1440p/)
  assert.match(text, /anything with Extras and Samples in its path/)
  assert.match(text, /hardlinked files/)
  assert.match(text, /vp9 and av1 files/)
  assert.match(text, /This library is switched off, so nothing is scanned or queued\.$/)
})

test('a preset that tries files that are already small does not claim to skip them', () => {
  const files = (preset: RuleProfileSpec) => summariseLibrary(library({ skipEfficientSources: true }), { ...context, preset }).find((entry) => entry.topic === 'files')!.text
  assert.match(files(balanced), /already small for their picture/)
  assert.doesNotMatch(files({ ...balanced, skipsEfficientSources: false }), /already small for their picture/)
})

test('the size the server goes by is named, for the files it applies to', () => {
  assert.match(line('files').text, /^Only video files over 200 MB\./)
  assert.match(line('files', { minFileSizeBytes: 0 }).text, /^All video files\./)
  assert.match(line('files', { ruleProfile: 'TrackCleanup', minFileSizeBytes: 500 * 1024 * 1024 }).text, /^All video files\./)
  // Music and photos have a fixed size of their own, whatever the library saved.
  assert.match(line('files', { mediaType: 'Music', minFileSizeBytes: 900 * 1024 * 1024 }).text, /^Only audio files over 4(\.0)? MB\./)
  assert.match(line('files', { mediaType: 'Photo' }).text, /^Only image files over 200(\.0)? KB\./)
  assert.match(line('files', { mediaType: 'Music', trimAudioSilence: true, trimSilenceWithoutConverting: true }).text, /^All audio files\./)
  assert.match(line('files', { mediaType: 'Other' }).text,
    /^Only video files over 200 MB\. Only audio files over 4(\.0)? MB\. Only image files over 200(\.0)? KB\./)
  // Track cleanup only ever touches video, so a mixed library says nothing about sizes for the rest.
  assert.equal(line('files', { mediaType: 'Other', ruleProfile: 'TrackCleanup' }).text.match(/audio|image/), null)
})

test('counts are shown when the saved rules have been resolved', () => {
  assert.equal(line('files').detail, null)
  assert.equal(line('files', {}, { counts: { eligible: 1283, skipped: 863 } }).detail, '1,283 picked · 863 skipped, each with its reason in Candidates')
})

test('every setting that changes the picture adds its own sentence and one tag that cannot be dropped', () => {
  for (const [changes, sentence] of [
    [{ videoDownscaleHeight: 1080 }, 'Shrinks video taller than 1080p down to 1080p.'],
    [{ maxFrameRate: 30 }, 'Halves frame rates above 30 fps.'],
    [{ cropBlackBars: true }, 'Removes black bars.'],
    [{ hdrHandling: 'TonemapToSdr' }, 'Converts HDR to SDR.'],
    [{ optimiseDolbyVision: true }, 'Re-encodes Dolby Vision files, which loses Dolby Vision.'],
    [{ deinterlaceVideo: true }, 'Deinterlaces interlaced video.'],
    [{ noiseReduction: 'Strong' }, 'Reduces noise (Strong).'],
    [{ superResolutionEnabled: true }, 'Upscales with AI before the checks.'],
  ] as [Partial<SaveLibrary>, string][]) {
    const found = line('video', changes)
    assert.ok(found.text.includes(sentence), `${sentence} missing from: ${found.text}`)
    assert.ok(!found.text.includes('Picture size, frame rate and colour are kept.'))
    assert.deepEqual(found.tags.filter((tag) => tag.tone === 'warn').map((tag) => tag.text), ['Changes the picture', 'Renames some files'])
  }
})

test('a keyframe interval is named without claiming the picture changes', () => {
  const set = line('video', { keyframeIntervalSeconds: 10 })

  assert.ok(set.text.includes('Keyframes no more than 10 s apart.'), set.text)
  assert.ok(set.text.includes('Picture size, frame rate and colour are kept.'))
  assert.deepEqual(set.tags.map((tag) => tag.text), ['Renames some files'])
  assert.ok(!line('video').text.includes('Keyframes'))
  assert.ok(!line('video', { ruleProfile: 'RemuxCleanup', keyframeIntervalSeconds: 10 }).text.includes('Keyframes'))
})

test('upscaling is not claimed while it is switched off for the whole server', () => {
  const off = line('video', { superResolutionEnabled: true }, { upscalingOn: false })

  assert.ok(!off.text.includes('Upscales with AI'))
  assert.ok(off.text.includes('Picture size, frame rate and colour are kept.'))
  assert.ok(line('video', { superResolutionEnabled: true }, { upscalingOn: true }).text.includes('Upscales with AI before the checks.'))
})

test('a fixed container says files are renamed, and keeping the source container says which names change', () => {
  assert.deepEqual(tagTexts('video'), ['warn:Renames some files'])
  assert.match(line('video').text, /MKV and MP4 files keep their container and name\. Other types are renamed: AVI, TS and WMV become MKV, and M4V and MOV become MP4\. An MP4 holding something MP4 cannot carry becomes MKV\./)
  assert.doesNotMatch(line('video').text, /Each file keeps its container and its name/)
  assert.deepEqual(tagTexts('video', { targetContainer: null }), ['warn:Renames files'])
  assert.match(line('video', { targetContainer: 'mkv' }).text, /Files are written as MKV\. A file in another container gets a new name\./)
})

test('the quality sentence follows the strategy and whether the picture is checked', () => {
  assert.match(line('video', { videoQualityStrategy: 'Fixed' }).text, /Every file uses quality 24, then must score 93 \(Visually lossless\) against the original\./)
  assert.match(line('video', { videoQualityStrategy: 'Fixed', vmafQualityGateEnabled: false, qualityCrf: 21 }).text, /Every file uses quality 21\. The picture is not scored against the original\./)
  assert.match(line('video', { minVmafHarmonicMean: 91 }).text, /still scores 91 against the original\./)
  assert.equal(vmafLevelName(library({ minVmafHarmonicMean: 85, minVmafMin: 70, minVmafCatastrophicMin: 40 }), en), 'Balanced')
})

test('no-encode modes say nothing is re-encoded and never claim a quality target', () => {
  const remux = line('video', { ruleProfile: 'RemuxCleanup' })
  const cleanup = line('video', { ruleProfile: 'TrackCleanup' })

  assert.match(remux.text, /^Cleans up each file's container without re-encoding\./)
  assert.doesNotMatch(remux.text, /scores/)
  assert.match(cleanup.text, /No languages are set to keep yet, so every file is skipped\.$/)
  assert.doesNotMatch(line('video', { ruleProfile: 'TrackCleanup', keepAudioLanguages: 'eng' }).text, /skipped/)
  assert.doesNotMatch(line('checks', { ruleProfile: 'RemuxCleanup' }).text, /picture quality/)
})

const remuxPreset: RuleProfileSpec = { ...balanced, profile: 'RemuxCleanup', codec: null, container: 'mkv', crf: null, hdrHandling: 'Preserve', videoAudioCodec: null, minFileSizeBytes: 0, skipsEfficientSources: false }

test('a clean-up library still says the files it skips by HDR and by height', () => {
  const remux = { ruleProfile: 'RemuxCleanup' }

  assert.equal(line('files', remux, { preset: remuxPreset }).text, 'All video files.')
  assert.equal(line('files', { ...remux, hdrHandling: 'Exclude', maxHeight: 1080 }, { preset: remuxPreset }).text,
    'All video files. Skips HDR files and video taller than 1080p.')
  assert.doesNotMatch(line('files', { ruleProfile: 'TrackCleanup', hdrHandling: 'Exclude' }, { preset: remuxPreset }).text, /HDR/)
})

test('a clean-up library with a saved video codec is reported as re-encoding, because the server would', () => {
  const stale = { ruleProfile: 'RemuxCleanup', targetVideoCodec: 'av1' }
  const video = line('video', stale, { preset: remuxPreset })

  assert.equal(encodesVideo(library(stale)), true)
  assert.equal(encodesVideo(library({ ruleProfile: 'RemuxCleanup' })), false)
  assert.equal(encodesVideo(library({ ruleProfile: 'TrackCleanup', targetVideoCodec: 'av1' })), false)
  assert.match(video.text, /^Set to clean up without re-encoding, but a saved video codec \(AV1\) makes it re-encode video\./)
  assert.doesNotMatch(video.text, /Video and audio are not touched/)
  assert.ok(video.tags.some((tag) => tag.tone === 'warn' && tag.text === 'Re-encodes video'))
  assert.match(line('files', stale, { preset: remuxPreset }).text, /files already in AV1/)
})

test('a no-re-encode mode is named for what it is, not as the Balanced preset', () => {
  assert.equal(presetName('RemuxCleanup', en), 'Remux / cleanup')
  assert.equal(presetName('TrackCleanup', en), 'Track cleanup')
  assert.equal(presetName('ConservativeHevc', en), 'Balanced')
})

test('keeping some languages says tracks are removed and tags the line', () => {
  const found = line('audio', { keepAudioLanguages: 'eng, jpn', keepSubtitleLanguages: 'eng' })

  assert.match(found.text, /Keeps ENG and JPN audio only\. Tracks tagged with another language are removed\./)
  assert.match(found.text, /Keeps ENG subtitles only\. If none match, the new file has no subtitles\./)
  assert.deepEqual(found.tags, [{ tone: 'warn', text: 'Removes tracks' }])
  assert.deepEqual(line('audio').tags, [])
})

test('copied audio and a stereo mix-down are said plainly', () => {
  assert.match(line('audio', { videoAudioCodec: 'copy' }).text, /^Audio is left untouched\./)
  assert.match(line('audio', { downmixToStereo: true }).text, /Mixes surround down to stereo\./)
})

test('a music library that also trims files it does not convert says so instead of leaving lossy audio alone', () => {
  const music = summariseLibrary(library({ mediaType: 'Music', audioTargetCodec: 'opus', audioBitrateKbps: 96,
    trimAudioSilence: true, trimSilenceWithoutConverting: true }), context)

  assert.equal(music[1].text, 'Converts lossless audio to Opus at 96 kb/s. Lossy audio is not converted. '
    + "Trims silence from the start and end of each track. Files that aren't converted are trimmed too, keeping their format. "
    + 'A converted file gets a new extension, so its name changes.')
  assert.equal(codecName('pcm_s24le'), 'PCM')
})

test('music and photo libraries get their own lines and no video line', () => {
  const music = summariseLibrary(library({ mediaType: 'Music', audioTargetCodec: 'opus', audioBitrateKbps: 96 }), context)
  const photo = summariseLibrary(library({ mediaType: 'Photo', targetImageFormat: 'webp', imageDownscaleMode: 'MaxLongEdge', imageDownscaleValue: 3840 }), context)

  assert.deepEqual(music.map((entry) => entry.topic), ['files', 'audio', 'checks', 'schedule'])
  assert.equal(music[1].title, 'Audio')
  assert.equal(music[1].text, 'Converts lossless audio to Opus at 96 kb/s. Lossy audio is left alone. A converted file gets a new extension, so its name changes.')
  assert.deepEqual(music[1].tags, [{ tone: 'warn', text: 'Renames files' }])
  assert.deepEqual(photo.map((entry) => entry.topic), ['files', 'images', 'checks', 'schedule'])
  assert.equal(photo[1].text, 'Converts PNG, BMP and GIF images to WebP without any loss. Images that are already compressed are left alone. Shrinks images to fit 3840 px on the long edge. A converted file gets a new extension, so its name changes.')
  assert.deepEqual(photo[1].tags, [{ tone: 'warn', text: 'Changes the picture' }, { tone: 'warn', text: 'Renames files' }])
  assert.match(photo[2].text, /^A new file must open without errors, be smaller, match the original picture closely and keep its EXIF data and colour profile\.$/)
})

test('the photo line says what really happens to each kind of image', () => {
  const images = (overrides: Partial<SaveLibrary>) => summariseLibrary(library({ mediaType: 'Photo', ...overrides }), context)[1]
  const nothing = images({})
  assert.equal(nothing.text, 'Converts nothing, because JPEG always loses a little and this library does not allow that.')
  assert.deepEqual(nothing.tags, [])
  const start = (overrides: Partial<SaveLibrary>) => images(overrides).text.split(' Images are not resized.')[0]
  assert.equal(start({ reencodeLossyImages: true, imageQuality: 90 }), 'Converts images to JPEG at quality 90.')
  assert.equal(start({ reencodeLossyImages: true, targetImageFormat: 'webp' }), 'Converts images to WebP at quality 80. PNG, BMP and GIF images are saved without any loss.')
  const chosen = { targetImageFormat: 'webp', adaptiveImageQuality: true, imagePerceptualGateEnabled: true, minimumImagePerceptualScore: 80 }
  assert.equal(start({ ...chosen, reencodeLossyImages: true }), 'Converts images to WebP, at the smallest size that still scores 80.')
  assert.equal(start(chosen), 'Converts PNG images to WebP, at the smallest size that still scores 80. Images that are already compressed are left alone.')
})

test('the schedule line follows the choice of three, the window, retention and dry-run', () => {
  assert.match(line('schedule', { autoEnqueueEnabled: true }).text, /^Eligible files are queued automatically, at any time\./)
  assert.match(line('schedule', { autoEnqueueEnabled: true, autoEnqueueWindowStart: '01:00', autoEnqueueWindowEnd: '06:00' }).text, /between 01:00 and 06:00\./)
  assert.match(line('schedule', { autoReplace: true }).text, /A file that passes replaces the original straight away\./)
  assert.deepEqual(tagTexts('schedule'), ['warn:Deletes originals after 30 days'])
  assert.deepEqual(tagTexts('schedule', {}, { retentionDays: 1 }), ['warn:Deletes originals after 1 day'])
  assert.match(line('schedule', {}, { retentionDays: 0 }).text, /Originals stay in Quarantine until you approve them\.$/)
  assert.deepEqual(tagTexts('schedule', {}, { retentionDays: 0 }), [])
  assert.match(line('schedule', {}, { dryRun: true }).text, /Replacing is locked for now \(dry-run\)\.$/)
  assert.match(line('schedule', { priority: 2 }).text, /Queue priority: Highest\.$/)
})

test('saving elsewhere never mentions Quarantine or deleting, even with replace automatically left on', () => {
  const found = line('schedule', { moveOnComplete: true, targetFolder: '/data/optimised/tv', autoReplace: true }, { dryRun: true })

  assert.equal(found.text, 'You queue files yourself. A file that passes is saved under /data/optimised/tv. The original is not touched.')
  assert.deepEqual(found.tags, [])
})

test('presetChanges counts only what differs from the preset, and same-as-source is not a change', () => {
  assert.deepEqual(presetChanges(library(), balanced), [])
  assert.deepEqual(presetChanges(library({ targetVideoCodec: 'hevc', qualityCrf: 24, hdrHandling: 'Exclude' }), balanced), [])
  // Surround and audio bitrate have no "Changed by you" row to reset, so they are not counted.
  assert.deepEqual(presetChanges(library({ targetVideoCodec: 'av1', targetContainer: 'mkv', qualityCrf: 20, downmixToStereo: true, videoAudioBitrateKbps: 96 }), balanced),
    ['targetVideoCodec', 'targetContainer', 'qualityCrf'])
  assert.equal(line('video', { qualityCrf: 20 }).detail, 'Balanced preset · 1 change')
  assert.equal(line('video', { qualityCrf: 20, targetVideoCodec: 'av1' }).detail, 'Balanced preset · 2 changes')
})

test('optionalChecks lists only the checks this kind of library can have', () => {
  assert.deepEqual(optionalChecks(library()).map((check) => check.key), ['audio', 'subtitles', 'smaller', 'picture', 'soundtrack', 'loudness', 'clipping'])
  assert.deepEqual(optionalChecks(library({ mediaType: 'Photo' })).map((check) => check.key), ['smaller', 'ssim', 'imageScore', 'metadata'])
  assert.equal(line('checks').detail, '3 optional on · 4 optional off')
})

test('not knowing how long originals are kept is said, with a warning, instead of left out', () => {
  const unknown = line('schedule', {}, { retentionDays: 'unavailable' })

  assert.match(unknown.text, /Optimisarr couldn’t check how long originals are kept\. They may be deleted after a number of days\./)
  assert.deepEqual(unknown.tags, [{ tone: 'warn', text: 'May delete originals' }])
  assert.deepEqual(line('schedule', { moveOnComplete: true, targetFolder: '/optimised' }, { retentionDays: 'unavailable' }).tags, [])
})

test('a mixed library that only cleans up video still says its audio files are mixed down', () => {
  const mixed = { mediaType: 'Other', ruleProfile: 'RemuxCleanup', downmixToStereo: true }

  assert.match(line('audio', mixed, { preset: remuxPreset }).text, /Mixes surround down to stereo\./)
})

test('a minimum track-removal saving is named where it governs the work, and nowhere else', () => {
  const minimum = { minimumTrackRemovalSavingPercent: 5, minimumTrackRemovalSavingBytes: 1024 ** 3 }

  assert.match(line('video', { ruleProfile: 'TrackCleanup', keepAudioLanguages: 'eng', ...minimum }).text,
    /A file is only rewritten when the tracks removed would save at least 5% and 1\.0 GB\.$/)
  assert.match(line('video', { ruleProfile: 'TrackCleanup', keepAudioLanguages: 'eng', minimumTrackRemovalSavingPercent: 5 }).text,
    /would save at least 5%\.$/)
  assert.match(line('video', { ruleProfile: 'RemuxCleanup', ...minimum }).text,
    /A file already in its target container is only rewritten to remove tracks when they would save at least 5% and 1\.0 GB\./)
  assert.doesNotMatch(line('video', { ruleProfile: 'TrackCleanup', keepAudioLanguages: 'eng' }).text, /rewritten/)
  assert.doesNotMatch(line('video', minimum).text, /rewritten/)
  assert.doesNotMatch(line('video', { ruleProfile: 'RemuxCleanup', targetVideoCodec: 'hevc', ...minimum }).text, /rewritten/)
  assert.doesNotMatch(line('video', { ruleProfile: 'RemuxCleanup', videoAudioCodec: 'aac', ...minimum }).text, /rewritten/)
})

test('the minimum applies to track cleanup and to a remux that copies everything', () => {
  assert.equal(trackSavingApplies(library({ ruleProfile: 'TrackCleanup' })), true)
  assert.equal(trackSavingApplies(library({ ruleProfile: 'RemuxCleanup' })), true)
  assert.equal(trackSavingApplies(library({ ruleProfile: 'RemuxCleanup', videoAudioCodec: 'copy' })), true)
  assert.equal(trackSavingApplies(library({ ruleProfile: 'RemuxCleanup', targetVideoCodec: 'av1' })), false)
  assert.equal(trackSavingApplies(library({ ruleProfile: 'ConservativeHevc' })), false)
  assert.equal(trackSavingMinimum(library(), 'en'), null)
})

test('a mixed library that only cleans up tracks names no image checks, because images are left alone', () => {
  const cleanup = library({ mediaType: 'Other', ruleProfile: 'TrackCleanup', imageQualityGateEnabled: true, imagePerceptualGateEnabled: true, imageMetadataGateEnabled: true })
  assert.deepEqual(optionalChecks(cleanup).filter((check) => ['ssim', 'imageScore', 'metadata'].includes(check.key)), [])
  assert.equal(optionalChecks({ ...cleanup, ruleProfile: 'ConservativeHevc' }).filter((check) => ['ssim', 'imageScore', 'metadata'].includes(check.key)).length, 3)
})
