<script lang="ts">
  import { tick } from 'svelte'
  import { i18n, AVAILABLE_LOCALES, t } from '../i18n/i18n.svelte'
  import { filterLocales } from '../i18n/locale-search'
  import Icon from './Icon.svelte'
  import LanguageFlag from './LanguageFlag.svelte'

  // `compact` draws the trigger as a globe alone, for a foot row of icon buttons; `opensUp`
  // forces the menu above the trigger, for a trigger that sits at the bottom of the window.
  let { compact = false, opensUp: forceUp = false }: { compact?: boolean; opensUp?: boolean } = $props()

  const MAX_MENU_HEIGHT = 420
  const listId = $props.id()

  let open = $state(false)
  let query = $state('')
  // Measured on open and resize unless the caller has fixed the direction.
  let measuredUp = $state(false)
  let opensUp = $derived(forceUp || measuredUp)
  let root: HTMLDivElement
  let trigger: HTMLButtonElement
  let menu = $state<HTMLDivElement>()
  let list = $state<HTMLDivElement>()
  let searchInput = $state<HTMLInputElement>()
  let menuLeft = $state(0)
  let menuMaxHeight = $state(MAX_MENU_HEIGHT)
  let positioned = $state(false)

  const selectedName = $derived(
    AVAILABLE_LOCALES.find((locale) => locale.code === i18n.locale)?.name ?? i18n.locale,
  )
  const filteredLocales = $derived(filterLocales(AVAILABLE_LOCALES, query))

  $effect(() => {
    if (!open) return

    function closeOnOutsidePointer(event: PointerEvent) {
      if (!root.contains(event.target as Node)) open = false
    }

    function closeOnEscape(event: KeyboardEvent) {
      if (event.isComposing || event.key !== 'Escape') return
      open = false
      trigger.focus()
    }

    function handleResize() {
      positionMenu(true)
    }

    // Kept in place for as long as it is open, not just measured once. The menu hangs from the
    // rail, and a rail still animating narrower after its collapse button carried a menu measured
    // mid-animation past the left edge of the window. Re-measuring each frame is cheap for a menu
    // that is open for a moment, and a no-op once nothing moves. Direction is locked until resize
    // so filtering fewer rows never flips the menu across the trigger mid-search.
    let frame = requestAnimationFrame(function follow() {
      if (positioned) positionMenu(false)
      frame = requestAnimationFrame(follow)
    })

    document.addEventListener('pointerdown', closeOnOutsidePointer)
    document.addEventListener('keydown', closeOnEscape)
    window.addEventListener('resize', handleResize)
    return () => {
      cancelAnimationFrame(frame)
      document.removeEventListener('pointerdown', closeOnOutsidePointer)
      document.removeEventListener('keydown', closeOnEscape)
      window.removeEventListener('resize', handleResize)
    }
  })

  function positionMenu(remeasureDirection: boolean) {
    if (!trigger || !menu) return
    const triggerRect = trigger.getBoundingClientRect()
    const spaceBelow = window.innerHeight - triggerRect.bottom
    const spaceAbove = triggerRect.top
    if (remeasureDirection) {
      const desired = Math.min(menu.scrollHeight, MAX_MENU_HEIGHT)
      measuredUp = spaceBelow < desired + 8 && spaceAbove > spaceBelow
    }
    menuMaxHeight = Math.max(0, Math.min(MAX_MENU_HEIGHT, (forceUp || measuredUp ? spaceAbove : spaceBelow) - 8))
    if (compact) {
      const width = menu.offsetWidth
      const left = Math.max(8, Math.min(triggerRect.left + (triggerRect.width - width) / 2, window.innerWidth - width - 8))
      menuLeft = left - root.getBoundingClientRect().left
    }
    positioned = true
  }

  async function toggle() {
    open = !open
    if (!open) return
    query = ''
    menuMaxHeight = MAX_MENU_HEIGHT
    positioned = false
    await tick()
    positionMenu(true)
    await tick()
    searchInput?.focus()
  }

  function selectLocale(code: string) {
    void i18n.set(code)
    open = false
    query = ''
    trigger.focus()
  }

  function focusOptionAt(index: number) {
    const target = filteredLocales[index]
    if (!target) return
    list?.querySelector<HTMLButtonElement>(`[data-locale="${target.code}"]`)?.focus()
  }

  function clearSearch() {
    query = ''
    searchInput?.focus()
  }

  function handleFocusOut(event: FocusEvent) {
    if (open && !root.contains(event.relatedTarget as Node | null)) open = false
  }

  function handleSearchKeydown(event: KeyboardEvent) {
    if (event.isComposing) return
    if (event.key === 'ArrowDown') {
      if (filteredLocales.length === 0) return
      event.preventDefault()
      focusOptionAt(0)
    } else if (event.key === 'ArrowUp') {
      if (filteredLocales.length === 0) return
      event.preventDefault()
      focusOptionAt(filteredLocales.length - 1)
    } else if (event.key === 'Home' && query.length === 0) {
      if (filteredLocales.length === 0) return
      event.preventDefault()
      focusOptionAt(0)
    } else if (event.key === 'End' && query.length === 0) {
      if (filteredLocales.length === 0) return
      event.preventDefault()
      focusOptionAt(filteredLocales.length - 1)
    } else if (event.key === 'Enter' && filteredLocales.length > 0) {
      event.preventDefault()
      selectLocale(filteredLocales[0].code)
    }
  }

  function moveFocus(event: KeyboardEvent, index: number) {
    if (event.key === 'ArrowDown') {
      event.preventDefault()
      focusOptionAt(Math.min(index + 1, filteredLocales.length - 1))
    } else if (event.key === 'ArrowUp') {
      event.preventDefault()
      if (index === 0) searchInput?.focus()
      else focusOptionAt(index - 1)
    } else if (event.key === 'Home') {
      event.preventDefault()
      focusOptionAt(0)
    } else if (event.key === 'End') {
      event.preventDefault()
      focusOptionAt(filteredLocales.length - 1)
    }
  }
</script>

<div class="relative flex items-center gap-2" bind:this={root} onfocusout={handleFocusOut}>
  {#if !compact}
    <svg class="h-4 w-4 flex-shrink-0 text-ink-4" fill="none" viewBox="0 0 24 24" stroke="currentColor" stroke-width="2" aria-hidden="true">
      <path stroke-linecap="round" stroke-linejoin="round" d="M12 3a9 9 0 100 18 9 9 0 000-18zM3.6 9h16.8M3.6 15h16.8M12 3a13 13 0 000 18M12 3a13 13 0 010 18" />
    </svg>
  {/if}
  <button
    bind:this={trigger}
    type="button"
    class={compact ? 'btn btn-ghost btn-icon' : 'input flex h-8 w-full items-center justify-between gap-2 py-0 text-left text-xs'}
    aria-label={compact ? `${i18n.m.language.label}: ${selectedName}` : i18n.m.language.label}
    title={compact ? selectedName : undefined}
    aria-haspopup="listbox"
    aria-expanded={open}
    aria-controls={open ? listId : undefined}
    onclick={toggle}
    onkeydown={(event) => {
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault()
        void toggle()
      }
    }}
  >
    {#if compact}
      <svg class="h-5 w-5" fill="none" viewBox="0 0 24 24" stroke="currentColor" stroke-width="2" aria-hidden="true">
        <path stroke-linecap="round" stroke-linejoin="round" d="M12 3a9 9 0 100 18 9 9 0 000-18zM3.6 9h16.8M3.6 15h16.8M12 3a13 13 0 000 18M12 3a13 13 0 010 18" />
      </svg>
    {:else}
      <span class="flex min-w-0 items-center gap-2">
        <LanguageFlag code={i18n.locale} />
        <span class="truncate">{selectedName}</span>
      </span>
      <svg class="h-3.5 w-3.5 shrink-0 text-ink-4 transition-transform" class:rotate-180={open} fill="none" viewBox="0 0 24 24" stroke="currentColor" stroke-width="2" aria-hidden="true">
        <path stroke-linecap="round" stroke-linejoin="round" d="M19 9l-7 7-7-7" />
      </svg>
    {/if}
  </button>

  {#if open}
    <div
      bind:this={menu}
      class="card absolute z-50 flex max-w-[calc(100vw-1rem)] flex-col overflow-hidden p-1 {compact ? 'w-56' : 'left-6 right-0 min-w-[14rem]'}"
      style:left={compact ? `${menuLeft}px` : undefined}
      style:max-height={`${menuMaxHeight}px`}
      style:visibility={positioned ? 'visible' : 'hidden'}
      class:bottom-full={opensUp}
      class:mb-1={opensUp}
      class:top-full={!opensUp}
      class:mt-1={!opensUp}
    >
      <div class="hairline-b mb-1 shrink-0 pb-1">
        <div class="relative">
          <Icon name="search" class="pointer-events-none absolute left-2 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-ink-4" />
          <input
            bind:this={searchInput}
            bind:value={query}
            type="text"
            role="searchbox"
            autocomplete="off"
            spellcheck="false"
            aria-label={i18n.m.language.search_placeholder}
            aria-controls={listId}
            placeholder={i18n.m.language.search_placeholder}
            class="h-8 w-full rounded-[10px] border-0 bg-transparent py-0 pl-7 text-xs text-ink outline-none placeholder:text-ink-4 focus-ring-inset {query ? 'pr-7' : 'pr-2'}"
            onkeydown={handleSearchKeydown}
          />
          {#if query}
            <button
              type="button"
              class="touch-area absolute right-1.5 top-1/2 flex h-5 w-5 -translate-y-1/2 items-center justify-center rounded text-ink-4 hover:bg-raised hover:text-ink focus-ring-inset"
              aria-label={i18n.m.language.clear_search}
              onclick={clearSearch}
            >
              <Icon name="x" class="h-3 w-3" />
            </button>
          {/if}
        </div>
      </div>

      <div
        bind:this={list}
        id={listId}
        role="listbox"
        aria-label={i18n.m.language.label}
        class="min-h-0 flex-1 overflow-y-auto"
      >
        {#each filteredLocales as locale, index (locale.code)}
          <button
            type="button"
            role="option"
            aria-selected={locale.code === i18n.locale}
            data-locale={locale.code}
            class="flex w-full items-center justify-between gap-2 whitespace-nowrap rounded-md px-2 py-1.5 text-left text-xs hover:bg-raised focus:bg-raised focus-ring-inset"
            class:text-accent={locale.code === i18n.locale}
            onclick={() => selectLocale(locale.code)}
            onkeydown={(event) => moveFocus(event, index)}
          >
            <span class="flex min-w-0 items-center gap-2">
              <LanguageFlag code={locale.code} />
              <span class="truncate">{locale.name}</span>
            </span>
            {#if locale.code === i18n.locale}
              <Icon name="check" class="h-3.5 w-3.5 shrink-0" />
            {/if}
          </button>
        {/each}
      </div>

      <p
        role="status"
        class={filteredLocales.length === 0 ? 'px-2 py-3 text-center text-xs text-ink-4' : 'sr-only'}
      >
        {filteredLocales.length === 0 ? t(i18n.m.language.no_matches, { query: query.trim() }) : ''}
      </p>
    </div>
  {/if}
</div>
