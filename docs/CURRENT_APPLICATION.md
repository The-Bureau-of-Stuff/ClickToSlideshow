# Current Application

## Overview
M1 (core render engine, `ClickToSlideshow.Cli`) is built and fully verified against real
render output — see `docs/clickto-slideshow-spec.md` and `docs/clickto-slideshow-decisions.md`
for the full design. M2 (WinUI 3 editor shell) has not started.

## Architecture
Two of five planned projects exist: `ClickToSlideshow.Core` (timeline model, frame composer,
transitions, MP4 renderer, audio muxer) and `ClickToSlideshow.Cli` (headless render, no UI),
plus `ClickToSlideshow.Core.Tests` (xunit). `.App`/`.ShellExtension`/`.Package` are not started
— see the spec §3 and CLAUDE.md's Build section for the full planned layout.

## Key Files
- `src/ClickToSlideshow.Core/Rendering/FrameComposer.cs` — pure per-frame render function
  shared by export and (future) preview.
- `src/ClickToSlideshow.Core/Rendering/Transitions/` — `Cut`/`Crossfade`/`FadeThroughBlack`/
  `Push{Left,Right,Up,Down}`, all pixel-verified against synthetic test images.
- `src/ClickToSlideshow.Core/Imaging/SlideImageLoader.cs` — decodes source images; deliberately
  bypasses Win2D/WIC's own EXIF auto-rotation (see Known Issues) so `Slide.RotationDegrees`
  stays the single source of truth for rotation.
- `src/ClickToSlideshow.Core/Video/Mp4VideoRenderer.cs` — Win2D → `MediaStreamSource` →
  `MediaTranscoder`, the M0-proven pipeline promoted to production code.
- `src/ClickToSlideshow.Core/Audio/MediaCompositionAudioMuxer.cs` — second-pass audio mux
  (Loop/Trim/FitSlides per spec §4.2); fade-out over the final 2s is not implemented yet.
- `src/ClickToSlideshow.Cli/Program.cs` — CLI entry point (`--list`/`--audio`/`--output`/etc.).

## External Dependencies
`Microsoft.Graphics.Win2D` 1.2.0 (frame compositing), `Microsoft.WindowsAppSDK` 2.3.1 (pinned —
see Known Issues). `DocumentFormat.OpenXml` (PPTX writer) not yet added, waiting for M5.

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
- Not yet exercised even after this pass: `MediaComposition`'s audio fade-out (explicitly
  unimplemented at M1, flagged in `MediaCompositionAudioMuxer.cs`'s own doc comment); a real
  phone-camera photo with genuine (non-synthetic) EXIF data; multi-track audio playlists.
