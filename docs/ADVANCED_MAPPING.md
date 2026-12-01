# Advanced Mapping

Turn on **Advanced mode** (switch at the bottom of the navigation, or Settings). Your work is unchanged when switching.

## Available now (v0.2.0)

| Feature | How |
|---|---|
| Point editing | Points shapes always show point handles; Trace shapes show them in Advanced mode. Drag a point to move it. |
| Add a point | Double-click on an edge of a Points/Trace shape. |
| Remove a point | Alt + click the point (minimum 3 points). |
| Box/Oval → points | *Convert to editable points* in the Selected cut-out panel. |
| Rotation | Rotation slider (0–359°) or the round knob; Shift snaps to 15°. |
| Soft edge | 0–5 % of projector height, shown in pixels. |
| Corner smoothing | 0–4 passes (Chaikin corner cutting) for Points/Trace shapes. |
| Groups | Create groups, assign cut-outs, hide/lock a whole group. Removing a group keeps its cut-outs. |
| Edge snapping | Points and new boxes snap to the screen edge within 8 preview pixels. |
| Keyboard | V/R/E/P/F tools · arrows nudge 1 px · Shift+arrows 10 px · Ctrl+D duplicate · Del delete · Ctrl+Z/Y undo/redo · Ctrl+S save |

## Coordinates

Cut-outs are stored relative to the projector (0–1 on each axis), and rotation is applied in real pixels so shapes
keep their proportions. A resolution change with the same aspect ratio keeps cut-outs in place. An aspect or rotation
change shows a warning because the projected image itself has changed shape.

Profiles are plain JSON in `%LOCALAPPDATA%\BubbyBeam\profiles` (with a `.bak` of the previous save).

## Content surfaces (v0.3.0)

Desktop Mapping → **Content** (top-right switch). Content is drawn by the GPU *under* your cut-outs.

| Feature | How |
|---|---|
| Add | *Add picture…* (copied into BubbyBeam's media folder) or a test pattern |
| Move | Drag. Snaps to screen edges, centre lines and other content corners (orange guides). Hold **Alt** to stop snapping. |
| Resize | *Corners: Resize* — drag a corner; size changes about the centre and the shape/perspective is kept |
| Perspective | *Corners: Perspective* — drag each corner on its own (true projective corner pin). **Ctrl** while dragging swaps mode. Folding a corner past another is refused. |
| Rotate | Round knob above the top edge (Shift snaps to 15°) or ↺/↻ 15° buttons |
| Bend (mesh) | Advanced → *Bend with a grid of points*, 2×2 … 8×8; drag white points |
| Shape | Rectangle, Triangle, Circle, Free shape. Triangle/free-shape points are editable in Advanced (double-click edge = add, Alt+click = remove). The shape bends with the content. |
| Crop / See-through | Sliders (one undo step per drag) |
| Layers | Forward/Backward buttons or Page Up/Page Down |
| Straighten | Removes perspective and bending, keeps centre and size |
| Replace picture | New content in the same spot; shape, warp and position stay |

How it works: corner pin = homography (unit square → quad); the GPU draws a 24×24 grid of exactly mapped points
so the picture is perspective-correct. Mesh = bilinear between control points. Shapes are rasterised into a
small mask texture in the content's own coordinates.

## Animated and live content (v0.4.0)

| Source | How it works | Controls |
|---|---|---|
| GIF | Decoded and composited once (disposal methods honoured; downscaled if > 96 MB), one GPU texture updated per frame | play/pause, loop, speed, seek |
| Video (MP4, MOV, M4V, MKV, AVI, WMV, WebM) | Media Foundation Media Engine, hardware decoding straight into the render device; audio through the default speakers | play/pause, loop, speed 0.25–3×, seek, volume, mute, autoplay |
| Live app window | Windows.Graphics.Capture (supported OS API, no injection); copied into a texture each new frame | — (display-only) |

All three work on every surface type with perspective, mesh bending, crop, shapes, opacity and layers, and can be
swapped (*Replace … with a file / an app window*) without touching the surface.
Animated content is redrawn by a high-resolution frame pacer only while it is visible; with only still content
nothing runs. Limits and the frame-rate cap are in Settings.

## Not built yet
Multiple projector outputs, Bezier masks, soft-edge blending between projectors, input forwarding to live windows.
