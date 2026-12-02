# Known Limitations (v0.7.0)

## By design / platform

- **Exclusive full-screen games** own the display; Windows does not compose any overlay above them, so cut-outs are
  not visible there. Use borderless or windowed full-screen. BubbyBeam never injects into games or bypasses anti-cheat.
- **Borderless games** may leave Windows' *independent flip* fast path while the overlay is on top (Windows either
  composes the frame or uses hardware overlay planes). This can cost a little latency in the game. Not measured yet.
- **Feathered (soft) edges** blur in both directions, so a soft cut-out is slightly larger than its outline and the
  outer soft fringe also blocks clicks.
- **Emergency hotkey** cannot be registered if another program already owns Ctrl+Alt+Shift+B. Settings and
  Diagnostics say so; the tray menu switch always works.
- **Content is hidden from screenshots/screen recording** on purpose (`WDA_EXCLUDEFROMCAPTURE`), so BubbyBeam
  never captures its own output (needed for live-window capture in M3b). The projector shows it normally.
  For checking the projected picture, start BubbyBeam with the environment variable `BUBBYBEAM_CAPTURABLE=1`.
- **Edge smoothing:** 8x MSAA (4x on older GPUs) is used only when a painted wall covers the whole projector. In
  Desktop Mapping and Hybrid the screen must stay see-through, and on the development PC MSAA made those parts
  show as solid black, so there edges are smoothed in the shaders instead (slightly softer on straight-on edges).
- **Parking framed apps** needs a projector-screen corner with no other monitor beyond it. If monitors surround
  the projector on every side, framed apps are placed on the projector screen itself and cover its desktop there.
- The editor's content preview is drawn by WPF from small triangles; very faint seams can appear in the *preview*.
  The projector output (GPU) has none — verified by pixel tests.
- **Live app windows** are display-only: clicks on the projected copy do not reach the app. Windows that use
  display protection are reported as "does not allow capture"; DRM-protected video inside a browser may appear black
  without any flag BubbyBeam can read — it is never bypassed.
- On Windows 10, Windows may draw a yellow border around a captured app window (Windows 11 lets BubbyBeam turn it off).
- **Videos are played from their original location** (not copied); moving/deleting the file shows "file is missing".
- WebM/VP9 needs the VP9 Video Extensions (installed on the test PC). Without a codec BubbyBeam says the format
  can't be played.
- While animated content is visible, the frame pacer wakes about 120 times per second; measured 0.6 % of all CPU
  cores (4.7 % of one core) with a 1080p30 video on the i3-10105F. With no animated content it does not run.
- Editor previews of live windows are snapshots refreshed every 2 s (the projector shows them live).
- Projector on the **main screen**: allowed, but cut-outs then cover part of your own screen and block clicks there.

## Calibration (new in 0.5.0)

- **Never tried with a real iPhone yet.** Server, certificates, pairing and the pages were tested on this PC (including
  Chromium playing the phone over real TLS/WebSocket); detection was tested on simulated camera pictures. Real-world
  results (glossy walls, strong lens distortion, bright rooms) may need tuning.
- The iPhone needs a **one-time certificate step** (install profile + switch on in Certificate Trust Settings). Apple
  enforces the certificate's Name Constraints; that it accepts this exact certificate is expected but unverified.
- **Windows Firewall** may ask once whether BubbyBeam may use networks; it must be allowed on Private networks.
  BubbyBeam does not add firewall rules itself.
- Phone and PC must be on the same network; guest Wi-Fi with client isolation blocks it.
- Object detection is a heuristic: it finds dark/absorbing objects and things that stand clearly in front of the wall
  (needs the phone ~1 m to the side of the projector). Flat objects on the wall (posters) are not found. Suggestions are
  convex outlines — check them. Camera lens distortion is not corrected.
- Mirrored rear-projection setups are not supported by the corner-orientation check.
- If BubbyBeam crashes during calibration, Windows may keep the temporary TLS key container until the next cleanup.

## Performance and recovery (new in 0.7.0)

- The **first** use of a wall material on a PC compiles its shader (0.15–0.5 s on the test PC); meanwhile the wall shows
  its plain colour. After that it loads from the shader cache. Deleting `cache\shaders` in the data folder is safe.
- **Adaptive quality** measures the CPU side of each frame (decoding copy + drawing). A GPU that is slow but returns
  quickly to the CPU is only caught once its queue fills up. It only affects moving content; still pictures never redraw.
- **Safe start** triggers after 2 unclean exits within a minute of starting. Killing BubbyBeam twice right after start
  (e.g. from Task Manager) also triggers it; one press of **Start projection** on Home continues normally.
- Accessibility is checked automatically (names + keyboard reach). A full screen-reader walk-through and the Windows
  high-contrast themes have not been checked by a person yet.

## Wall Illusion Studio (new in 0.6.0)

- Wall materials are **procedural** (generated by shaders), not photos: convincing at projector distance, but stylised up
  close. Photo-based CC0 textures could be added later (needs a one-time download, asked first).
- The editors show frames as a dashed gold outline, not the full rendered frame; the projector shows everything.
- Frames work on plain four-corner surfaces; bent (mesh) or cut-shape surfaces are drawn without a frame.
- Shadows are 2D soft shadows on the wall plane (not ray-traced); a picture's shadow can fall over a picture below it.
- The hanging swing is a visual animation (Aether.Physics2D); pictures do not collide with each other.

## Effects, neon, 3D and "solid" pictures (new in 0.8.0)

- **24 built-in effects**, not hundreds. Each is a hand-written GPU shader with colour/speed/size/music settings.
  There is no effect editor and no import of other shader formats yet.
- **3D models:** `.glb` (meshes, node transforms, base colours), `.obj`, `.stl`. Textures, skins, animations, Draco or
  quantised glTF are not supported; a model is drawn as a turning object inside a square, not placed in real 3D space.
- **Music sync** uses the default speakers' loopback (WASAPI). Sound sent to another device (e.g. Bluetooth headset
  set as a separate default) is followed only if it is the default output. Only loudness bands are used.
- **Neon** follows cut-out outlines (up to 128 points per outline after simplification). The glow is drawn under
  the cut-out window, so the inner half is hidden by the black cut-out — on purpose. "Light only" shapes do not block.
  Over a painted wall the glow lights the wall (its pattern shows through, tinted); over the desktop it is drawn
  as a soft colour haze, because the desktop picture underneath cannot be read.
- **Control apps in frames** (0.9.0) sends normal window messages (no code is put into the other app) through
  low-level mouse/keyboard hooks that exist only while it is on and a live window is projected. Some apps ignore
  such messages (games, some Electron/Chrome views, anything running as administrator). Typing: printable keys,
  arrows, Enter, Backspace, Tab, Esc; Ctrl shortcuts are best effort, Alt combinations stay with Windows.
  The position uses the picture's resting place, so clicks on a picture that is swinging hard can be a little off.
- **Small windows on a 1080p/720p projector:** a 1300 px window shown 300 px wide must lose detail. 0.9.0 uses a
  4-sample shrink plus light sharpening, which keeps text edges; tiny text still cannot be readable at that size.
  Set the projector to its native resolution in Windows display settings (scaled modes add blur).
- **Solid pictures** work by stopping the pointer at the frame edge when it enters from outside (60 checks per second).
  A very fast flick can still land inside for one frame; holding a mouse button always passes. Only framed items
  (pictures, clock, shelf) are solid; plain content and cut-outs are not.
- **Browser videos freeze when the browser is fully covered** — that is the browser's power saving, not a capture
  failure. Fix: the Firefox button (three lines in Firefox's user.js, asks first, undoable) or the Chrome/Edge flag.
  Not verified over hours on your PC yet; if video still stops after 20–30 min, tell us the site (YouTube's
  "Continue watching?" prompt is the site itself).
- Tracing preview on the projector shows the outline being drawn and a crosshair for the pointer while it is over the
  cut-out editor.
- In Wall Illusion mode the projector no longer shows your desktop; clicks on the projector screen still go to the
  desktop underneath (the wall is click-through), so use your main screen to work.

## Not built yet

- Multiple projector outputs.
- Input forwarding to projected app windows (they are display-only by design for now).
- Pointer-boundary for cut-outs (keeping the cursor out of them) is not implemented; only click blocking.
  (Framed pictures *are* solid since 0.8.0.)
- No installer yet; portable zip only.

## Not verified on real hardware yet

2026-11-29: tested with a real projector — **Anker Capsule 3** as a second display (1280×768 @ 60 Hz, placed above a
1280×800 virtual main display). BubbyBeam picked it automatically, projected on it, and a screen grab of that display
showed the cut-out pure black at the exact position. Still not verified: how it looks on the wall (needs your eyes),
other DPI scales, rotation, hot-plug with a real cable, and more than two displays.
See [TESTING.md](TESTING.md) → manual checklist.

## Known bugs

None open at release of v0.4.0. Bugs found and fixed during development are listed in TESTING.md.
