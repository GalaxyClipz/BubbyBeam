# BubbyBeam — Architecture

Status: Milestone 0 decision record. Updated as implementation lands.

## 1. Constraints that drove the design

| Constraint | Finding | Consequence |
|---|---|---|
| Desktop must stay real, not a captured replay | A top-level layered window composited by DWM sits above normal desktop content without capturing it. | Output = transparent always-on-top overlay window on the projector display. No capture in the output path. |
| Masks must block clicks; everything else must pass through | User32 hit-tests per-pixel-alpha layered windows by pixel alpha: alpha 0 passes clicks through, non-zero alpha receives them. (MS Docs "Layered Windows", UpdateLayeredWindow.) | Black mask pixels block input natively. No hooks needed. `WS_EX_TRANSPARENT` toggles full pass-through (bypass hotkey / "don't block mouse" option). |
| Never trap the cursor | Cursor clipping (`ClipCursor`) is the only "trap" API. | Not used in M1–M2. Optional pointer-boundary feature is deferred and must always be released by the emergency hotkey. |
| Exclusive fullscreen games | Exclusive fullscreen owns the output; DWM composition (and therefore any overlay) is not shown. | Documented limitation. Recommend borderless fullscreen. No injection, no hooks into game processes. |
| Borderless fullscreen / independent flip | DWM may run a fullscreen flip-model swap chain in independent flip; when other content (our overlay) is on top it either goes back to composed flip, reverse-composes, or uses hardware overlay planes (MPO). (DirectX dev blog "DXGI flip model".) | Overlay still appears, but a game may lose a little latency/perf. Documented. Overlay re-asserts top-most on foreground change via `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` (event-driven, no polling). |
| Hardware video playback | Composed by DWM like any window; may use MPO planes. Our overlay is composed above. | Expected to work; listed in manual compatibility checklist (unverified until tested). |
| DPI / multi-monitor | Per-Monitor-V2 awareness gives physical pixel coordinates. | App manifest declares PerMonitorV2. Overlay placed with `SetWindowPos` in physical pixels. Masks stored normalized (0..1) to the display, rendered at the window's DIP size. |
| Display identity across reboots | GDI names (`\\.\DISPLAY2`) can change. `QueryDisplayConfig` + `DisplayConfigGetDeviceInfo` give monitor friendly name and a stable monitor device path. | Profiles store device path + friendly name + resolution. Matching: device path → friendly name → none (warn). Resolution/aspect change → "geometry may be off, review masks" warning. |
| iPhone Safari camera | `getUserMedia` needs a secure context. iOS Safari rejects untrusted self-signed certs outright (no click-through), so a LAN IP over HTTP or self-signed HTTPS does not work. A manually installed root CA must be enabled in Settings › General › About › Certificate Trust Settings (Apple support 102390). | M4 plan: BubbyBeam generates a per-install private root CA (name-constrained to private IP ranges), issues a short-lived server cert for the PC's LAN IP. One-time step: user installs the CA profile on the iPhone and enables full trust. The user is told exactly this before doing it. No cloud tunnel. |
| Camera transport | WebRTC needs an extra native stack in .NET (SIPSorcery etc). Calibration needs a few low-res frames per second, not low-latency video. | M4 plan: JPEG frames over a WSS WebSocket from Safari (canvas → `toBlob`), 640×480 default, adaptive 2–10 fps. Kestrel from the ASP.NET Core shared framework (ships with the SDK; no NuGet). Server only exists between "Calibrate" and confirm/cancel. |
| Target hardware: i3-10105F / GTX 1650 Super 4 GB | CPU is the weak part. | Default path does near-zero work while idle: masks are static geometry, drawn only when edited. No per-frame loop in Desktop Mapping mode. |

## 2. Technology choice

**C# / .NET 10, WPF** for the editor UI and the mapping overlay; **Direct3D 11** (via fxc-compiled HLSL) reserved for the Wall Illusion renderer (M5).

Why:
- WPF is GPU-rendered (DirectX 9-class retained mode), ships with .NET, gives anti-aliased vector geometry, blur (feathering) and a fast path to a polished HUD UI without extra frameworks.
- WPF `AllowsTransparency` windows are per-pixel-alpha layered windows → exactly the hit-testing behavior required. Cost: WPF reads the frame back to update the layered window. For static masks this happens only on edit, so it is cheap. For animated Wall Illusion content it would not be; that is why M5 uses a separate D3D11 + DirectComposition render window (click-through), with the masks kept in the WPF layered window on top. That keeps masks highest priority and input-blocking regardless of what renders below.
- No Electron/Chromium (heavy child processes, harder clean shutdown), no game engine.
- WinForms `NotifyIcon` for the tray (part of the Windows Desktop runtime, no extra package).

Rejected:
- Desktop capture + re-render (Desktop Duplication): adds latency, CPU/GPU cost, DRM-protected video turns black. Only used for the low-rate editor preview thumbnail.
- Global mouse hooks to block clicks: fragile, can lag the whole system, unnecessary given layered hit testing.
- WebView2 / three.js for the wall: extra Chromium processes; harder to guarantee "no leftovers on exit".

## 3. Process & window model

One process. No services, no scheduled tasks, no helpers.

```
BubbyBeam.exe
 ├─ Editor window (MainWindow, HUD) — can be closed to tray; projection keeps running
 ├─ Overlay window (per selected projector display)
 │    WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE [| WS_EX_TRANSPARENT when not blocking]
 ├─ (M5) Wall render window: D3D11 + DComp, WS_EX_TRANSPARENT, below the overlay
 ├─ Tray icon (NotifyIcon)
 └─ (M4, on demand only) Kestrel HTTPS/WSS calibration server
```

Single-instance mutex; a second launch signals the first to show its editor and exits.

## 4. Compositing order (bottom → top)

1. Real Windows desktop (Desktop Mapping, Hybrid) — or nothing (Wall Illusion fills the display).
2. Wall material layer (Wall Illusion; Hybrid optional).
3. Decorations (frames, posters, clocks, shelves).
4. Lighting & shadows (contact shadows, AO) — rendered with 2–3 in the wall renderer.
5. Permanent masks — always the top window, always opaque black, always on.
6. Projector output (what DWM scans out).

## 5. Data model (BubbyBeam.Core, UI-free, unit-tested)

- `Mask`: id, name, kind (Rectangle, Ellipse, Polygon, Freehand), normalized geometry, rotation, feather, smoothing, locked, visible, group id.
- `Profile`: schema version, display reference, masks, groups, mode, layer toggles.
- `ProfileStore`: JSON in `%LOCALAPPDATA%\BubbyBeam\profiles`, atomic write (temp + replace) with `.bak`, versioned migration.
- `UndoStack<T>`: snapshot-based, bounded depth.
- `MaskGeometry`: converts a mask to a pixel-space polygon for any display size (rotation done in pixel space so aspect ratio is respected; ellipses tessellated; Chaikin smoothing).

## 6. Shutdown contract

`Exit` (tray or editor) → stop calibration server (if any) → dispose overlay & render windows → remove tray icon → unhook WinEvent hook → unregister hotkeys → `Application.Shutdown`. Integration tests assert no windows remain and the process exits.

## 7. Safety switches

- Emergency hotkey **Ctrl+Alt+Shift+B**: hides all masks and turns input pass-through on.
- Launch-at-startup: off by default; implemented as a per-user `HKCU\...\Run` value only when enabled by the user.

## 8. Expansion: content sources, surfaces and 3D-style transforms (requirements added 2026-11-29)

New requirement: three kinds of content — **static** (images), **animated** (GIF, MP4, WebM), **live** (application
windows) — usable both in Wall Illusion frames and on ordinary mapped surfaces, with position, size, rotation, crop,
four-corner perspective, mesh warp and optional depth/lighting effects. Competitor research: [COMPETITORS.md](COMPETITORS.md).

### 8.1 Model (Core, unit-testable)

```
ContentSource  (ImageSource | AnimatedSource(GIF/video) | WindowSource(hwnd + process/title/class match keys))
Surface        (Quad | Triangle | Circle | Freeform | Frame)  → Warp: CornerPin(homography) | Mesh(grid NxM) ; Crop ; Opacity ; Z-order
Placement      Surface ← ContentSource  (content replaceable without rebuilding the surface/frame)
Profile v2     + Sources[], Surfaces[], Frames[]   (migration step 1→2 via ProfileMigrator; masks unchanged)
```
Perspective uses a real homography (4 points → 3×3 matrix) so a rectangle maps to any convex quad
perspective-correctly; mesh warp subdivides the source into a grid whose points can be dragged. This is 2D projective
mapping, described as such — "3D-style", not volumetric 3D. Optional bevel/extrusion/shadow/reflection are rendered
geometry and shading on top.

### 8.2 Rendering — moves ahead of the wall studio
Corner pin, mesh warp, video and live windows all need GPU textures, so the **D3D11 compositor** planned for M5 is
brought forward:
- One click-through render window per output (`WS_EX_TRANSPARENT|LAYERED|NOREDIRECTIONBITMAP`, DirectComposition
  premultiplied-alpha swap chain), sitting **below** the existing WPF mask window. Masks stay on top and keep blocking input.
- Render only when something changed (static content) or at the content's own frame rate (video/window),
  capped (default 30 fps, setting up to 60). No content = no swap chain = no GPU work (Desktop Mapping stays ~0 %).

### 8.3 Sources
| Source | API | Notes |
|---|---|---|
| Images | WIC → D3D11 texture | Downscaled to output size on load (no huge textures) |
| GIF | WIC frame decoder, frames decoded on demand into a small ring | not whole GIF in RAM |
| MP4/WebM/etc. | Media Foundation Source Reader with DXVA (hardware decode) into D3D11 textures | streamed, never fully decoded to RAM; WebM depends on installed codecs (VP9 extension) — reported if missing |
| Live windows | **Windows.Graphics.Capture** (`IGraphicsCaptureItemInterop::CreateForWindow`) into a D3D11 frame pool | supported OS API, no injection; closed/minimized/resized detected; reconnect by process+title/class match |

- **No recursion**: BubbyBeam's own output windows use `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` and are
  excluded from the window picker.
- **Protected content**: windows using display affinity or DRM-protected video show black/empty in capture. BubbyBeam
  detects persistent black frames and labels the source "This app does not allow capture" — never bypassed.
- Mirrored windows are **display-only**. Optional interaction (click forwarding with `PostMessage`/`SendInput` mapped
  back through the inverse homography) is an investigation item, off by default, never injection.
- Limits for GTX 1650 Super (adaptive): default max 4 live windows + 4 videos, capture/texture size capped to the
  surface's on-projector pixel size; sources with no visible surface are paused and released after 30 s.

### 8.4 Revised milestones
| # | Scope |
|---|---|
| M3a | Core model v2 (sources/surfaces/homography/mesh) + D3D11 compositor window + quad/triangle/circle/freeform surfaces + corner pin + mesh warp + test patterns + image sources |
| M3b | GIF + video (MF, HW decode, controls) + live window capture (WGC, picker, reconnect, protected-content detection) on any surface |
| M4 | iPhone calibration (unchanged design) |
| M5 | Wall Illusion Studio: materials, frames (styles, glass, reflections, depth) that host any source, auto placement, physics, Hybrid |
| M6 | Optimization, scenes/presets/transitions, color correction, blend modes, soft-edge blending; optional OSC/MIDI/audio-reactive |
| M7 | Release verification incl. new soak tests (multi-video, multi-capture, reconnect) |

### 8.5 As built (v0.3.0) — findings
- The GPU window is created with raw `CreateWindowEx` using `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOREDIRECTIONBITMAP`
  (+ TOPMOST/TOOLWINDOW/NOACTIVATE) and `DefWindowProc`. WPF `HwndSource` strips `WS_EX_LAYERED`, and Windows refuses to
  add LAYERED later to a no-redirection-bitmap window; without LAYERED the window **swallowed clicks** (caught by a
  real-mouse test). Content is a premultiplied-alpha flip-model swap chain attached through DirectComposition.
- Z-order rule: whenever the GPU window is created or re-asserted, the mask overlay is re-asserted after it.
- Rendering: tessellated 24×24 grid per surface (exact homography/mesh at vertices), one draw per surface,
  shape mask = 256×256 R8 texture in UV space, crop/opacity in a constant buffer. Render on change only; drag frames
  coalesced at dispatcher Render priority.
- Device loss (`DXGI_ERROR_DEVICE_REMOVED/RESET`) → all GPU objects released and recreated once, then re-rendered.
- Textures for content not shown any more are released at the end of each render; pictures are capped at 2048 px.

### 8.6 As built (v0.4.0) — animated and live sources
- `IDynamicSource` (GIF, video, live window) owns its GPU texture on the render device; created when its surface is
  visible, disposed when it is not (memory and decoder/capture sessions released). Limits produce a placeholder with
  an explanation instead of failing.
- **Video:** `IMFMediaEngine` (frame-server mode) with an `IMFDXGIDeviceManager` on the render device
  (device set multithread-protected), output B8G8R8A8, `TransferVideoFrame` into a texture capped at 1920 px wide.
  Hardware decoding verified via the GPU "videodecode" engine counter. Audio via the engine's default renderer.
- **Live windows:** `IGraphicsCaptureItemInterop.CreateForWindow` → free-threaded `Direct3D11CaptureFramePool` polled on
  the UI thread; `CopySubresourceRegion` into our texture (capped 2560 px). Cursor off; border off where allowed.
  Reconnect: every 2 s while closed, `WindowMatcher` over visible windows (process + title, then unique class).
  Protection: `GetWindowDisplayAffinity`.
- **Pacing:** `FramePacer` thread with a high-resolution waitable timer posts a Render-priority tick to the UI thread
  every quarter frame interval; a frame is composed only when a source has a new frame and ≥ 85 % of the frame interval
  has passed (cap 15/30/60, default 30). Present uses sync interval 0 (DWM composes the window).
- Target framework `net10.0-windows10.0.22621.0` (min 10.0.19041) for the WinRT capture API; no packaging needed.

### 8.7 As built (v0.5.0) — iPhone calibration

- **Trust:** `CertificateAuthority` — per-user ECDSA P-256 root, `pathLen 0`, critical NameConstraints permitting only
  10/8, 172.16/12, 192.168/16, 169.254/16, 127/8 and dNSName/rfc822Name `bubbybeam.invalid`; stored as DPAPI-protected
  PKCS#12. Server leaf: CN `bubbybeam.invalid` (Windows checks CN against dNSName constraints), SAN = LAN IP,
  KU digitalSignature, EKU serverAuth, 2 days. Loaded with a temporary key container because SChannel cannot use
  ephemeral keys.
- **Server:** `CalibrationServer` (Kestrel, slim builder, configuration sources cleared) binds one private address,
  two ephemeral ports: HTTP setup + CA download, HTTPS camera page + `/ping` + `/ws`. Host-header check (DNS rebinding),
  WebSocket Origin check, CSP with per-response nonce, `no-store`. WebSockets accepted over HTTP/1.1 GET and HTTP/2
  CONNECT (RFC 8441 — found when Chromium played the phone).
- **Pairing:** `PairingSession` (Core). Token in the URL *fragment* → the HTTP setup page probes HTTPS trust with a
  no-cors fetch and forwards the fragment; the camera page sends it as the first WebSocket message and removes it from
  the address bar. First valid claim wins; a resume key allows Safari reconnects.
- **Capture:** `CalibrationSession` projects `CheckerPattern.Sequence` (16×9 checker + inverse, shifted by ⅓ and ⅔)
  plus one repeat, asking the phone for one JPEG (≤ 960 px) per pattern. Frames are decoded to `GrayImage` in memory and
  wiped on Apply/Cancel/exit (`CalibrationSession.StopAll` in the exit path).
- **Analysis (Core, `PatternDetector`):** |pattern − inverse| → Otsu → morphology → largest blob → extreme-point corners
  refined by line fits → orientation by checker parity (the 16×9 board flips colour under 180°). Obstacles: projector
  grid 96×54, 3×3 sub-samples, each from the pattern whose square edge is furthest; cells whose signed contrast falls below
  45 % of the wall median are flagged, cleaned, grouped, convex-hulled. Movement check compares the repeat capture.
- **Result:** `CalibrationData` (geometry only) in the profile; chosen obstacles become polygon masks in one undo step.

### 8.8 As built (v0.6.0) — Wall Illusion Studio

- **Model (Core):** `Profile.Wall` (`WallSettings`: material, colour, scale, light angle/strength/warmth, hybrid tint),
  `Surface.Frame` (`FrameSpec`: style, width, mat, glass, depth), `SourceKind.Clock`. Old profiles load with defaults.
- **Rendering:** `WallRenderer` shares the surface window's D3D11 device and vertex shader. Wall = procedural HLSL
  (value-noise fbm, running-bond bricks, planks, Voronoi stone…) with bump lighting, rendered **once per settings change**
  into a cached texture and blitted each frame. Framed surfaces are drawn as one grid over UV [−border, 1+border] mapped
  through the picture's homography, so frame and mat follow its perspective; a separate pass draws a soft offset shadow
  (light direction × depth) and a contact shadow. Masks stay in their own window above.
- **Modes:** `ProjectionController.Scene` → Desktop Mapping (no wall), Wall Illusion (opaque wall), Hybrid (wall at
  `HybridOpacity` if the wall layer is on). The GPU window exists only when there is a wall or a visible surface.
- **Placement (Core, `WallPlacement`):** 96×54 occupancy grid from cut-outs, calibrated obstacles and other frames
  (with margin), summed-area table, largest size first, scored by distance from eye level and centre.
- **Hanging (Core, `HangingSimulation`):** Aether.Physics2D 2.2.0 (MIT) — box on a revolute joint at the nail, gravity,
  damping; precomputed samples played back by a 60 Hz `DispatcherTimer`. Undo snapshots and saves use the straight
  corners, so a swing never ends up in a file.
- **Clock:** `ClockSource` redraws a WPF dial once per second into a texture (dynamic source → frame pacer at 1 fps).

### 8.9 As built (v0.7.0) — optimisation and recovery

- **`ShaderCache` (App):** all HLSL goes through it — memory → disk (`cache\shaders\<sha256>.cso`, DXBC header check) →
  compile on the thread pool (one task per key). Small shaders are fetched synchronously; the wall shader (one per
  material via a compile-time `MATERIAL_ID`) never blocks: `WallRenderer` draws `PS_Flat` and the window re-renders when
  the compile finishes (`shaderReady` callback → dispatcher).
- **`AdaptiveFrameRate` (Core, pure):** 1 s windows of measured frame cost; > 60 % of the interval → next lower step,
  < 25 % of the faster interval for 5 windows → next higher step, capped by the preset. Driven from `SurfaceRenderWindow.OnTick`.
- **`RenderQuality` (Core):** preset → media fps and wall texture scale (`WallScale`), applied by `ProjectionController`.
- **`RunMarker` (Core):** `running.json` in the data folder (start time, stable flag, quick-failure count). Marked stable
  after 60 s; deleted on clean exit (also on Windows `SessionEnding`). 2 quick unclean exits → `App.SafeStartReason`.
