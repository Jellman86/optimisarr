<script lang="ts" module>
  export type NamedLimit = { value: number; label: string }
  export type LimitHint = { text: string; warn?: boolean }
</script>

<script lang="ts">
  // How close a new file must stay to its original: named stops, strictest first, or a number of
  // the operator's own, and under them what the chosen limit means.
  import { i18n } from '../i18n/i18n.svelte'
  import { limitStop } from '../quality-limits'
  import StopSlider from './StopSlider.svelte'

  let { id, label, value = $bindable(), limits, suggested, limitText, hints, custom, invalid, errorId }: {
    id: string
    label: string
    value: number | null | undefined
    limits: NamedLimit[]
    suggested: number
    limitText: (value: number) => string
    hints: LimitHint[]
    custom: { max: number; range: string }
    invalid: boolean
    errorId: string
  } = $props()

  // Custom stays chosen while its number happens to match a named stop.
  let customChosen = $state(false)
  const stops = $derived([
    ...limits.map((limit) => ({ label: limit.label, title: limitText(limit.value) })),
    { label: i18n.m.libraries.stop_custom },
  ])
  const named = $derived(customChosen ? -1 : limitStop(limits, value))
  const selected = $derived(named < 0 ? limits.length : named)
  const shown = $derived(value == null || invalid ? '' : limitText(Number(value)))

  function select(index: number) {
    customChosen = index === limits.length
    if (!customChosen) value = limits[index].value
  }
</script>

<div class="min-w-0" data-quality-limit>
  <StopSlider id="{id}-stop" {label} {stops} {selected} valueText={[stops[selected].label, shown].filter(Boolean).join(' · ')}
    describedby="{id}-hint" onselect={select} />
  <div class="mt-3 flex min-w-0 flex-wrap items-center gap-2">
    <span class="text-sm font-semibold text-ink-2">{stops[selected].label}</span>
    {#if named >= 0 && value === suggested}<span class="badge tone-accent">{i18n.m.soundCheck.suggested}</span>{/if}
    {#if shown}<span class="badge tone-neutral" data-limit-value>{shown}</span>{/if}
  </div>
  {#if selected === limits.length}
    <div class="mt-3 max-w-[16rem]">
      <label class="label" for="{id}-limit">{i18n.m.libraries.stop_custom}</label>
      <input id="{id}-limit" class="input" type="number" min="0" max={custom.max} step="any" aria-invalid={invalid} aria-describedby="{errorId} {id}-range"
        oninput={() => (customChosen = true)} bind:value />
      <p id="{id}-range" class="mt-1 text-xs leading-relaxed text-ink-3">{custom.range}</p>
    </div>
  {/if}
  <div id="{id}-hint" role="status" class="mt-2 space-y-1 text-sm leading-relaxed">
    {#each value == null || invalid ? [] : hints as hint (hint.text)}
      <p class={hint.warn ? 'font-medium text-warn' : 'text-ink-3'} data-limit-hint={hint.warn ? 'warn' : ''}>{hint.text}</p>
    {/each}
  </div>
</div>
