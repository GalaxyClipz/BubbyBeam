# BubbyBeam

Projection mapping and wall illusions for Windows.

Point a projector at your wall and BubbyBeam turns it into a second room: black cut-outs around your desk, TV or shelf,
live app windows hung in real-looking picture frames, a painted, brick or wood wall with soft light and shadows, neon
lights around your furniture, music-reactive effects and 3D models. Calibrate it with your iPhone camera in a minute.

<p align="center">
  <img src="docs/studio.png" alt="Wall Illusion Studio" width="80%">
</p>

<p align="center"><a href="https://github.com/GalaxyClipz/BubbyBeam/releases"><b>Download Latest Release</b></a> · <a href="https://github.com/GalaxyClipz/BubbyBeam/issues"><b>Report a Bug</b></a></p>

<p align="center">
  <img src="docs/mapping.png" alt="Desktop Mapping cut-outs" width="49%">
  <img src="docs/home.png" alt="Home" width="49%">
</p>

---

**Made by BubbyJr ([GalaxyClipz](https://github.com/GalaxyClipz)) and BubbyAi.** BubbyJr: idea, design, wall testing and direction.
BubbyAi: built the app (GPU renderer, cut-out editor, iPhone calibration, wall studio, effects, installer).

Open source under the **MIT License**. Free to use, change and share.

> **Not taking feature requests**, but bug reports are welcome: open an [issue](https://github.com/GalaxyClipz/BubbyBeam/issues)
> with your Windows version, projector and what happened, and I'll look at fixing it.

## Download
The newest `BubbyBeam-Setup.exe` is on the [Releases](https://github.com/GalaxyClipz/BubbyBeam/releases) page. Run it, click Install, done.
It installs just for you (no admin), adds a Start-menu shortcut, and can be removed in Settings › Apps. Nothing else
to install: .NET is built in.

Windows may show *"Windows protected your PC"* because the app isn't code-signed. Click **More info → Run anyway**.

Works on Windows 10 (2004+) and 11, 64-bit, with any projector connected as a second screen.

## How it works
1. **Plug in the projector** and open BubbyBeam. It finds the projector screen by itself.
2. **Cut out your stuff.** In Desktop Mapping draw (or trace) around your desk, monitor, TV… The projector shows black there, so it doesn't shine on them. Or let the iPhone calibration find them.
3. **Decorate.** In Wall Illusion Studio pick a wall, hang pictures, videos or live app windows in frames, add a clock, a shelf, effects and neon.

Tip: set the projector to its **native resolution** in Windows display settings (often 1920×1080). Lower modes look soft.

## What it does
- **Desktop Mapping:** cut-outs (box, oval, points, freehand trace with live preview on the projector), feathered edges, groups, drag to reorder, undo/redo, profiles. Clicks inside cut-outs can be blocked so you never click hidden desktop icons.
- **Content anywhere:** pictures, GIFs, videos (hardware decoding) and live app windows, with perspective corner pin, mesh bend, crop and shapes.
- **Wall Illusion Studio:** 11 wall materials (plaster, paint, wallpaper, brick, wood, stone, concrete, metal, marble, tile, glass) with raking light; 7 frame styles with mat, glass and soft shadows; hanging wires that swing.
- **Solid pictures:** your mouse bumps into frames and they swing on their nail.
- **Use apps on the wall:** turn on *Control apps in frames* and click, scroll and type in a framed window like a second monitor. *Sharp: fit app to frame* makes the app draw at the frame's real size for crisp text.
- **Effects and 3D:** 24 GPU effects (plasma, aurora, fire, synthwave, digital rain, equalizer…), music sync from your PC's sound (nothing recorded), `.glb` / `.obj` / `.stl` models.
- **Neon lights:** glowing LED-strip outlines around any cut-out: solid, breathe, rainbow, chase or music.
- **iPhone calibration:** scan a QR code, Safari opens the camera, the projector shows patterns and BubbyBeam finds the wall and your furniture. Everything stays on your Wi-Fi: a private server on your PC, nothing uploaded.
- **Light on your PC:** GPU rendering, adaptive frame rate, quality presets, an emergency key (**Ctrl + Alt + Shift + B**) that hides everything.

Honest limits are in [docs/KNOWN_LIMITATIONS.md](docs/KNOWN_LIMITATIONS.md). Full guide: [docs/USER_GUIDE.md](docs/USER_GUIDE.md).

## Build it yourself
Needs the .NET 10 SDK.
```
dotnet build BubbyBeam.slnx -c Release
dotnet test BubbyBeam.slnx -c Release          # ~300 tests (one UI test moves the mouse)
.\tools\Publish.ps1                            # tests + portable zip + Setup.exe in artifacts\
.\tools\Measure-Performance.ps1 -WithStudio -SoakMinutes 8   # memory / GPU leak check
```

## For developers (and AIs) fixing bugs
| Folder | What's inside |
|---|---|
| `src/BubbyBeam.Core` | No UI: masks, surfaces, homography/mesh warps, profiles, settings, calibration maths, wall/frame geometry, neon paths, effects catalog, model loader. Fully unit-tested. |
| `src/BubbyBeam.App/Projection` | `ProjectionController` (the brain: profile, undo, windows on the projector), cut-out overlay window, solid pictures and app control in frames. |
| `src/BubbyBeam.App/Rendering` | D3D11 + DirectComposition GPU window, wall/frame shaders, window capture, video, effects, 3D, neon, shader cache. |
| `src/BubbyBeam.App/Calibration` | Local HTTPS/WebSocket server and the Safari camera page for iPhone calibration. |
| `src/BubbyBeam.App/UI` | Pages (Home, Desktop Mapping, Studio, Calibration, Profiles, Settings, Diagnostics) and editor canvases. |
| `installer/Setup.cs` | Per-user installer/uninstaller, built with the C# compiler that ships with Windows. |
| `docs/` | User guide, architecture, testing, performance numbers, known limitations. |

Data lives in `%LocalAppData%\BubbyBeam` (profiles, settings, logs, shader cache). Logs: `logs\bubbybeam.log`.
