# BubbyBeam — Beginner Guide

## Before you start

1. Connect the projector to your PC.
2. Press **Win + P** and choose **Extend**. The projector must be a second screen, not a copy of your main screen.
3. Start BubbyBeam.

## Set up your cut-outs (about 5 minutes)

Open **Desktop Mapping**. The row of steps at the top shows where you are; a tick means done.

1. **Choose projector** — pick it in the *Projector* box on the right. Not sure which is which?
   Click **Which screen is which?** — every screen shows a big number for a few seconds.
2. **Check the picture** — the big picture in the middle shows what is on the projector right now.
3. **Draw around objects** — pick a tool on the left:
   - **Box** — drag over a desk or monitor. Hold Shift for a square.
   - **Oval** — lamps, clocks, round things.
   - **Points** — click around the corners of an odd shape. Click the first point (or press Enter) to finish.
     Backspace removes the last point, Esc cancels.
   - **Trace** — hold the mouse button and draw around the object.
4. **Check on the wall** — click this step. Projection turns on. Look at the wall: black areas should cover your objects.
   Fix them in the picture — the wall updates while you drag:
   - **Select** tool, then drag a cut-out to move it.
   - Drag the square corners to resize, the round knob to rotate (Shift snaps to 15°).
   - Arrow keys nudge by 1 pixel (Shift + arrow: 10 pixels).
   - **Soft edge** slider blurs the border so it blends in.
   Click **Check on the wall** again when it looks right.
5. **Save** — happens automatically a moment after each change.
6. **Turn on** — projection stays on even when you close the window.

Mistake? **Ctrl + Z** undoes, **Ctrl + Y** redoes. **Delete** removes the selected cut-out. **Ctrl + D** duplicates it.

Lock a cut-out (padlock icon in the list) so it cannot be moved by accident. The eye icon hides it for a moment.

## Put pictures on the wall (Content)

1. Desktop Mapping → click **Content** at the top right.
2. **Add picture…** or click a test pattern. It appears in the middle of the projector.
3. Drag it where you want it. Orange lines show when it lines up with the screen edges or centre.
4. Drag a square corner to make it bigger or smaller.
5. Want it to look tilted, like it hangs at an angle? Choose **Corners: Perspective** and drag each corner to
   match the real wall or object.
6. Turn projection on to see it on the wall. Cut-outs always stay on top of pictures.

**Straighten** undoes perspective. **Undo** works here too.

## Videos, GIFs and live app windows

- **Add picture, GIF or video…** — GIFs animate; videos play with sound (unless you mute them).
  Videos are played from where they are saved, so don't move the file afterwards.
- **Add app window…** — pick any open app (a browser, a player, a dashboard). The projector shows a live copy;
  the real app stays where it is. You can't click the projected copy — use the real window.
- Select the item to see **Play / Pause**, the timeline, **Loop**, speed, **Mute** and volume.
- If an app is closed, BubbyBeam waits and reconnects when you open it again. Some apps (for example streaming
  services with protected video) don't allow capture; BubbyBeam tells you instead of showing a black box silently.
- Settings → *Videos, GIFs and live windows* sets the smoothness (15/30/60 fps) and how many can run at once.

## Everyday use

- Close the window: BubbyBeam keeps running in the tray (bottom-right, near the clock). The first time, a message reminds you.
- Click the tray icon to open BubbyBeam again.
- To quit completely: right-click the tray icon → **Exit BubbyBeam**. Nothing is left running.

## Clicks inside cut-outs

By default, clicking a black cut-out does nothing. This stops you clicking desktop icons or windows hidden behind it.
Turn it off in **Settings → Block clicks inside cut-outs**, or from the tray menu.

## Emergency

**Ctrl + Alt + Shift + B** hides every cut-out and lets the mouse go through everywhere. Press again to bring them back.
The tray menu has the same switch. A red bar in the window reminds you while it is on.

## Games and videos

- Windowed and **borderless** full-screen games: cut-outs show on top.
- **Exclusive** full-screen games take over the screen; Windows shows no overlays on top of them. Switch the game
  to *Borderless* or *Windowed full-screen* in its video settings.
- Videos and browsers: cut-outs show on top.

## Several rooms or setups

**Profiles** keeps one setup per room or arrangement. *Duplicate* makes a copy to experiment with.

Every day BubbyBeam starts, it copies your profiles to `%LocalAppData%\BubbyBeam\backups\<date>` (the last 14 days
are kept). To get an older version back, close BubbyBeam and copy that day's `.json` file into
`%LocalAppData%\BubbyBeam\profiles`. Uninstalling keeps profiles, pictures, backups and settings unless you tick
*Also delete my profiles and settings* and confirm.

If Windows or an installer asks running apps to close, BubbyBeam saves first. If it was only an installer (you stay
signed in), BubbyBeam starts itself again in the tray. If the sign-out is cancelled, it keeps running.

## Decorate the wall (Wall Illusion Studio)

1. Open **Wall Illusion Studio** and choose a mode: **Wall Illusion** (a rendered wall fills the projector) or
   **Hybrid** (your desktop stays, frames and shadows are added).
2. Pick a wall material and colour; set the light direction and strength — the projector updates live.
3. **Add framed picture…** — choose a picture, GIF or video. It goes to a free spot and swings onto its nail.
4. Change frame style, mat and glass per picture; **Free spot** moves it somewhere free, **Nudge** gives it a push.
5. **Add clock** hangs a live clock; **Add shelf** a wooden shelf. Cut-outs always stay on top.
6. **Move things right there:** the Studio page has its own wall editor. Drag a picture to move it (it swings when
   you let go), drag a corner to resize. Mouse wheel zooms in, middle button (or Space + drag) moves the view, **0** fits.
   **Remove** takes anything off the wall (Ctrl+Z brings it back). Some frames show their **hanging wire** — switch
   **Wire** on or off per picture.
7. **Bump them:** while projecting, if your mouse runs into a framed picture, clock or shelf it stops there like at a
   real object and the picture swings. Hold a mouse button to pass (e.g. while dragging a window). Turn this off in
   Settings › *Pictures are solid*.
8. **Use the apps in frames:** switch on **Control apps in frames** (Studio › Mode card, or Settings). Point at a live
   window on the wall and click, scroll or type — it goes to the real window, like a second monitor. Those frames are
   not solid then. Click inside a frame to type in it; click anywhere else to type normally again. Scrolling works
   with the wheel; if the real window is covered by others, it scrolls with arrow keys instead. Most apps work
   (Firefox, Explorer, many others); a few ignore clicks that don't come from the real screen.
   While this is on, framed apps are moved just past a corner of the projector screen (only a few pixels stay on
   it) so Discord, Chrome and other Chromium apps keep drawing and taking clicks even when other windows would
   cover them. They go back where they were when projection stops.
9. **Make a small window sharp:** under a framed app press **Sharp: fit app to frame**. The real window is resized to
   the frame's size on the projector so it draws its text for that size (nothing is shrunk). **Undo size** puts it back.

### Effects, music and 3D

- **Effects and 3D** card: pick one of 24 live effects (plasma, aurora, fire, synthwave, digital rain, equalizer …).
  **Add in a frame** hangs it; **Fill the wall** puts it behind everything. Under each effect: colours, speed, size and
  **Music** (pulse with what your PC is playing). ♪ effects always follow the music.
- **Add 3D model…** shows a `.glb`, `.obj` or `.stl` model, lit and slowly turning (turn speed, tilt, shine adjustable).
- Effects and models can also be placed anywhere in **Desktop Mapping › Content**.
- Music sync listens to the PC's own sound output (no microphone). Only loudness levels are used, in memory; nothing
  is recorded or sent.

### Order of cut-outs

The cut-out list shows the top-most first. Drag a row up or down, or use **Forward** / **Backward**. A neon light
higher in the list shines over the cut-outs below it.

### Neon lights (e.g. around your desk)

1. In **Desktop Mapping › Cut-outs**, trace the desk (or TV, shelf, any shape). While you trace, the line and a
   crosshair also show **on the projector**, so you can see exactly where you are on the real wall.
2. In **Wall Illusion Studio › Neon lights**, switch **Neon** on for that cut-out. Choose Solid, Breathe, Rainbow,
   Chase or Music, the colours, glow and speed.
3. **Light only** turns the shape into just a glowing line (no black cut-out, clicks pass through).

### A browser video freezes when you switch apps

Browsers stop drawing a window that is completely covered by other windows. BubbyBeam can only show what the app
draws, so the projected video stops. Firefox: press **Fix for Firefox…** (under the picture in the Studio, in Desktop
Mapping › Content, or in Settings). It asks first, adds three lines to Firefox's settings (keep drawing when covered,
no Windows efficiency mode, keep decoding background video), and can be undone in Settings. If you used the 0.8 fix,
press it once more — it adds only the new lines. Restart Firefox afterwards. YouTube's own "Video paused. Continue
watching?" is the website, not Firefox: click it (with *Control apps in frames* you can click it on the wall). Chrome/Edge: start them with `--disable-features=CalculateNativeWinOcclusion`, or keep a
small part of the browser window visible.

## Calibrate with your iPhone (optional)

1. Open **Calibration** and read the two one-time notes (iPhone certificate, Windows Firewall).
2. Press **Start calibration**. Scan the QR code with the iPhone **Camera** app and tap the link.
3. First time only: the page shows how to install the BubbyBeam certificate and switch it on in
   *Settings › General › About › Certificate Trust Settings*. Then tap **Check again**.
4. Tap **Start camera**. **Hold the phone sideways (landscape).** Aim so the whole projected picture and a little
   wall around it are visible; stand about 1 m to the side of the projector. If it still does not fit, tap
   **Wider view (0.5×)** on the phone (iPhones with an ultra-wide camera).
5. On the PC press **Take calibration pictures** and hold still for about 8 seconds.
6. Check the cyan outline (drag the dots if needed), tick the suggested cut-outs you want, press **Apply**.
   Everything stops and the pictures are deleted; only the shapes are kept.

## Speed and quality

**Settings › Quality**: *Light* (lightest on your PC), *Balanced* (default) or *High* (smoothest video, full-detail wall on
4K projectors). If videos or live windows make frames slow, BubbyBeam lowers their frame rate by itself and raises it
again later — your desktop stays smooth. Diagnostics shows when that happens.

## If something looks wrong

- Yellow bar saying the projector *shape changed*: the projector resolution or rotation changed. Check your cut-outs.
- Projector unplugged: BubbyBeam waits and puts the cut-outs back when it returns.
- **Diagnostics** shows what BubbyBeam is doing and has a **Copy report** button.
- **Safe start:** if BubbyBeam closed unexpectedly twice right after starting, it opens without starting the projection
  and says so on Home. Your setups are unchanged; press **Start projection** when ready. You can also start it this
  way on purpose with `BubbyBeam.exe --safe`.
