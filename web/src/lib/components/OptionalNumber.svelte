<script lang="ts">
  // A whole number that can also be switched off, so neither 0 nor an empty box ever has to mean
  // "off". Off is stored as 0.
  let { id, value = $bindable(), offLabel, onLabel, numberLabel, unit, startAt }: {
    id: string
    value: number
    /** What happens without a number. */
    offLabel: string
    /** What happens with one. */
    onLabel: string
    /** Names the box, which has no label of its own on the page. */
    numberLabel: string
    unit: string
    /** The number to begin with when it is switched on. */
    startAt: number
  } = $props()

  let lastNumber = 0

  function choose(event: Event & { currentTarget: HTMLSelectElement }) {
    if (event.currentTarget.value === 'on') value = lastNumber || startAt
    else {
      lastNumber = value
      value = 0
    }
  }

  // What someone is typing, the number that counts meanwhile, and the one from before they began.
  // Each key press counts, so emptying "30" passes through 3: the number to bring back is 30.
  // Once the number changes from outside, such as by a save, the box shows that number instead.
  let typing = $state<{ text: string; counts: number } | null>(null)
  const isTyping = $derived(typing?.counts === value)
  let before = 0

  /** An empty or impossible number is not taken over: the one from before the typing stays. */
  function type(event: Event & { currentTarget: HTMLInputElement }) {
    if (!isTyping) before = value
    const typed = event.currentTarget.valueAsNumber
    const counts = Number.isInteger(typed) && typed > 0 ? typed : before
    typing = { text: event.currentTarget.value, counts }
    value = counts
  }

  /** Show the number that counts again. An impossible one can leave the browser's box unchanged, so write it. */
  function stopTyping(event: Event & { currentTarget: HTMLInputElement }) {
    typing = null
    event.currentTarget.value = String(value)
  }
</script>

<select {id} class="input" value={value > 0 ? 'on' : 'off'} onchange={choose}>
  <option value="off">{offLabel}</option>
  <option value="on">{onLabel}</option>
</select>
{#if value > 0}
  <div class="mt-2 flex min-w-0 items-center gap-2">
    <input id={`${id}-number`} class="input min-w-0 flex-1" type="number" inputmode="numeric" min="1" step="1" aria-label={numberLabel}
      value={isTyping ? typing?.text : value} oninput={type} onchange={stopTyping} onblur={stopTyping} />
    <span class="flex-none text-sm text-ink-3">{unit}</span>
  </div>
{/if}
