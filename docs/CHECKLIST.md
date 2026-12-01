# Development Checklist

Legend: ✅ done + tested · 🟡 partial · ⬜ not started. Updated 2026-11-29.

## Milestone 0 — Research & feasibility ✅
- ✅ Caveman skill loaded (communication style)
- ✅ Researched: layered-window per-pixel hit testing, DXGI flip/independent flip + MPO, iOS Safari secure-context
  + certificate trust, DisplayConfig APIs, DPI awareness
- ✅ Architecture + tradeoffs: [ARCHITECTURE.md](ARCHITECTURE.md)
- ✅ Test strategy: [TESTING.md](TESTING.md)

## Milestone 1 — Foundation ✅
- ✅ WPF app, futuristic HUD theme, 7-section navigation
- ✅ Monitor detection (friendly names, stable device paths, DPI, rotation, refresh)
- ✅ Projector selection + "which screen is which"
- ✅ Projection overlay window (separate from editor; survives editor close)
- ✅ Desktop passthrough (real desktop, no capture in output path)
- ✅ System tray (open / projection / emergency / pass-through / exit)
- ✅ Full shutdown, single instance, `--tray`, `--shutdown`
- ✅ Crash reports + rolling log, Diagnostics page
- 🟡 Optional launch at startup (HKCU Run, off by default) — implemented, not automated-tested (tests never touch the real Run key)

## Milestone 2 — Core masking ✅
- ✅ Rectangle, ellipse, polygon, freehand tools
- ✅ Multiple masks, move, resize, rotate, duplicate, delete, rename, lock, hide
- ✅ Feathering, corner smoothing, groups (Advanced)
- ✅ Undo/redo (200 steps), autosave, reset (remove all)
- ✅ Profiles: save/load/new/rename/duplicate/delete, atomic writes, backup, migration framework
- ✅ Click blocking inside masks (native), pass-through option, emergency bypass hotkey
- ✅ Display-relative geometry, display matching, geometry-change warning, disconnect/reconnect
- ✅ Beginner guided steps / Advanced mode
- ⬜ Optional pointer-boundary (cursor kept out of cut-outs) — deferred; needs care to never trap the cursor

## Added requirements (2026-11-29): live windows, media, 3D-style transforms
- ✅ Competitor matrix ([COMPETITORS.md](COMPETITORS.md)) · ✅ Architecture + revised milestones (ARCHITECTURE.md §8)

## Milestone 3a — Surfaces & GPU compositor ✅ (v0.3.0)
- ✅ Profile v2 model + v1→v2 migration · ✅ Homography + mesh math (unit tests) · ✅ D3D11/DComp click-through render window
- ✅ Rectangle/triangle/circle/free-shape surfaces · ✅ Corner pin (perspective) · ✅ Mesh warp (2×2…8×8) · ✅ Crop/rotate/scale/layer order/opacity
- ✅ Snapping + alignment guides · ✅ Test patterns (grid, checker, colour bars, four colours) · ✅ Picture import (copied to media folder)
- ✅ Multiple surfaces · ⬜ Multiple projector outputs (one output for now; model is per-display)
- ✅ Masks always above content (pixel + z-order tests) · ✅ GPU window only exists while content is visible
- 🟡 Detailed geometry editing (mask point add/remove/drag done)

## Milestone 3b — Animated & live sources ✅ (v0.4.0)
- ✅ GIF (composited once incl. disposal, capped at 96 MB, uploaded per frame) · ✅ Video via Media Foundation Media Engine
  (hardware decode verified on the GPU video engine): play/pause/loop/speed/seek/volume/mute/autoplay, timeline
- ✅ Window picker + Windows.Graphics.Capture · ✅ Resize / minimise / close / reopen-reconnect · ✅ Protected-window notice
- ✅ Self-exclusion (WDA_EXCLUDEFROMCAPTURE) · ✅ Limits (4 windows + 4 videos default) · ✅ Frame-rate cap 15/30/60
- ✅ All three content kinds on any surface with perspective/mesh/crop/shape · ✅ Replace content without rebuilding the surface
- ✅ Tests: on-screen pixels for GIF/MP4/WebM/live window, multi-source, reconnect, limits, leak cycles, 90 s soak, UI playback
- ⬜ Optional input forwarding to mirrored windows (display-only for now; see KNOWN_LIMITATIONS)

## Milestone 4 — iPhone calibration ✅ built · 🟡 not yet tried on a real iPhone (v0.5.0)
- ✅ Per-user local CA: ECDSA P-256, path length 0, critical Name Constraints (private IPv4 ranges + `bubbybeam.invalid`
  only), key DPAPI-encrypted; fresh 2-day server cert per session · ✅ Windows chain engine rejects it for 8.8.8.8 / real domains (tests)
- ✅ Kestrel HTTPS/WSS on one LAN address, only while the Calibration screen runs · ✅ Host + Origin checks, CSP with nonce, no-store
- ✅ QR pairing: 192-bit token in the URL fragment (never sent in clear), single claim, 10 min to claim, 30 min hard limit, resume key for Safari reconnects
- ✅ Setup page (one-time certificate steps, fingerprint) · ✅ Safari camera page (getUserMedia, JPEG frames on request, wake lock, reconnect)
- ✅ Projected checker patterns + inverses (exposure-proof) · ✅ Projector outline (Otsu, blob, line-fit corners, orientation)
- ✅ Objects in front of the wall (parallax / low contrast, 3 shifted patterns) · ✅ Phone-moved check
- ✅ Review: drag corners, re-check, tick suggestions → cut-outs (one undo step) · ✅ Geometry saved in the profile, pictures wiped
- ✅ Tests: CA constraints, server routes/headers, pairing, HTTP/2 WebSocket, stop closes ports, end-to-end simulated calibration, UI start/cancel
- 🟡 Real iPhone + real projector: **not performed** (no iPhone/projector in this test setup)

## Milestone 5 — Wall Illusion Studio ✅ (v0.6.0)
- ✅ Materials: plaster, paint, wallpaper, brick, wood, stone, concrete — procedural shaders, colour, pattern size; cached (rendered once per change)
- ✅ Light: direction, strength, warmth; bump shading + room fall-off · ✅ Soft drop shadows + contact shadow (AO) per frame, following the light
- ✅ Frames hosting any source (picture/GIF/video/live window/clock): wood, black, white, gold, metal, canvas, none; mat; glass sheen; depth → shadow length
- ✅ Decorations: live analogue clock, wooden shelf · ✅ Auto placement (free spot away from cut-outs, calibrated objects, other pictures; eye level)
- ✅ Hanging physics with Aether.Physics2D (MIT): swing + settle on a nail, Nudge; saved/undone straight
- ✅ Wall Illusion mode (wall fills the projector) · ✅ Hybrid (desktop + frames/shadows + optional wall tint) · ✅ Layer switches
- ✅ Masks always above · ✅ Tests: placement, physics, model, GPU pixels (incl. on the projector output), controller, UI
- 🟡 Editor preview shows pictures without frames (projector shows them) · ⬜ Photo-based material textures (optional CC0 download)

## Milestone 6 — Optimization and refinement ✅ (v0.7.0, numbers: [PERFORMANCE.md](PERFORMANCE.md))
- ✅ Profiling: new `-WithStudio` scenario; found an 8.5 s start-up (wall shader compiled on the UI thread)
- ✅ GPU: per-material wall shaders (6.5 s → 0.15–0.5 s compile, 5–10× smaller), disk shader cache, background compile
  with flat-colour placeholder, materials pre-compiled when Studio opens · VRAM 51 → 41 MB (studio scene)
- ✅ Memory: 5-minute studio soak (see PERFORMANCE.md) · ReadyToRun measured and rejected (+72 MB, −70 ms)
- ✅ Quality presets Light / Balanced (default) / High · ✅ Adaptive frame rate for animated content (tested)
- ✅ Interface: Home page no longer says Wall Illusion/Hybrid are "not built yet" (stale since v0.6.0) — they can be chosen there
- ✅ Accessibility: automated audit of every page (all interactive controls named + keyboard-focusable); 6 unnamed controls fixed
- ✅ Recovery: crash-loop guard (2 quick unclean exits → safe start without projection, with a Start button); `--safe`;
  clean exit on Windows sign-out/shutdown; settings-save errors reported instead of failing
- ✅ Diagnostics: shader cache, quality preset, adaptive frame rate, wall texture size
- ⬜ High-contrast theme check, Narrator walk-through by a person (not automated)
## Milestone 7 — Release verification ⬜ (portable zip exists; installer, soak, hardware checklist pending)
