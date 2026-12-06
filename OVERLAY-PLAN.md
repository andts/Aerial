# Plan: On-Screen Overlays (Clock, Location Captions, Text, Images)

Status: **implemented** on `claude/overlays` (phases 1–5). Phase 6 (sunrise/sunset times) was
dropped and is not planned.

This plan ports the "Text" feature of [OrangeJedi/Aerial](https://github.com/OrangeJedi/Aerial)
(`web/screensaver.js`, `web/config.js`, `app.js`) to this WPF screensaver. OrangeJedi's version
is HTML/CSS inside Electron, so it is a port of behaviour, not of code.

## What OrangeJedi does, and what we keep

| OrangeJedi | Here |
| --- | --- |
| 9 anchors (corners, edge centres, centre) plus a "random" slot that jumps to an empty anchor every N seconds (default 30) | Kept. The random slot also jumps on every new video, which is what Mac Aerial does. The interval defaults to 0 (only on a new video). |
| Up to 4 lines per anchor | Kept. |
| Line types: `none`, `text`, `time` (moment.js format), `information` (label / name / points of interest), `astronomy`, `image`, `html` | `None`, `Text`, `Clock` (.NET date/time format string), `VideoName`, `Location` (points of interest captions, falling back to the name), `Image`. **Dropped:** `html` (browser-only) and `astronomy` (phase 6). |
| Global font, size (in `vw`), colour; per-line font/size/colour override | Kept. Size is in "pixels on a 1080-pixel-tall screen" and scales with the surface height, so it looks the same at every resolution and DPI. |
| Per-line custom CSS, per-line max width | **Dropped.** CSS has no WPF equivalent; every anchor is capped at half the surface width. |
| Per-line "only on screen N" | Kept. Screens are numbered in `Screen.AllScreens` order; the settings list names each one with its resolution and position. |
| Text shadow | Kept, as an offset copy of the text rather than `DropShadowEffect` (effects are expensive under the software-rendering setting). |
| Captions switch ~1/3 into a crossfade, timed with `setTimeout` chains | Captions switch when the crossfade *starts* and are driven by the playing element's own `Position`, so buffering, stalls and sleep/resume cannot desynchronise them. Captions fade in when they change. |

## Defaults (Mac Aerial)

Overlays are **on by default** with Mac Aerial's defaults (`PrefsInfo.swift` in JohnCoates/Aerial):

- **Clock**, bottom-left, size 50, with seconds (the Windows long-time format, `T`).
- **Location** (points of interest captions), size 28, in the random slot, moving to a new free
  corner or edge with every video.
- Font `Segoe UI Semibold` (the closest stock match to Mac's Helvetica Neue Medium), white.

An install with no `Overlay` registry value gets these defaults, so upgrading turns overlays on.
Unchecking "Show text over the video" turns them off.

## Phases

### 1. Data and plumbing
- `Asset.pointsOfInterest` (`Dictionary<string,string>`, seconds → caption). All 114 bundled
  videos carry it; it was being dropped on deserialisation.
- `VideoSurface` tracks the asset on screen (`currentAsset`, `pendingAsset`) separately from
  `PlaybackController.Current`, because the controller has already moved on to the *preloaded*
  clip during a crossfade.
- It hands the overlay the asset on `MediaOpened` and when a crossfade starts, clears it on a
  failure, and gives it the displayed clip's playback position.

### 2. The overlay (`OverlayLayer.cs`, WPF, built in code)
- Ten `StackPanel`s (nine anchors plus the random slot) in one `Grid`, above the players and below
  the error panel and window chrome. The window stays non-layered.
- One `DispatcherTimer` (250 ms) drives clocks and captions; text is only reassigned when it changes.
- Font sizes and margins recompute on `SizeChanged`.
- No overlay in the `/p` Control Panel preview or the settings dialog preview.

### 3. Settings storage (`Overlay.cs`, `RegSettings.cs`)
- The whole configuration is one JSON string in `HKCU\SOFTWARE\AerialScreenSaver\Overlay`,
  (de)serialised with `JavaScriptSerializer`. No new dependency, no settings-version bump.
- Missing, empty or unreadable → defaults; parsed values are normalised (every anchor present with
  exactly four lines, sizes clamped). Enums are stored as numbers, so **only ever append to
  `OverlayPosition` and `OverlayLineType`**.
- The model and all timing/formatting logic are free of WPF types and covered by `tools/verify`.

### 4. Settings UI (`OverlaySettingsPanel.cs`, WinForms, built in code)
- New **Overlays** tab: on/off, default font and colour (the standard font dialog), a 3×3 anchor
  picker plus "Random", the random slot's interval, and four rows for the selected anchor: type,
  value (text, clock format or image path, with a browse button), font override or image height,
  and which screen.
- The dialog grew from 434×419 to 594×519 (at 96 DPI) to fit it. The other tabs use the space:
  a wider video tree, full-width source and quality fields, and cache buttons on the right edge.
- The tab is added in `Load` and scaled by the dialog's actual scale factor (the tab control's
  width against its design width). WinForms' per-monitor DPI pass happens before that and does not
  reach controls added in code, whether they are added before or after it. Fonts on the tab are
  inherited or rebuilt from the inherited font in `OnFontChanged`, because an explicitly set
  `Font` is not DPI-scaled.

### 5. Multi-monitor and the random slot
- Each screensaver window gets its 1-based screen number for the per-line screen filter.
- In "span across all screens" mode the overlay is confined to the **primary monitor's** area
  inside the spanned window, so the clock does not land across a bezel. Lines limited to a screen
  show there only if that screen is the primary.
- "Main screen only" black filler windows show no overlay.

### 6. Sunrise/sunset times — dropped

## Verification

- `tools/verify/OverlayTests.cs`: 14 tests covering caption timing, fallbacks, clock formats,
  defaults, JSON round-trip and normalisation, per-screen filtering, the random slot, and that
  every bundled video carries captions. They do not touch the registry.
- Run by hand on Windows 11 (`/w` and `/c`): defaults render; captions and the random slot follow
  a skip (hard cut) and a natural crossfade; the settings dialog lays out correctly at 150%.
- **Not yet checked by hand:** `/s` across several monitors, "span across all screens" (overlay on
  the primary monitor), per-screen lines, image lines, and saving from the Overlays tab.

## Possible follow-ups
- Show the overlay over the settings dialog's live preview.
- Per-anchor max width.
