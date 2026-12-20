<script lang="ts">
  // A number chosen from a few sensible ones, or typed when none of them fit.
  import { i18n } from '../i18n/i18n.svelte'

  let { id, label, value = $bindable(), options, customLabel, min, max, disabled = false }: {
    id: string
    label: string
    value: number | null
    options: { value: number; label: string }[]
    /** Names the typed number, with its unit. */
    customLabel: string
    min: number
    max: number
    disabled?: boolean
  } = $props()

  let typing = $state(false)
  const custom = $derived(typing || !options.some(option => option.value === value))

  function choose(event: Event & { currentTarget: HTMLSelectElement }) {
    typing = event.currentTarget.value === 'custom'
    if (!typing) value = Number(event.currentTarget.value)
  }
</script>

<select {id} class="input" aria-label={label} value={custom ? 'custom' : String(value)} onchange={choose} {disabled}>
  {#each options as option (option.value)}<option value={String(option.value)}>{option.label}</option>{/each}
  <option value="custom">{i18n.m.settings.logging_custom}</option>
</select>
{#if custom}
  <label class="mt-2 block text-xs text-ink-3" for={`${id}-custom`}>{customLabel}</label>
  <input id={`${id}-custom`} class="input mt-1" type="number" inputmode="numeric" step="1" {min} {max} bind:value {disabled} />
{/if}
