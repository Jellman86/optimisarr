<script lang="ts">
  // How close a converted image must look to its original, and what that takes in the format in use.
  import { i18n, t } from '../i18n/i18n.svelte'
  import { SUGGESTED_IMAGE_SCORE, imageLimits, isUnderUsualQuality, usualImageQuality } from '../image-limits'
  import { limitStop } from '../quality-limits'
  import QualityLimit, { type LimitHint } from './QualityLimit.svelte'

  let { id, value = $bindable(), format, formatLabel, quality, searching, identical, invalid, errorId }: {
    id: string
    value: number | null | undefined
    format: string
    formatLabel: string
    /** The quality number every image gets when none is searched for. */
    quality: number
    /** The quality is chosen per image to meet this limit, instead of images being refused by it. */
    searching: boolean
    /** Every image this library converts is saved without loss, at its own size, so what can be measured scores 100. */
    identical: boolean
    invalid: boolean
    errorId: string
  } = $props()

  const words = $derived(i18n.m.imageCheck)
  const hints = $derived.by((): LimitHint[] => {
    const named = imageLimits[limitStop(imageLimits, value)]
    const meaning = named ? [{ text: words[`meaning_${named.name}`] }] : []
    if (identical) return [...meaning, { text: words.hint_identical }]
    const usual = usualImageQuality(format, Number(value))
    if (usual === undefined) return meaning
    if (usual === null) return [...meaning, { text: t(words.hint_out_of_reach, { format: formatLabel }), warn: true }]
    if (!searching && isUnderUsualQuality(format, quality, usual)) return [...meaning, { text: t(words.hint_quality_low, { format: formatLabel, quality, usual }), warn: true }]
    return [...meaning, { text: t(words.hint_usual, { format: formatLabel, quality: usual }) }]
  })
</script>

<QualityLimit {id} label={words.limit_label} bind:value limits={imageLimits.map((limit) => ({ value: limit.value, label: words[limit.name] }))}
  suggested={SUGGESTED_IMAGE_SCORE} limitText={(score) => t(words.score_value, { score })} {hints}
  custom={{ max: 100, range: words.custom_range }} {invalid} {errorId} />
