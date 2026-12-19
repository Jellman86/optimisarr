<script lang="ts">
  // The film itself behind the card that is working on it: a still from the tenth of the film the
  // job has reached, faded under the card's own colour, giving way to the next as the job moves on.
  // It helps a reader recognise the title and nothing more: it says nothing the card does not, it
  // sits behind a tint strong enough to keep every word readable over any picture, and a title with
  // no stills shows its blurred artwork, or a plain card.
  import { untrack } from 'svelte'
  import { fade } from 'svelte/transition'
  import { filmStill } from '../film-still'
  import { motionMs } from '../motion'

  let { mediaFileId, mediaKind, progress }: {
    mediaFileId: number
    mediaKind?: string | null
    /** How far through the film the job is, 0 to 1. */
    progress: number
  } = $props()

  type Picture = { src: string; blurred: boolean }
  let shown = $state<Picture | null>(null)
  let still = $derived(filmStill({ mediaFileId, mediaKind, progress }))
  let title = $derived(`/api/media/${mediaFileId}/`)

  // The next picture is loaded before the last one leaves, so the card never flashes empty. This
  // reads only the two addresses above: every refresh hands down a new job object, and reading the
  // props here would ask again for a picture already known to be missing.
  $effect(() => {
    let wanted = true
    const load = (picture: Picture, otherwise?: () => void) => {
      const image = new Image()
      image.onload = () => { if (wanted) shown = picture }
      image.onerror = () => { if (wanted) otherwise?.() }
      image.src = picture.src
    }
    const here = title
    const useArtwork = () => {
      // One missing still keeps the last one; only a title with nothing to show falls back.
      if (!untrack(() => shown)?.src.startsWith(here)) load({ src: `${here}thumbnail`, blurred: true }, () => { shown = null })
    }
    if (still) load({ src: still, blurred: false }, useArtwork)
    else useArtwork()
    return () => { wanted = false }
  })
</script>

{#if shown}
  <div class="film-backdrop" aria-hidden="true" data-film-backdrop>
    {#key shown.src}
      <img src={shown.src} alt="" class:film-artwork={shown.blurred}
        in:fade={{ duration: motionMs('scene') }} out:fade={{ duration: motionMs('scene') }} />
    {/key}
  </div>
{/if}
