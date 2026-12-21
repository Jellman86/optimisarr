# Pulse

![Pulse](../../web/public/favicon-192.png)

The nine coloured fins form a wave. In small icons, five wider fins keep the
silhouette readable. The sidebar and native notification areas show the mark
on a transparent background. Launchers and the Unraid listing use a dark tile.

The [renderer](../../web/src/lib/media-icons.ts) draws the active wave and
its resting pose. The browser stops painting when idle or out of view. With
reduced motion it loads still artwork instead. The tab never animates.

Run `npm run brand:assets -- --web-only` in `web/` to regenerate the stills and
favicons for Pulse, Green and Blue from the live renderer.

Run `npm run brand:assets` in `web/` with FFmpeg installed to rebuild the web
stills, touch and launcher icons, Windows ICO, native animation sheets and
README animations. Keep `web/public/favicon-192.png` at its published path.
Both Unraid templates and the repository profile use that file on `main`.

[Appearance settings](../setup/configuration.md#appearance) explain progress
colours, stage markers and colour-blind mode.
