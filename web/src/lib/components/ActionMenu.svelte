<script lang="ts">
  // A small "more actions" menu for the secondary and destructive actions of a card, so the card
  // shows one primary button and the rest stay one click away instead of competing with it.
  // Keyboard: Escape closes and returns focus, arrows move between items, Tab leaves and closes.
  import Icon from './Icon.svelte'

  export type ActionMenuItem = {
    label: string
    icon?: string
    onSelect: () => void
    danger?: boolean
    disabled?: boolean
    /** What choosing it does, shown under the label so it reads the same on touch as on hover. */
    description?: string
  }

  let {
    label,
    items,
    disabled = false,
    text = '',
    icon = 'more',
  }: {
    label: string
    items: ActionMenuItem[]
    disabled?: boolean
    /** Shown on the button itself, for a menu that is one action with choices rather than "more". */
    text?: string
    icon?: string
  } = $props()

  let open = $state(false)
  let root: HTMLDivElement | undefined = $state()
  let trigger: HTMLButtonElement | undefined = $state()
  let itemButtons: HTMLButtonElement[] = $state([])
  const menuId = $props.id()

  function close(restoreFocus = false) {
    open = false
    if (restoreFocus) trigger?.focus()
  }

  function toggle() {
    open = !open
    if (open) queueMicrotask(() => focusItem(1))
  }

  // Move focus to the next enabled item in `direction`, wrapping; from nowhere, land on the first
  // (or last) one.
  function focusItem(direction: 1 | -1) {
    const enabled = itemButtons.filter((button) => button && !button.disabled)
    if (enabled.length === 0) return
    const current = enabled.indexOf(document.activeElement as HTMLButtonElement)
    const next = current === -1
      ? (direction === 1 ? 0 : enabled.length - 1)
      : (current + direction + enabled.length) % enabled.length
    enabled[next]?.focus()
  }

  function onMenuKeydown(event: KeyboardEvent) {
    if (event.key === 'Escape') {
      event.preventDefault()
      close(true)
    } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault()
      focusItem(event.key === 'ArrowDown' ? 1 : -1)
    } else if (event.key === 'Tab') {
      close()
    }
  }

  function onTriggerKeydown(event: KeyboardEvent) {
    if (open && event.key === 'Escape') {
      event.preventDefault()
      close(true)
    }
  }

  function onDocumentPointerDown(event: PointerEvent) {
    if (open && root && !root.contains(event.target as Node)) close()
  }
</script>

<svelte:document onpointerdown={onDocumentPointerDown} />

<div class="relative flex-shrink-0" bind:this={root}>
  <button
    type="button"
    class="btn {text ? '' : 'btn-icon'}"
    aria-haspopup="menu"
    aria-expanded={open}
    aria-label={label}
    title={text ? undefined : label}
    {disabled}
    bind:this={trigger}
    onclick={toggle}
    onkeydown={onTriggerKeydown}
  >
    <Icon name={icon} class={text ? 'h-4 w-4' : 'h-5 w-5'} />{text}
  </button>
  {#if open}
    <div
      role="menu"
      tabindex="-1"
      aria-label={label}
      class="absolute right-0 z-20 mt-1 min-w-44 max-w-72 rounded-panel bg-panel p-1 shadow-[var(--lift-3)]"
      onkeydown={onMenuKeydown}
    >
      {#each items as item, index (item.label)}
        <button
          type="button"
          role="menuitem"
          class="hit-target flex w-full items-center gap-2 rounded-md px-3 py-2 text-left text-sm transition-colors focus-ring-inset disabled:pointer-events-none disabled:opacity-50 {item.danger
 ? 'text-bad hover:bg-bad-soft'
 : 'text-ink-2 hover:bg-raised'}"
          disabled={item.disabled}
          aria-labelledby={item.description ? `${menuId}-${index}-label` : undefined}
          aria-describedby={item.description ? `${menuId}-${index}-description` : undefined}
          bind:this={itemButtons[index]}
          onclick={() => {
            close()
            item.onSelect()
          }}
        >
          {#if item.icon}<Icon name={item.icon} class="h-4 w-4 {item.description ? 'self-start mt-0.5' : ''}" />{/if}
          {#if item.description}
            <span class="flex min-w-0 flex-col gap-0.5">
              <span id={`${menuId}-${index}-label`}>{item.label}</span>
              <span id={`${menuId}-${index}-description`} class="text-xs text-ink-3">{item.description}</span>
            </span>
          {:else}
            {item.label}
          {/if}
        </button>
      {/each}
    </div>
  {/if}
</div>
