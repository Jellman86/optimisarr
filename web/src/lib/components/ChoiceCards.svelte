<script lang="ts" module>
  export type ChoiceCard<T extends string> = {
    value: T
    label: string
    /** What happens when this is chosen, or why it cannot be. */
    description: string
    disabled?: boolean
  }
</script>

<script lang="ts" generics="T extends string">
  // One question with a few answers that each need a line of explanation.
  let { name, label, choices, value, onselect }: {
    name: string
    label: string
    choices: ChoiceCard<T>[]
    value: T
    onselect: (value: T) => void
  } = $props()
</script>

<div class="grid gap-2 md:grid-cols-2" role="radiogroup" aria-label={label}>
  {#each choices as choice (choice.value)}
    <label class="choice flex items-start gap-3 rounded-xl p-3 {value === choice.value ? 'choice-selected' : ''} {choice.disabled ? 'cursor-not-allowed' : ''}">
      <input type="radio" {name} value={choice.value} class="radio mt-0.5" disabled={choice.disabled}
        checked={value === choice.value} onchange={() => onselect(choice.value)} />
      <span class="min-w-0">
        <span class="block text-sm font-semibold {choice.disabled ? 'text-ink-3' : 'text-ink'}">{choice.label}</span>
        <span class="mt-0.5 block text-xs leading-relaxed text-ink-2">{choice.description}</span>
      </span>
    </label>
  {/each}
</div>
