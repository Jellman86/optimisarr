<script lang="ts">
  // How close a converted soundtrack must sound to its original: named stops or a number of the
  // operator's own, and under them what that limit takes in the codec in use.
  import { i18n, t } from '../i18n/i18n.svelte'
  import { AUDIBLE_SOUND_DIFFERENCE, SUGGESTED_SOUND_LIMIT, isBitrateTooLow, searchableBitrate, soundLimits, soundLimitStop, usualBitrate } from '../sound-limits'
  import StopSlider from './StopSlider.svelte'

  let { id, value = $bindable(), codec, codecLabel, bitrate, searching, invalid, errorId }: {
    id: string
    value: number | null | undefined
    codec: string
    codecLabel: string
    /** The bitrate every file gets when none is searched for. */
    bitrate: number
    /** The bitrate is chosen per file to meet this limit, instead of files being refused by it. */
    searching: boolean
    invalid: boolean
    errorId: string
  } = $props()

  const words = $derived(i18n.m.soundCheck)
  const number = $derived(new Intl.NumberFormat(i18n.locale, { maximumFractionDigits: 20 }))
  // Custom stays chosen while its number happens to match a named stop.
  let customChosen = $state(false)
  const named = $derived(customChosen ? -1 : soundLimitStop(value))
  const stops = $derived([
    ...soundLimits.map((limit) => ({ label: words[limit.name], title: t(words.limit_value, { value: number.format(limit.value) }) })),
    { label: i18n.m.libraries.stop_custom },
  ])
  const selected = $derived(named < 0 ? soundLimits.length : named)
  const limitText = $derived(value == null || invalid ? '' : t(words.limit_value, { value: number.format(Number(value)) }))

  const hint = $derived.by((): { text: string; warn?: boolean } | null => {
    if (value == null || invalid) return null
    const limit = Number(value)
    const nearest = searchableBitrate(codec, bitrate)
    if (searching && nearest !== bitrate) return { text: t(words.hint_start, { codec: codecLabel, bitrate, nearest }), warn: true }
    if (limit > AUDIBLE_SOUND_DIFFERENCE) return { text: t(words.hint_audible, { audible: number.format(AUDIBLE_SOUND_DIFFERENCE) }), warn: true }
    const usual = usualBitrate(codec, limit)
    if (usual === undefined) return null
    if (usual === null) return { text: t(words.hint_out_of_reach, { codec: codecLabel }), warn: true }
    if (!searching && isBitrateTooLow(codec, limit, bitrate)) return { text: t(words.hint_bitrate_low, { codec: codecLabel, bitrate, usual }), warn: true }
    if (limit < soundLimits[soundLimits.length - 1].value) return { text: t(words.hint_usual, { codec: codecLabel, bitrate: usual }) }
    return { text: searching ? t(words.hint_faults_search, { codec: codecLabel }) : t(words.hint_faults, { codec: codecLabel, bitrate: usual }) }
  })

  function select(index: number) {
    customChosen = index === soundLimits.length
    if (!customChosen) value = soundLimits[index].value
  }
</script>

<div class="min-w-0" data-quality-limit>
  <StopSlider id="{id}-stop" label={words.limit_label} {stops} {selected} valueText={[stops[selected].label, limitText].filter(Boolean).join(' · ')}
    describedby="{id}-hint" onselect={select} />
  <div class="mt-3 flex min-w-0 flex-wrap items-center gap-2">
    <span class="text-sm font-semibold text-ink-2">{stops[selected].label}</span>
    {#if named >= 0 && value === SUGGESTED_SOUND_LIMIT}<span class="badge tone-accent">{words.suggested}</span>{/if}
    {#if limitText}<span class="badge tone-neutral" data-limit-value>{limitText}</span>{/if}
  </div>
  {#if selected === soundLimits.length}
    <div class="mt-3 max-w-[16rem]">
      <label class="label" for="{id}-limit">{i18n.m.libraries.stop_custom}</label>
      <input id="{id}-limit" class="input" type="number" min="0" max="1" step="any" aria-invalid={invalid} aria-describedby="{errorId} {id}-range"
        oninput={() => (customChosen = true)} bind:value />
      <p id="{id}-range" class="mt-1 text-xs leading-relaxed text-ink-3">{t(words.custom_range, { low: number.format(0.0002), high: number.format(0.008) })}</p>
    </div>
  {/if}
  <p id="{id}-hint" role="status" class="mt-2 text-sm leading-relaxed {hint?.warn ? 'font-medium text-warn' : 'text-ink-3'}" data-limit-hint={hint?.warn ? 'warn' : ''}>{hint?.text ?? ''}</p>
</div>
