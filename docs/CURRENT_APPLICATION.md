# Current Application

## Overview
M1 (core render engine, `ClickToSlideshow.Cli`) and M2 (WinUI 3 editor shell,
`ClickToSlideshow.App`) are both built and verified — see `docs/clickto-slideshow-spec.md` and
`docs/clickto-slideshow-decisions.md` for the full design. M3 (fullscreen playback) has not
started; M2 deliberately ships with no Play/Save UI (see Known Issues).

## Architecture
Three of five planned projects exist: `ClickToSlideshow.Core` (timeline model, frame composer,
transitions, MP4 renderer, audio muxer), `ClickToSlideshow.Cli` (headless render, no UI), and
`ClickToSlideshow.App` (WinUI 3 editor shell — slide grid, audio strip, runtime bar, options
expander), plus `ClickToSlideshow.Core.Tests` and `ClickToSlideshow.App.Tests` (xunit).
`.ShellExtension`/`.Package` are not started — see the spec §3 and CLAUDE.md's Build section for
the full planned layout. `.App` is ported from `Img2PDF.App`'s `MainWindow`/`MainViewModel`
(CommunityToolkit.Mvvm, unpackaged `WindowsPackageType=None`, same `WindowsAppSDKSelfContained=false`
pairing as `.Cli`/M0), with Slide/AudioTrack-specific pieces (duration badges, transition
glyphs, the audio strip, the runtime bar) added on top.

## Key Files
- `src/ClickToSlideshow.Core/Rendering/FrameComposer.cs` — pure per-frame render function
  shared by export and (future) preview.
- `src/ClickToSlideshow.Core/Rendering/Transitions/` — `Cut`/`Crossfade`/`FadeThroughBlack`/
  `Push{Left,Right,Up,Down}`, all pixel-verified against synthetic test images.
- `src/ClickToSlideshow.Core/Imaging/SlideImageLoader.cs` — full decode for the renderer;
  deliberately bypasses Win2D/WIC's own EXIF auto-rotation (see Known Issues) so
  `Slide.RotationDegrees` stays the single source of truth for rotation.
- `src/ClickToSlideshow.Core/Imaging/SlideImageInspector.cs` — lightweight header-only
  inspection and thumbnail extraction for the grid (embedded-thumbnail-first, falling back to a
  scaled decode), ported from `Img2PDF.Core`'s `ImageInspector`.
- `src/ClickToSlideshow.Core/Video/Mp4VideoRenderer.cs` — Win2D → `MediaStreamSource` →
  `MediaTranscoder`, the M0-proven pipeline promoted to production code.
- `src/ClickToSlideshow.Core/Audio/MediaCompositionAudioMuxer.cs` — second-pass audio mux
  (Loop/Trim/FitSlides per spec §4.2); fade-out over the final 2s is not implemented yet.
- `src/ClickToSlideshow.Cli/Program.cs` — CLI entry point (`--list`/`--audio`/`--output`/etc.).
- `src/ClickToSlideshow.App/ViewModels/MainViewModel.cs` — grid/audio-strip state: load (folder
  path or `--list`/`--skipped`), sort, drag-reorder, rotate, remove, undo (20-deep), audio-track
  management, and the project-settings proxies (default duration, transition, resolution, fit,
  background colour, `AudioMatch`) that drive the runtime bar.
- `src/ClickToSlideshow.App/ViewModels/SlideItem.cs` — wraps one `Slide`; domain fields
  (duration/rotation/transition override) write through to the underlying `Slide`, UI-only
  fields (thumbnail, loading/error state, selection) stay local.
- `src/ClickToSlideshow.App/MainWindow.xaml(.cs)` — the single editor window: toolbar, options
  expander, slide `GridView`, audio strip, runtime bar, preview overlay.
- `src/ClickToSlideshow.App/App.xaml.cs` — unpackaged launch: `--list`/`--skipped` (the future
  M6 shell-extension contract) or a positional folder path (this milestone's actual dev-launch
  path, since no shell extension exists yet).

## External Dependencies
`Microsoft.Graphics.Win2D` 1.2.0 (frame compositing), `Microsoft.WindowsAppSDK` 2.3.1 (pinned —
see Known Issues), `CommunityToolkit.Mvvm` 8.4.2 (`.App` only — `ObservableObject`/
`[ObservableProperty]`, no `RelayCommand`/DI container, matching `Img2PDF.App`'s usage).
`DocumentFormat.OpenXml` (PPTX writer) not yet added, waiting for M5.

## Known Issues / Constraints

- **M0 (Win2D feasibility spike) passed (2026-09-01).** Win2D `CanvasRenderTarget` →
  `MediaStreamSample` → `MediaTranscoder` → MP4 confirmed working, both unpackaged and via real
  MSIX activation — see `docs/clickto-slideshow-decisions.md`'s "Next step" entry for the
  implementation notes carried forward to M1. Spike code was thrown away per spec §6.
- **M1 (core render engine) built and fully verified (2026-09-02).** All transition kinds
  (Cut/Crossfade/FadeThroughBlack/all four Push directions), UHD2160p, FitMode.Fill,
  audio muxing (both Loop-to-fill and Trim/truncate paths), EXIF-rotated photos, and
  performance/memory at 200-photo scale were each confirmed against actual render output
  (pixel-sampled or measured), not just `dotnet build`/`dotnet test` passing.
- **Win2D/WIC auto-apply EXIF orientation on decode — the opposite of what
  `SlideImageLoader.cs`'s original doc comment assumed.** Both `CanvasBitmap.LoadAsync` and
  `BitmapDecoder.GetSoftwareBitmapAsync()`'s default `ExifOrientationMode` silently pre-rotate
  pixel data to match the file's EXIF tag. Combined with the pipeline's own explicit
  `Slide.RotationDegrees` transform (detected separately via
  `SlideImageLoader.DetectExifRotationDegreesAsync` and applied by `FrameComposer`), this
  double-rotated every EXIF-tagged photo — confirmed by rendering a 90°-tagged synthetic test
  image and finding the output content rotated 180° net, not 90°. Fixed by decoding through
  `GetSoftwareBitmapAsync(..., ExifOrientationMode.IgnoreExifOrientation, ...)` in
  `SlideImageLoader.LoadBitmapAsync`, forced to `Bgra8`/`Premultiplied` for Win2D interop.
  Regression-covered by `SlideImageLoaderTests.LoadBitmapAsync_ExifTaggedPortraitPhoto_ReturnsRawUnrotatedDimensions`
  (confirmed to fail against the old code before the fix, via `git stash`). All 12 prior unit
  tests never exercised this path (none decode a real file), matching the earlier semaphore-
  deadlock lesson: `dotnet test` passing is necessary but not sufficient for this pipeline —
  render real output and inspect it.
- Not yet exercised even after the M1 pass: `MediaComposition`'s audio fade-out (explicitly
  unimplemented, flagged in `MediaCompositionAudioMuxer.cs`'s own doc comment); a real
  phone-camera photo with genuine (non-synthetic) EXIF data; multi-track audio playlists.
- **M2 (WinUI 3 editor shell) built and verified (2026-09-02).** Folder-path launch and
  `--list`/`--skipped` launch, thumbnail loading, the slide grid (numbering, duration badges,
  transition glyphs, drag-reorder), the audio strip, the runtime bar's proportional widths, the
  `AudioMatch` control, and the skipped-files banner were each confirmed against the actual
  running window, not just `dotnet build`/`dotnet test` passing. Two deliberate scope cuts, both
  user-confirmed:
  - **No Play/Save UI in M2.** Play is M3, Save (MP4/PPTX/JSON) is M4 — each independently
    runnable per spec §6. `MainViewModel` has no `SaveAsync`; that lands with M4's save-progress
    UI (reusing `Img2PDF.App`'s existing pattern, per the decisions doc's reuse table).
  - **Audio strip supports only natively-handled formats** (`.mp3`/`.wav`/`.flac`, matching what
    `MediaCompositionAudioMuxer` already consumes). `.m4a`/`.aac`/`.wma`/`.ogg`/`.opus` need a
    `MediaTranscoder` import pass that doesn't exist in Core yet — files with those extensions
    are silently not picked up by a folder load (same as any other unsupported extension).
  - Also out of scope for this pass, for the same reason RAW is excluded from
    `MainViewModel.SupportedImageExtensions` (§5's thumbnail-concurrency policy is per-format,
    not yet built): RAW image extensions. HEIC/HEIF/WEBP/AVIF *are* included in the supported
    list — their codec-missing path is exercised by the ported `CodecFixLinks`/
    `DescribeLoadError` machinery, so pre-filtering them would have made that machinery dead
    code rather than actually covering the case spec §4.4 describes.
  - **Interactive behaviour was not click-tested.** Verification confirmed static load/render
    results (screenshots after launch) for the items listed above. Drag-reorder, the
    rotate/remove/undo buttons, the sort menu, options-expander writes (`NumberBox`/`ComboBox`/
    `ColorPicker`), keyboard shortcuts, and the preview overlay were code-reviewed against the
    proven `Img2PDF.App` pattern but not exercised by hand.
