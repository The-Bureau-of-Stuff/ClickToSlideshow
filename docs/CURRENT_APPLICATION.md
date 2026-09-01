# Current Application

## Overview
Pre-implementation. No source code exists yet — `docs/clickto-slideshow-spec.md` and
`docs/clickto-slideshow-decisions.md` are the full design; this file will track what's
actually built as milestones (spec §6) land, starting with M0.

## Architecture
Not yet built. Planned: five projects in one MSIX package
(`ClickToSlideshow.Core`/`.Cli`/`.App`/`.ShellExtension`/`.Package`) — see the spec §3 and
CLAUDE.md's Build section for the layout.

## Key Files
None yet.

## External Dependencies
Planned (not yet added): `Microsoft.Graphics.Win2D` (frame compositing),
`DocumentFormat.OpenXml` (PPTX writer). See decisions.md for the full rationale.

## Known Issues / Constraints

- **M0 (Win2D feasibility spike) passed (2026-09-01).** Win2D `CanvasRenderTarget` →
  `MediaStreamSample` → `MediaTranscoder` → MP4 confirmed working, both unpackaged and via real
  MSIX activation — see `docs/clickto-slideshow-decisions.md`'s "Next step" entry for the
  implementation notes carried forward to M1. Spike code was thrown away per spec §6.
