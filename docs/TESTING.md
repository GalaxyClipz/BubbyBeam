# Testing

Run on 2026-11-30, clean Release build (`bin/obj` deleted first), Windows 11 Home 10.0.26300,
i3-10105F, GTX 1650 Super, .NET SDK 10.0.403. Displays: a 1280×800 primary and the **Anker Capsule 3 projector**
(1280×768, extended) — GPU pixel tests that run "on every display" also ran on the projector output.

**v0.8.0 result: 297 / 297 passed (Core 183, App 114), 0 build warnings** — run by tools/Publish.ps1 before packaging, not from a deleted bin/obj.

**v0.7.0 result: 273 / 273 passed from a clean Release build, 0 build warnings (warnings are errors, analyzers on).**
(v0.6.0: 250 / 250, v0.5.0: 227 / 227, v0.4.0: 179 / 179. One of the 273, `BrowserHarness.Serve_for_a_real_browser`, only does something when
`BUBBYBEAM_HARNESS_OUT` is set; in a normal run it returns at once.)

| Suite | Tests | Result |
|---|---|---|
| BubbyBeam.Core.Tests (unit) | 169 | 169 passed |
| BubbyBeam.App.Tests (integration, GPU pixel, process, UI, stress, calibration, studio, accessibility) | 104 | 104 passed |

## v0.8.0 additions (fixes from the first real wall test)

- Core +14: zoom anchor maths, FFT/spectrum bands and beat, cursor-push spin direction, OBJ/STL/GLB loading (node transforms, colours, bad files), neon paths, spec sanitising, save/load of all new settings.
- App +10 (GPU/controller): 1-px checkerboard shrunk 10× is even grey (spread < 40; it was 189 before the mip fix), all 24 effects compile and draw, music levels change the equalizer, neon glow along an outline, 3D model lit/transparent/turning, wire + nail drawn, mouse bump + solid pointer + mouse-down pass, remove + undo, tracing preview on the overlay, Firefox user.js fix + undo.
- Bugs found by these tests: Vortice `Texture2DDescription` takes array size before mip count — the first mip version made texture arrays, so nothing got sharper (caught by the checkerboard test); `line` is a reserved HLSL word; the Studio page crashed when opened a second time (reused canvas still owned by the old border) — caught by the UI navigation test.
- Three old screen-probe tests compared desktop pixels exactly; this PC's animated red wallpaper changed them by up to 21 levels. They now allow ±12, or check "not our colour" with a captured control.

## v0.7.0 additions (Milestone 6 — optimisation and refinement)

- **Core:** adaptive frame rate (cheap frames stay at the cap; slow frames step down, never below 10; recovery only after
  5 good seconds and never above the cap; borderline cost does not flap; cap change resets; bad input ignored); wall
  texture scale per preset and display size; quality saved by name, old settings default to Balanced; run marker
  (first run, clean exits, one quick crash tolerated, two → safe start, crash after a stable run is not a loop, clean exit
  resets, damaged marker = one unclean exit).
- **GPU:** first use of a material with an empty shader cache: the render call does not block (1 ms), flat colour shows,
  the real wall appears by itself; the next start loads from disk without compiling; a damaged cache file is replaced.
  Studio frame cost (wall + 6 framed pictures): median 0.63 ms. Simulated slow GPU (+40 ms/frame) → 20 fps, back to 30.
  Half-size wall texture still fills the screen.
- **Accessibility (UI Automation, real app):** every enabled button, check box, radio button, combo box, slider, text box,
  link and list item on all 7 pages (Advanced mode) has a name and is keyboard-focusable (131 controls).
- **Recovery (real app):** a data folder with a crash-loop marker → editor shows "SAFE START" even with `--tray`,
  projection off, "Start projection" turns it on, clean exit removes the marker.
- **Measured, not unit tests:** 5-minute studio soak, start-up and ReadyToRun comparison — see PERFORMANCE.md.

### Bugs found by M6 work and fixed
- Opening a Wall Illusion profile took **8.5 s** to show the window (wall shader compiled on the UI thread). Now 1.5 s.
- The Home page still offered Wall Illusion and Hybrid as greyed-out "Not built yet (Milestone 5)" in v0.6.0.
- 6 controls had no screen-reader name (projector combo, group/profile/surface name boxes, log, setup address, Home mode buttons).
- A settings file that could not be written (disk full, locked) raised an error dialog for every change; now a warning.
- Signing out of Windows did not go through BubbyBeam's clean exit path, so an autosave still pending could be skipped (found by code review, not reproduced; now handled via SessionEnding).

## v0.6.0 additions (Milestone 5 — Wall Illusion Studio)

- **Core:** free-spot placement (empty wall → big, centred, eye level, right aspect; avoids cut-outs/objects/pictures with
  margin; shrinks to fit; gives up when full; concave cut-outs; frame inset); hanging physics (swings past vertical, decays,
  settles straight, smooth; push makes it swing; rotation keeps pixel distances); wall/frame/clock round trip + repair.
- **GPU (pixels read back from the screen):** flat wall = chosen colour; light from the left → left brighter; all 7 materials
  textured; framed picture = content inside, light mat, black moulding, shadow below — **run on every display, including the
  Anker Capsule 3 projector output** (content 255,0,0 · mat 240 · frame 21 · shadow 86 vs wall 162); decorations off →
  plain content; shelf without content; wall texture cached (5 renders → 1 wall pass); clock hands at the right time.
- **Controller:** Wall Illusion shows a wall without pictures, Desktop/Hybrid-without-wall don't; framed picture placed away
  from a cut-out, swings, ends exactly straight; save/undo mid-swing keep it straight; clock ticks every second; full wall →
  clear warning; free spot un-overlaps; frame style change/remove/undo.
- **UI:** navigation test covers the new Studio page.

### Bugs found by M5 tests and fixed
- Undo/Redo restored only cut-outs and surfaces — wall, layer and **calibration** changes were not undoable. Fixed.
- Autosave (0.8 s after a change) stopped the hanging swing; saving now writes straight corners and lets it swing.
- Studio page reused two elements across rebuilds → WPF "already a child" error aborted navigation. Fixed.
- Named radio-button groups across rebuilt pages unchecked each other; now grouped by panel.
- Saving a wall with NaN light angle crashed JSON writing; settings are now sanitized before save.

## v0.5.0 additions (Milestone 4 — calibration)

- **Detection (Core, simulated camera):** perspective outline within 2 px; phone turned 90/180/270°; dim projector +
  auto-exposure drift + noise; no pattern / picture off-screen give clear messages; flat wall → no obstacles; dark
  "TV" and a raised object (parallax) found at the right place and size; phone movement detected; pattern coverage.
- **Pairing:** token format, single claim, expiry, hard limit, end, resume.
- **Certificates:** CA basics; leaf trusted for 192.168/10/172.16/127 addresses; **Windows' chain engine rejects** leaves
  for 8.8.8.8, 172.32.0.1, www.example.com, login.microsoftonline.com (`HasNotPermittedNameConstraint`); stored
  encrypted and reused; corrupt store → new CA.
- **Server (real TLS on 127.0.0.1):** setup page has no secrets + CSP; CA download is public cert only; camera page only
  over trusted HTTPS; foreign Host refused (421); wrong token refused without using the session; foreign Origin refused;
  second phone refused; resume after drop; frame round trip; "camera not on" reported; oversize frame drops the phone;
  WebSocket over HTTP/2; **stop closes both ports**, ends pairing, tells the phone.
- **End to end:** simulated phone answers the 7 pattern grabs → outline within 3 px, TV found → result saved as one
  polygon cut-out → pictures wiped, server stopped, port closed; phone leaving mid-capture fails cleanly; `StopAll`.
- **UI (real app, UI Automation):** Start calibration → QR shown → setup page served → Cancel → both ports closed.
- **Real browser (manual harness, Chromium via Playwright standing in for Safari):** untrusted → setup steps shown;
  trusted → forwarded to the camera page, token removed from the address bar, paired, camera started (fake 1280×720
  device), "camera not on" handled, preview + 7 captures at 960×540 received, analysis ran (correctly reported no
  pattern — the fake camera shows none), Done shown and camera stopped.

### Bugs found by M4 testing and fixed
- WebSockets from Chromium arrive over HTTP/2 as CONNECT (RFC 8441); the server's GET-only rule answered 405. .NET's
  client uses HTTP/1.1, so only the real-browser run caught it. Fixed + HTTP/2 regression test.
- Windows rejected the first server certificate because its CN was checked against the dNSName constraint; CN is now
  `bubbybeam.invalid`.
- Pattern pair coverage: with only two offsets, 22 % of detector cells had no reliable sample; now three offsets
  (0, ⅓, ⅔) give full coverage (test).

### Not tested
- **Physical iPhone with Safari — NOT performed.** Certificate install/trust on iOS, iOS camera behaviour, real
  projector light on a real wall are untested.

## v0.4.0 additions (Milestone 3b)
Fixtures (generated with ffmpeg, committed, < 30 KB): `colors.mp4` (H.264+AAC, 1 s red then 1 s green),
`colors.webm` (VP9, same), `anim.gif` (red/blue, 0.5 s each).
- **Unit:** GIF timing (delays, loop, no-loop, browser-style minimum delay), window re-matching (exact title, same class,
  ambiguity refused, other process never), file kinds, playback-value sanitising, v2 round trip with media/window fields.
- **On-screen pixels:** GIF alternates red/blue and holds when paused; MP4 **and** WebM show red → green → loop to red,
  seek to 1.5 s shows green, paused frame holds; live window shows its colour, updates live, survives a resize (frame pool
  rebuilt), keeps the last picture when minimised, reports closed, **reconnects when a window with the same title reopens**,
  and reports a display-protected window.
- **Several at once:** 2 live windows + MP4 + WebM + 2 GIFs all visible simultaneously; frame-rate cap respected.
- **Limits:** a 3rd window over a limit of 2 is refused with a message; adding over the limit is refused in the controller.
- **Resources:** 20 create/destroy cycles of window + video + GIF: GDI/USER flat, handles +13, private +5 MB;
  render tick stops when no animated content is visible.
- **Restart:** a setup with a live window is saved, BubbyBeam "restarts", and the window is captured again.
- **Controller:** GIF copied / video referenced in place, real video size read, settings (speed/mute/loop) applied without
  restarting playback, ends when not looping, replays, undo restores settings.
- **UI:** real app with a video setup: Content mode → select → status "Playing" → Play/Pause → "Paused" → "Playing".
- **Soak (stress):** 90 s of looping video + GIF + a live window changing colour every 0.5 s: memory and handles flat.

### Bugs found by M3b tests/measurements and fixed
| Bug | Found by | Fix |
|---|---|---|
| Media Engine threw when asked for the video size before metadata loaded | video test | wait for LoadedMetadata/FirstFrameReady |
| `System.Uri` rejected the long fixture path ("hostname could not be parsed") → all video failed in Release | clean Release run | build `file:///` URLs per segment; `FormatException` caught; regression tests |
| Shell video-size lookup silently failed for long paths → wrong 16:9 surface | Release test | Media Foundation Source Reader reads the size; shell is fallback |
| 1080p30 video delivered only 21–24 fps | measuring frames actually shown | high-resolution waitable-timer frame pacer |
| Test host could not start: output path over Windows MAX_PATH | test run | no TFM folder in output paths |
| Settings text claimed the desktop is "never slowed down" | review | removed (not provable) |

## v0.3.0 additions (Milestone 3a)
- **Unit:** homography exact at corners, parallelogram = affine, centre lands on diagonal intersection (true perspective),
  straight lines stay straight, inverse round-trip, degenerate/concave/self-crossing/tiny quads rejected; tessellation exact;
  mesh from homography exact at control points, local mesh edits, inverse after bending, disable/reset; shape containment
  (rectangle/circle/triangle/free); outline; hit test; crop mapping + sanitising; snapping; profile v1→v2 migration,
  v2 round trip, broken surfaces dropped/clamped.
- **GPU output read back from the real screen:** four-colour pattern through a skewed corner pin lands in the right
  quadrants, including points 4 % from the centre (fails if the mapping were affine); crop, circle shape, mesh bend and
  opacity each change the real pixels as predicted; desktop untouched outside the surface.
- **Click-through:** `WindowFromPoint` and a **real mouse click** on drawn content reach the window underneath.
- **Masks above content:** a mask over a surface reads back black; overlay is above the GPU window in the z-order after
  creation, foreground changes, and projector unplug/replug.
- **Self-exclusion:** with default settings the output is invisible to screen capture.
- **Resources:** textures of unused content are freed; 25× create/render/destroy keeps GDI/USER/handles flat; GPU window
  only exists while content is visible (none for masks-only, released on hide-all, bypass, stop, unplug).
- **Controller:** drag frames coalesced and not in undo; removing content drops unused sources and undo restores them;
  imported picture is copied and still loads after the original is deleted.
- **UI (real app):** add Checkerboard → switch corners to Perspective → real mouse drag of the top-left corner moves only
  that corner → Undo restores it exactly.

### Bugs found by M3a tests and fixed
| Bug | Found by | Fix |
|---|---|---|
| **GPU window swallowed mouse clicks** (would have blocked the desktop under every picture) | real-click test | WPF `HwndSource` strips `WS_EX_LAYERED`, and Windows won't add it later to a no-redirection-bitmap window; window now created with `CreateWindowEx` and LAYERED+TRANSPARENT at creation |
| `WarpMesh.IsValid` written into profile JSON | round-trip test | `[JsonIgnore]` |
| Render error message cleared before it could be read | missing-file test | reset at start of each render |
| No Undo/Redo buttons in Content mode | UI test | added |
| Test-pattern drop-down not reachable by UI Automation / awkward for beginners | UI test | four plain buttons |
| Doc-screenshot tool grabbed the GPU window (black) | screenshot review | capture by window title |
| Setup with only pictures (no cut-outs) did not start projection at launch | packaged-exe smoke test | auto-start checks content too; regression test on the real exe |

## What is covered

**Unit (Core)** — polygon area/contains/centroid/self-intersection, Chaikin smoothing (+ iteration cap),
RDP simplification, rotation in pixel space, ellipse tessellation accuracy, normalized ↔ pixel ↔ preview
coordinates, resolution-change stability, translate/scale/rotate/duplicate, locked masks, validity, hit testing,
display matching (device path, friendly name, GDI fallback, aspect/rotation warnings, disconnected),
profile save/load round-trip, atomic save + `.bak`, corrupt-file fallback, newer-schema refusal, missing-version
migration, invalid masks dropped/clamped, migration pipeline, file-name sanitising, 200× save/load cycle,
settings defaults/corruption, undo/redo, undo capacity bound.

**Integration (App, real Win32)**
- Real display enumeration (primary first, friendly names, device paths).
- Overlay window: exact physical bounds; WS_EX_LAYERED/TOPMOST/TOOLWINDOW/NOACTIVATE; **per-pixel hit testing verified
  with `WindowFromPoint`**: point on a mask → overlay, point beside it → passes through; pass-through and bypass make
  the mask transparent to input; hidden masks don't block; window destroyed on close.
- No idle redraws (redraw counter unchanged over 1 s).
- 100× overlay create/close: GDI, USER and kernel handle counts stay flat.
- Controller: start/stop, secondary display preferred, **projector disconnect → overlay closed, intent kept →
  reconnect on a different Windows slot → overlay restored**, same-aspect resolution change moves overlay,
  aspect change warns, undo/redo + autosave to disk, live drag edits coalesced (20 → ≤3 redraws) and not added to undo,
  bypass/pass-through reach overlay, profile new/rename/duplicate/delete/load, corrupt active profile reported and left untouched.

**Process lifecycle (real BubbyBeam.exe, isolated data folder)**
- Starts, shows window, no child processes, `--shutdown` → exits with code 0 within 5 s, log says shutdown complete.
- `--tray` start has no window and still exits.
- Second launch hands over to the first (first shows its window) and exits; only one instance.
- 10× start/exit cycles: none left running.
- Saved cut-outs auto-start projection; exit removes overlay.

**UI (UI Automation against the real app)**
- All 7 sections open and show their content; nav items have accessible names.
- Advanced mode shows Groups, hides beginner steps, persists to settings.json; switching back restores steps.
- Start/Stop projection button.
- *Interactive (moves the real mouse):* draw Box, Oval, Points (3 clicks + Enter), Trace (circle) → 4 masks saved with the
  right kinds; Ctrl+Z → 3, Ctrl+Y → 4; select + drag moves the box; Delete removes it.

**Stress**
- 120 rounds = 28,800 edits (24,000 live drag frames, 2,400 commits, undo/redo), 120 projector unplug/replug,
  240 bypass toggles, 120 saves, 24 profile switches, overlay live the whole time:
  managed heap 2,462 KB → 2,484 KB; GDI 12 → 12; USER 20 → 20; handles 718 → 720.
- Overlay rebuild + render with 50 masks at 1280×768: median 2.10 ms, p95 3.98 ms.

## Bugs found by testing and fixed

| Bug | Found by | Fix |
|---|---|---|
| App crashed at start: duplicate resource keys `Muted`/`Danger` (brush and style) | first launch | Renamed styles; added early crash report (`logs/crash-*.txt`) that runs before XAML loads |
| Projector box showed raw `DisplayInfo { … }` text | screenshot review | ComboBox template now honours `DisplayMemberPath`; `ToString()` overrides |
| Navigation items had no accessible name (screen readers silent) | UI Automation inspection | `AutomationProperties.Name` on nav, tools, list items |
| Cut-out editor invisible to UI Automation / screen readers | UI test | Custom `AutomationPeer` for the editor |
| Implicit TextBlock foreground would override button text colour | code review | Removed; window sets foreground |

## Not tested here (needs hardware or time)

| Item | Status |
|---|---|
| Real projector as 2nd display, multi-monitor placement | **Tested 2026-11-29 with an Anker Capsule 3** (1280×768 @ 60 Hz, above a 1280×800 virtual main display): auto-selected as projector; projection started on it; screen grab of that display: cut-out at 25 %/50 % = 0/255 black with exact edges, rest of desktop untouched; full suite 227/227 passed with both displays attached. Light on the wall not checked by a camera. |
| DPI scales other than 100 %, mixed-DPI monitors | **Not tested** |
| Monitor rotation on real hardware | **Not tested** (simulated only) |
| Physical hot-plug / display sleep-wake | **Not tested** (simulated disconnect/reconnect only) |
| Borderless game, exclusive full-screen game, hardware video | **Not tested** — manual checklist below |
| 8-hour soak | **Not run**. Compressed stress above instead. |
| Tray menu clicks | **Not automated** (tray icon created/disposed is covered by exit tests; menu verified by code only) |

## Manual verification checklist (projector setup)

1. Win+P → Extend. Open BubbyBeam → Desktop Mapping. Projector listed with its name? Which-screen-is-which shows numbers on both?
2. Draw a box over the desk. Black on the wall exactly where expected while dragging?
3. Move a window across the projector: shows around the cut-out, hidden under it?
4. Click a desktop icon under a cut-out: nothing happens. Settings → Block clicks off: the click goes through.
5. Play a YouTube video full screen on the projector: cut-out stays on top.
6. Borderless game on the projector: cut-out visible? Note any stutter.
7. Exclusive full-screen game: expected — cut-out NOT visible (documented limitation).
8. Change projector resolution (same aspect): cut-outs stay in place. Change to different aspect: yellow warning.
9. Unplug projector: status "Waiting for projector". Plug back: cut-outs return.
10. Windows display scaling 125/150 % on the projector: overlay still covers the whole projector edge to edge.
11. Ctrl+Alt+Shift+B while in a game: cut-outs vanish/return.
12. Tray → Exit: Task Manager shows no BubbyBeam process.
