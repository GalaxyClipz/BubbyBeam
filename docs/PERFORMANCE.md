# Performance Report (v0.7.0)

## Milestone 6 — optimisation (measured 2026-11-30, same PC, now with the Anker Capsule 3 projector attached, 1280×768)

`tools/Measure-Performance.ps1 -WithStudio` (new): Wall Illusion mode, brick wall, 2 framed pictures + a live clock,
1 cut-out, Release build, fresh data folder (= first run, empty shader cache).

| Scenario | v0.6.0 (before) | v0.7.0 (after) |
|---|---|---|
| Start to visible window, Wall Illusion profile | **8,456 ms** | **1,497 ms** |
| UI-thread CPU spent compiling the wall shader at start | 6.9 s | 0 (compiled in the background, cached on disk) |
| Wall shader compile, one material | 6,554 ms (all 7 materials in one shader) | 153–484 ms (one shader per material) |
| Wall shader bytecode | 217 KB | 20–44 KB |
| Second start (shader cache on disk) | 8.4 s again | wall at once (cache load < 5 ms, test-measured) |
| VRAM (dedicated), studio scene | 51.1 MB | 40.8 MB |
| CPU, editor in tray, studio scene incl. 1 fps clock | 0.19 % | 0.12 % |
| Working set / private, tray | 185 / 156 MB | 189 / 151 MB |

**Studio frame cost** (test `Studio_frame_cost_stays_well_inside_one_60_hz_frame`: wall + 6 framed pictures with shadows,
re-drawn 60×): median **0.63 ms**, p95 2.07 ms, max 4.46 ms on the CPU side incl. `Present`. Rendering is not a bottleneck on
this PC, so per-draw buffer re-use was **not** done (no measurable gain to win).

**Idle CPU after start** (no content, 6 cut-outs, editor open): one-time ≈ 1.1–1.7 s of CPU in the first seconds (.NET JIT,
WPF first layout), then **0–16 ms per 10 s**. Tray idle: **0 ms in 15 s**. The 0.27 % that one 20 s script sample showed
was that start-up tail, not a steady cost.

**ReadyToRun (rejected, measured):** published single-file exe with `PublishReadyToRun` started 60–80 ms sooner
(1,068 vs 1,143 ms; 860 vs 919 ms) but was **72 MB bigger** (292.6 vs 220.3 MB) and used ~17 MB more RAM. Not worth it.

**5-minute soak** (studio scene, tray, Release, sampled every 30 s after 20 s warm-up):

| t | 0 s | 60 s | 120 s | 180 s | 240 s | 300 s |
|---|---|---|---|---|---|---|
| Private MB | 132.7 | 130.6 | 129.8 | 131.1 | 131.1 | 131.1 |
| Handles | 914 | 900 | 888 | 888 | 886 | 888 |
| Threads | 48 | 40 | 37 | 37 | 37 | 38 |

No growth. CPU 3.8 s over 300 s = **0.16 % of all cores** (the live clock redraws once a second). Exit clean, run marker removed.

### What changed
- **Shader cache:** compiled shader bytecode stored in `%LocalAppData%\BubbyBeam\cache\shaders` keyed by a hash of
  source + entry + profile + flags + compiler version; damaged files are detected (DXBC header) and recompiled.
- **One wall shader per material** (the material is a compile-time constant) — 13–40× faster to compile, smaller and
  branch-free on the GPU.
- **Never blocks:** the first use of a material draws the flat wall colour for a moment while it compiles on a worker
  thread, then the window redraws itself. Opening Wall Illusion Studio pre-compiles all 7 materials in the background.
- **Quality presets** (Settings › Quality): Light (15 fps, half-size wall texture), **Balanced (default, 30 fps, wall
  texture capped at 1920×1200 — a 4K projector uses 8 MB instead of 33 MB)**, High (60 fps, native wall).
- **Adaptive quality:** while videos/GIFs/live windows play, the frame cost (decode copy + draw) is measured; if it uses
  more than 60 % of the frame interval for a second, the frame rate steps down (60→30→20→15→10); after 5 good seconds it
  steps back up, never above the preset. Tested with a simulated slow GPU (40 ms/frame → 20 fps → back to 30).

---

# Earlier report (v0.4.0)

Measured 2026-11-29 with `tools/Measure-Performance.ps1` (Release build), on the target PC:
Intel Core i3-10105F, NVIDIA GeForce GTX 1650 SUPER, 32 GB, Windows 11, one 1280×768 display.
Setup: 6 cut-outs (incl. 3 soft-edged, 2 smoothed), projection on.

| Scenario | CPU (all cores) | Working set | Private | Handles | GDI / USER | VRAM (dedicated) | GPU 3D |
|---|---|---|---|---|---|---|---|
| Editor open (Home), projecting, 30 s | < 0.01 % | 144.7 MB | 92.9 MB | 654 | 46 / 41 | 15.7 MB | 0 % |
| Editor closed to tray, projecting, 30 s | < 0.01 % | 145.1 MB | 92.8 MB | 652 | 46 / 41 | 15.7 MB | 0 % |
| Desktop Mapping page, live preview on (1 fps), 30 s | 0.39 % | 164 → 166 MB | — | — | — | — | — |
| Desktop Mapping page, live preview off, 20 s | < 0.01 % | — | — | — | — | — | — |

### With GPU content (v0.3.0, `-WithContent`: 4 surfaces — perspective grid, circle, mesh-bent bars, triangle — + 1 cut-out)

| Scenario | CPU | Working set | Private | Handles | GDI/USER | Threads | VRAM | GPU 3D |
|---|---|---|---|---|---|---|---|---|
| Editor open, 30 s | 0.01 % | 187.4 MB | 165.1 MB | 807 | 49 / 45 | 36 | 46.2 MB | 0 % |
| Tray, 30 s | < 0.01 % | 187.4 MB | 165.0 MB | 803 | 49 / 44 | 33 | 46.2 MB | 0 % |
| Startup to window | 1.33 s | | | | | | | |

GPU render (tests): 16 surfaces incl. meshes and shaped masks re-rendered in well under one 60 Hz frame
(test asserts median < 16 ms); a 4-colour pattern frame 34–41 ms on first render (includes creating the pattern texture).
The D3D11 device and driver add ≈ 70 MB private memory and ≈ 18 threads, and exist only while content is visible.

### Animated / live content (v0.4.0)

| Scenario (Release, editor in tray, projection on) | CPU (all 8 threads) | CPU (one core) | GPU | VRAM | Delivered fps |
|---|---|---|---|---|---|
| 1080p30 H.264 video (8 Mbit/s) | 0.59 % | 4.7 % | video-decode engine 5.0 %, 3D 0.28 % | 111.6 MB | **29.1** of 30 |
| Small video + GIF (`-WithMedia`) | 0.05–0.10 % | — | 3D 0.11 % | 34.7 MB | — |
| 6 live sources at once (2 windows, MP4, WebM, 2 GIFs), test | — | — | — | — | composited 23.6/s (renders only when something changed), each render 0.4 ms |
| 90 s soak: video + GIF + changing live window | private 150 → 148 MB, handles 1389 → 1377 | | | | 1,920 renders |

Before the frame pacer the same video reached only ~21–24 fps (Windows' 15.6 ms timer steps); found by measuring
frames actually shown, fixed with a high-resolution waitable timer.

"< 0.01 %" = the process used less than 0.01 % of total CPU time in the window (the counter rounded to 0.00).

| Other | Result |
|---|---|
| Start to visible window (Release) | 1.70 s (single run) |
| Start to ready, `--tray`, 10 cycles (Debug, test run) | see test log; all < 2 s |
| Overlay rebuild + render, 50 cut-outs | median 2.10 ms, p95 3.98 ms |
| Live drag: 20 edits in one frame | coalesced into ≤ 3 overlay redraws |
| Exit (`--shutdown` → process gone) | ≈ 0.45 s |

## Why idle is ~0

- Desktop Mapping has no render loop and no timers. The overlay is retained WPF geometry; Windows composes it.
  It is redrawn only when cut-outs change (verified by test: redraw counter unchanged while idle).
- Top-most is re-asserted only on a foreground-window change event (`SetWinEventHook`), not by polling.
- The editor's live preview (screen thumbnail, ≤ 640 px wide, reused buffers) runs only while the Desktop Mapping
  page is visible and the window is not minimised/hidden.
- Display changes are event-driven (`SystemEvents.DisplaySettingsChanged`, debounced 600 ms).

## Notes (from v0.4.0; M6 status in the table above)

- Working set (~145 MB) is mostly the WPF + WinForms runtime and cached editor pages. Closing the editor to the tray
  hides it instead of destroying it; destroying it would return some memory at the cost of slower re-open.
- Not measured yet: a real 1080p/4K projector (layered-window updates scale with pixel count; still only on edit),
  long soak (> 1 h), borderless-game frame-time impact.
