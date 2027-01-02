<script lang="ts">
  import { i18n, t } from '../i18n/i18n.svelte'
  import { audioEncodingPresets, type AudioEncodingMode } from '../audio-encoding-presets'
  import StopSlider from './StopSlider.svelte'

  let { id, codec, bitrate, defaultBitrate, mode, video = false, onselect }: {
    id: string
    codec: string
    bitrate: number | null
    defaultBitrate: number
    mode: AudioEncodingMode
    video?: boolean
    onselect: (mode: AudioEncodingMode) => void
  } = $props()

  const stops = $derived([
    { mode: 'default' as const, label: i18n.m.audio_encoding.default, bitrate: defaultBitrate },
    ...audioEncodingPresets(codec).map(preset => ({ ...preset, label: {
      'space-saver': i18n.m.audio_encoding.space_saver,
      balanced: i18n.m.audio_encoding.balanced,
      high: i18n.m.audio_encoding.high,
      'very-high': i18n.m.audio_encoding.very_high,
    }[preset.mode] })),
    { mode: 'custom' as const, label: i18n.m.libraries.stop_custom, bitrate: bitrate ?? defaultBitrate },
  ])
  const selected = $derived(stops.findIndex(stop => stop.mode === mode))
  const budget = $derived(t(i18n.m.audio_encoding.budget, { codec: codec.toUpperCase(), bitrate: bitrate ?? defaultBitrate }))
  const savedDefaultBudget = $derived(mode === 'default' && bitrate != null)
</script>

<div class="min-w-0" data-audio-encoding-preset>
  <StopSlider {id} label={i18n.m.audio_encoding.title} {selected} valueText={`${stops[selected].label} · ${budget}`}
    stops={stops.map((stop) => ({ label: stop.label, title: t(i18n.m.audio_encoding.budget, { codec: codec.toUpperCase(), bitrate: stop.bitrate }) }))}
    describedby={savedDefaultBudget ? `${id}-saved` : undefined} onselect={(index) => onselect(stops[index].mode)} />
  <div class="mt-3 flex min-w-0 flex-wrap items-center gap-2">
    <span class="text-sm font-semibold text-ink-2">{stops[selected].label}</span>
    <span class="badge tone-neutral max-w-full whitespace-normal break-words">{budget}</span>
    {#if !video}<span class="text-xs text-ink-3">{t(i18n.m.audio_encoding.format, { container: codec === 'aac' ? 'm4a' : codec })}</span>{/if}
  </div>
  {#if savedDefaultBudget}<p id={`${id}-saved`} class="mt-2 text-xs leading-relaxed text-ink-3">{i18n.m.audio_encoding.saved_budget}</p>{/if}
  <!-- What the bitrate means for surround and downmix decides the value, so it stays beside the badge. -->
  <p class="mt-2 text-xs leading-relaxed text-ink-3">{i18n.m.audio_encoding.channel_note}</p>
</div>
