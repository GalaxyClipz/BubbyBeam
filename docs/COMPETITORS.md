# Competitor Feature Matrix

Sources: vendor documentation and support pages (MadMapper docs/features page, Resolume support articles 52/54,
HeavyM product pages), read 2026-11-29. Vendor pages are marketing in part and some Resolume articles are older;
nothing below was tested hands-on. "BubbyBeam plan" = what we will build (original implementation, no copied UI/code/assets).

| Capability | MadMapper | Resolume Arena | HeavyM | BubbyBeam now | BubbyBeam plan |
|---|---|---|---|---|---|
| Quad / triangle / circle / freeform surfaces | Yes (quads, triangles, circles, mesh, lines) | Slices + poly slices | Drawing tools | Masks only (rect/oval/poly/freehand) | **M3**: quad, triangle, circle, freeform surfaces |
| Masks | Bezier masks, several per surface | Output masks, slice input masks | Yes | **Yes** (4 shapes, feather, smoothing, groups) | Add Bezier masks (M3) |
| Corner pin / perspective | Yes | Perspective on 4 corners | Yes | No | **M3** (homography, handles) |
| Mesh warp | Grid mesh, Bezier mesh | Linear on poly slices; Bezier on regular | "Warping tools" | No | **M3** grid mesh, Bezier later |
| Soft-edge blending (multi-projector) | Yes | Per-slice, 3 params | Edge-blending | Feathered masks only | M6 (needs 2+ projectors to verify) |
| Multiple outputs | Yes | Advanced Output | Yes | 1 projector | M3 data model allows N; UI later |
| Image / video playback | Yes | Core feature (clips, layers) | Yes | No | **M3b** images, GIF, MP4/WebM (Media Foundation, HW decode) |
| Live window / app capture | Spout/Syphon/NDI in | Spout/NDI in, capture | — | No | **M3b** Windows.Graphics.Capture per window |
| Spout / NDI | Spout, Syphon, NDI | Spout, Syphon, NDI in/out | — | No | Optional (M7+): Spout in via SDK; NDI needs NDI runtime licence |
| MIDI / OSC | Yes (MIDI auto-detect, OSC API) | Yes | MIDI/OSC/DMX | No | Optional later: OSC first (no hardware), MIDI via Windows MIDI API |
| DMX / Art-Net | Art-Net 4, sACN | Yes (Arena) | DMX | No | Out of scope (lighting hardware) unless requested |
| Effects / shaders / generative | Yes (materials) | Large effect library | Ready-made effects | No | M5: generative wall materials; small effect set |
| Audio reactive | Yes | Yes | Sound-reactivity module | No | Optional later (WASAPI loopback, low cost) |
| Timeline / cues / presets | Cues | Clips, decks, compositions | Sequences | Profiles only | M6: scenes/presets with transitions |
| Test patterns / calibration | Test patterns | Test card | — | "Which screen" identify | M3 grid/test patterns; M4 iPhone camera |
| Beginner workflow | Pro-oriented | Pro/VJ-oriented | Marketed as easiest | **Guided 6-step flow** | Keep: every new feature gets a simple path |
| Desktop stays live under masks | No (media player model) | No | No | **Yes — BubbyBeam's core idea** | Keep as default lightweight mode |

## Takeaways
- BubbyBeam's differentiator is the **live desktop with permanent cut-outs** — none of the three is built around that.
- Must-haves to be credible for mapping: surfaces + corner pin + mesh warp + media/window sources. These move ahead of
  the iPhone calibration (see revised milestones in ARCHITECTURE.md).
- Spout/NDI/MIDI/OSC/DMX are optional add-ons; they are documented, not promised.
