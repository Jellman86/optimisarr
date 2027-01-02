<script lang="ts" module>
  export type SliderStop = { label: string; title?: string }
</script>

<script lang="ts">
  // A slider whose positions all have names, with each name under its own position. The names are
  // buttons, so a stop can be pressed as well as dragged to.
  let { id, label, stops, selected, valueText, describedby = undefined, onselect }: {
    id: string
    label: string
    stops: SliderStop[]
    selected: number
    /** What a screen reader says for the position the handle is at. */
    valueText: string
    describedby?: string
    onselect: (index: number) => void
  } = $props()
</script>

<div class="rounded-lg border border-line-soft bg-sunken px-1 py-2 sm:px-2" style:--stops={stops.length}>
  <!-- The browser keeps the whole handle inside the slider, so the slider reaches half a handle past the outer dots. -->
  <div class="mx-[calc(100%/(2*var(--stops))-var(--range-thumb)/2)]">
    <input {id} type="range" min="0" max={stops.length - 1} step="1" value={selected}
      class="range block h-11 w-full"
      aria-label={label} aria-valuetext={valueText} aria-describedby={describedby}
      oninput={(event) => onselect(Number(event.currentTarget.value))} />
  </div>
  <div class="grid grid-cols-[repeat(var(--stops),minmax(0,1fr))]">
    {#each stops as stop, index}
      <button type="button" class="flex min-h-16 min-w-0 flex-col items-center gap-2 rounded-md py-2 text-micro leading-4 transition-colors hover:bg-lit focus-ring sm:text-xs {selected === index ? 'text-accent' : 'text-ink-3'}"
        title={stop.title} aria-pressed={selected === index} onclick={() => onselect(index)}>
        <span class="h-1.5 w-1.5 rounded-full {selected === index ? 'bg-accent' : 'bg-line'}" aria-hidden="true"></span>
        <span class="max-w-full break-words hyphens-auto [hyphenate-limit-chars:8] text-center font-medium">{stop.label}</span>
      </button>
    {/each}
  </div>
</div>
