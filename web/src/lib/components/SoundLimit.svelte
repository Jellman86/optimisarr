<script lang="ts">
  // How close a converted soundtrack must sound to its original, and what that takes in the codec in use.
  import { i18n, t } from '../i18n/i18n.svelte'
  import { AUDIBLE_SOUND_DIFFERENCE, SUGGESTED_SOUND_LIMIT, isBitrateTooLow, searchableBitrate, soundLimits, usualBitrate } from '../sound-limits'
  import QualityLimit, { type LimitHint } from './QualityLimit.svelte'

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
  const hint = $derived.by((): LimitHint | null => {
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
</script>

<QualityLimit {id} label={words.limit_label} bind:value limits={soundLimits.map((limit) => ({ value: limit.value, label: words[limit.name] }))}
  suggested={SUGGESTED_SOUND_LIMIT} limitText={(limit) => t(words.limit_value, { value: number.format(limit) })} hints={hint ? [hint] : []}
  custom={{ max: 1, range: t(words.custom_range, { low: number.format(0.0002), high: number.format(0.008) }) }} {invalid} {errorId} />
