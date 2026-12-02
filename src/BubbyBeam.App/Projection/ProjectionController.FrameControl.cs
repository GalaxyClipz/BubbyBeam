using System.Runtime.InteropServices;
using BubbyBeam.App.Rendering;
using BubbyBeam.App.Services;
using BubbyBeam.Core.Geometry;
using BubbyBeam.Core.Mapping;
using BubbyBeam.Core.Studio;

namespace BubbyBeam.App.Projection;

/// <summary>
/// "Control apps in frames": a live window shown on the wall can be used like a second monitor. While the pointer is
/// over it, clicks, the scroll wheel and typing are sent to the real window (as normal window messages — no code is
/// injected into the other app). Uses low-level mouse/keyboard hooks that only exist while the option is on and
/// something controllable is projected; everything outside such a frame passes through untouched.
/// </summary>
public sealed partial class ProjectionController
{
    private delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public PT Pt; public uint MouseData, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct KBDLLHOOKSTRUCT { public uint Vk, Scan, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr h, ref PT p);
    [DllImport("user32.dll")] private static extern IntPtr ChildWindowFromPointEx(IntPtr h, PT p, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    // CharSet.Unicode is required: without it .NET hands Windows a 1-byte-per-char buffer and ToUnicode writes 2-byte
    // chars into it, corrupting the heap (the app died with 0xC0000374 after typing in a frame).
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ToUnicode(uint vk, uint scan, byte[] state, [Out] char[] buf, int size, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT value, int size);

    private const uint WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const uint WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_LBUTTONDBLCLK = 0x203,
        WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205, WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_MOUSEWHEEL = 0x20A, WM_MOUSEHWHEEL = 0x20E;

    private IntPtr _mouseHook, _keyHook;
    private HookProc? _mouseProc, _keyProc;            // kept alive while hooked
    private FrameTarget? _hover, _pressed;
    /// <summary>The framed app that gets typing: set by clicking in a frame, cleared by clicking anywhere else.</summary>
    private FrameTarget? _keyTarget;
    private int _buttons;                              // MK_ flags we have forwarded as "down"
    private uint _lastDownTime; private PT _lastDownPt;

    /// <summary>Where a screen point lands inside a controlled window.</summary>
    internal readonly record struct FrameTarget(IntPtr Top, IntPtr Hwnd, PT Client, PT Screen);

    /// <summary>Messages forwarded to framed apps (tests, diagnostics).</summary>
    public int ForwardedInputs { get; private set; }

    public bool IsFrameControlActive => _mouseHook != IntPtr.Zero;

    private bool IsControllable(Surface s) =>
        s.Visible && s.SourceId is Guid id && Profile.Sources.Any(x => x.Id == id && x.Kind == SourceKind.Window);

    private void UpdateFrameControl()
    {
        bool want = IsProjecting && !IsBypassed && TargetDisplay != null && Settings.ControlAppsInFrames && Profile.Surfaces.Any(IsControllable);
        if (want && _mouseHook == IntPtr.Zero)
        {
            _mouseProc = MouseHook; _keyProc = KeyHook;
            var mod = GetModuleHandle(null);
            _mouseHook = SetWindowsHookEx(14 /* WH_MOUSE_LL */, _mouseProc, mod, 0);
            _keyHook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _keyProc, mod, 0);
            if (_mouseHook == IntPtr.Zero) Log.Warn($"Control apps in frames: mouse hook failed ({Marshal.GetLastWin32Error()}).");
            else Log.Info("Control apps in frames: on.");
        }
        else if (!want && _mouseHook != IntPtr.Zero) StopFrameControl();
        UpdateParking(want);
    }

    private void StopFrameControl()
    {
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook);
        _mouseHook = _keyHook = IntPtr.Zero;
        _hover = _pressed = _keyTarget = null; _buttons = 0;
    }

    /// <summary>
    /// The controllable window under a physical screen point on the projector, or null. Uses the picture's resting
    /// position (a swinging frame is close enough). Internal for tests.
    /// </summary>
    internal FrameTarget? HitFrame(int x, int y)
    {
        if (TargetDisplay is not { } d || _surfaceWindow is not { } win) return null;
        var n = new Vec2((x - d.X) / (double)d.Width, (y - d.Y) / (double)d.Height);
        if (n.X < 0 || n.Y < 0 || n.X > 1 || n.Y > 1) return null;
        var surfaces = Profile.Surfaces;
        for (int i = surfaces.Count - 1; i >= 0; i--)
        {
            var s = surfaces[i];
            if (!s.Visible) continue;
            var uv = SurfaceGeometry.Inverse(s, n);
            if (uv == null)
            {
                // The frame moulding of a controllable picture is part of it too (no click falls through to the desktop).
                if (s.Frame != null && FrameGeometry.CanFrame(s) && PolygonMath.Contains(FrameGeometry.OuterCorners(s, d.Width, d.Height), n))
                    return null;
                continue;
            }
            if (!IsControllable(s) || win.Dynamic(s.SourceId!.Value) is not WindowCaptureSource cap) return null;   // something else on top
            var hwnd = cap.Hwnd;
            if (hwnd == IntPtr.Zero || DwmGetWindowAttribute(hwnd, 9 /* EXTENDED_FRAME_BOUNDS */, out var r, Marshal.SizeOf<RECT>()) != 0) return null;
            var c = s.Crop.Sanitized();
            double u = c.Left + uv.Value.X * (1 - c.Left - c.Right), v = c.Top + uv.Value.Y * (1 - c.Top - c.Bottom);
            var screen = new PT { X = r.L + (int)Math.Round(u * (r.R - r.L)), Y = r.T + (int)Math.Round(v * (r.B - r.T)) };
            // Deepest visible child under that point (some apps draw content in a child window).
            IntPtr target = hwnd;
            var client = screen;
            ScreenToClient(target, ref client);
            for (int depth = 0; depth < 8; depth++)
            {
                var child = ChildWindowFromPointEx(target, client, 0x1 | 0x4 /* skip invisible, transparent */);
                if (child == IntPtr.Zero || child == target) break;
                target = child;
                client = screen;
                ScreenToClient(target, ref client);
            }
            return new FrameTarget(hwnd, target, client, screen);
        }
        return null;
    }

    private static IntPtr MakeLParam(int x, int y) => (IntPtr)((y << 16) | (x & 0xFFFF));

    private IntPtr MouseHook(int code, IntPtr w, IntPtr l)
    {
        if (code < 0) return CallNextHookEx(_mouseHook, code, w, l);
        try
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
            uint msg = (uint)w;
            var hit = HitFrame(m.Pt.X, m.Pt.Y);
            _hover = hit;
            // A press that started in a frame keeps going to that window until released (drag-select, sliders).
            var t = msg is WM_LBUTTONUP or WM_RBUTTONUP or WM_MBUTTONUP or WM_MOUSEMOVE && _pressed is { } p
                ? p with { Client = ClientOf(p.Hwnd, hit?.Screen ?? m.Pt, p), Screen = hit?.Screen ?? p.Screen } : hit;
            if (t is not { } tg)
            {
                // A click outside every frame gives the keyboard back to Windows (like clicking another monitor).
                if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN) _keyTarget = null;
                return CallNextHookEx(_mouseHook, code, w, l);
            }
            var lp = MakeLParam(tg.Client.X, tg.Client.Y);
            switch (msg)
            {
                case WM_MOUSEMOVE:
                    PostMessage(tg.Hwnd, WM_MOUSEMOVE, (IntPtr)_buttons, lp);
                    return CallNextHookEx(_mouseHook, code, w, l);       // the real pointer still moves
                case WM_LBUTTONDOWN:
                {
                    bool dbl = m.Time - _lastDownTime <= GetDoubleClickTime() && Math.Abs(m.Pt.X - _lastDownPt.X) < 6 && Math.Abs(m.Pt.Y - _lastDownPt.Y) < 6;
                    _lastDownTime = dbl ? 0 : m.Time; _lastDownPt = m.Pt;
                    _buttons |= 0x1; _pressed = tg; _keyTarget = tg;
                    PostMessage(tg.Hwnd, WM_MOUSEMOVE, IntPtr.Zero, lp);
                    PostMessage(tg.Hwnd, dbl ? WM_LBUTTONDBLCLK : WM_LBUTTONDOWN, (IntPtr)_buttons, lp);
                    break;
                }
                case WM_LBUTTONUP: _buttons &= ~0x1; PostMessage(tg.Hwnd, msg, (IntPtr)_buttons, lp); break;
                case WM_RBUTTONDOWN: _buttons |= 0x2; _pressed = tg; PostMessage(tg.Hwnd, msg, (IntPtr)_buttons, lp); break;
                case WM_RBUTTONUP: _buttons &= ~0x2; PostMessage(tg.Hwnd, msg, (IntPtr)_buttons, lp); break;
                case WM_MBUTTONDOWN: _buttons |= 0x10; _pressed = tg; PostMessage(tg.Hwnd, msg, (IntPtr)_buttons, lp); break;
                case WM_MBUTTONUP: _buttons &= ~0x10; PostMessage(tg.Hwnd, msg, (IntPtr)_buttons, lp); break;
                case WM_MOUSEWHEEL or WM_MOUSEHWHEEL:
                    Wheel(tg, msg == WM_MOUSEHWHEEL, (short)(m.MouseData >> 16));
                    break;
                default: return CallNextHookEx(_mouseHook, code, w, l);
            }
            if (_buttons == 0) _pressed = null;
            ForwardedInputs++;
            return (IntPtr)1;                                            // swallowed: nothing below the frame gets it
        }
        catch (Exception ex)
        {
            Log.Error("Frame control (mouse)", ex);
            return CallNextHookEx(_mouseHook, code, w, l);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(PT p);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);

    private readonly Dictionary<IntPtr, RECT> _savedWindowRects = new();

    /// <summary>
    /// Sharpest way to show an app small: make the real window as big (in pixels) as its frame on the projector, so the
    /// app lays out and draws its text for that size and nothing has to be shrunk. Returns a message if it can't.
    /// </summary>
    public string? FitWindowToFrame(Guid surfaceId)
    {
        var s = Profile.Surfaces.FirstOrDefault(x => x.Id == surfaceId);
        if (s?.SourceId is not Guid sid || _surfaceWindow?.Dynamic(sid) is not WindowCaptureSource cap || cap.Hwnd == IntPtr.Zero)
            return "Start projecting first, with this app window open.";
        var (dw, dh) = DisplaySize;
        var (pw, ph) = FrameGeometry.PixelSize(s, dw, dh);
        var c = s.Crop.Sanitized();
        // The frame shows only the uncropped part: grow the window so that part matches the frame.
        int w = (int)Math.Round(pw / Math.Max(0.1, 1 - c.Left - c.Right)), h = (int)Math.Round(ph / Math.Max(0.1, 1 - c.Top - c.Bottom));
        if (w < 360 || h < 240)
        {
            // Too small for most apps to lay out: use the smallest usable size with the frame's shape.
            double k = Math.Max(360.0 / Math.Max(1, w), 240.0 / Math.Max(1, h));
            w = (int)(w * k); h = (int)(h * k);
        }
        var hwnd = cap.Hwnd;
        if (IsZoomed(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
        if (!GetWindowRect(hwnd, out var r)) return "That window is gone.";
        _savedWindowRects.TryAdd(hwnd, r);
        // Window rect includes invisible resize borders; the captured image is the visible frame bounds.
        int extraW = 0, extraH = 0;
        if (DwmGetWindowAttribute(hwnd, 9, out var vis, Marshal.SizeOf<RECT>()) == 0)
        { extraW = (r.R - r.L) - (vis.R - vis.L); extraH = (r.B - r.T) - (vis.B - vis.T); }
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, w + extraW, h + extraH, 0x0002 | 0x0004 | 0x0010 /* NOMOVE|NOZORDER|NOACTIVATE */);
        Log.Info($"Window fitted to frame: {w}×{h} px.");
        return null;
    }

    public void RestoreWindowSize(Guid surfaceId)
    {
        var s = Profile.Surfaces.FirstOrDefault(x => x.Id == surfaceId);
        if (s?.SourceId is not Guid sid || _surfaceWindow?.Dynamic(sid) is not WindowCaptureSource cap) return;
        if (_savedWindowRects.Remove(cap.Hwnd, out var r))
            SetWindowPos(cap.Hwnd, IntPtr.Zero, r.L, r.T, r.R - r.L, r.B - r.T, 0x0004 | 0x0010);
    }
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);

    /// <summary>
    /// Wheel messages carry screen coordinates. Browsers check which window is really under that point and ignore the
    /// wheel when another window covers theirs (tested with Firefox). Then scroll with arrow keys instead (3 per notch,
    /// like the wheel's 3 lines).
    /// </summary>
    private void Wheel(FrameTarget tg, bool horizontal, short delta)
    {
        var under = WindowFromPoint(tg.Screen);
        bool visible = under != IntPtr.Zero && GetAncestor(under, 2 /* GA_ROOT */) == tg.Top;
        if (visible)
        {
            PostMessage(tg.Top, horizontal ? WM_MOUSEHWHEEL : WM_MOUSEWHEEL, (IntPtr)(int)(((uint)(ushort)delta << 16) | (uint)_buttons), MakeLParam(tg.Screen.X, tg.Screen.Y));
            return;
        }
        int vk = horizontal ? (delta > 0 ? 0x27 : 0x25) : (delta > 0 ? 0x26 : 0x28);    // right/left, up/down
        int steps = Math.Clamp(Math.Abs(delta) / 40, 1, 9);                               // 120 per notch → 3 keys
        IntPtr down = (IntPtr)(1 | (0x48 << 16) | (1 << 24)), up = (IntPtr)unchecked((int)(1 | (0x48 << 16) | (1 << 24) | 0xC0000000));
        for (int i = 0; i < steps; i++) { PostMessage(tg.Hwnd, WM_KEYDOWN, (IntPtr)vk, down); PostMessage(tg.Hwnd, WM_KEYUP, (IntPtr)vk, up); }
    }

    private static PT ClientOf(IntPtr hwnd, PT screen, FrameTarget fallback)
    {
        var c = screen;
        return ScreenToClient(hwnd, ref c) ? c : fallback.Client;
    }

    private readonly byte[] _keyState = new byte[256];
    private readonly char[] _chars = new char[8];

    private IntPtr KeyHook(int code, IntPtr w, IntPtr l)
    {
        if (code < 0 || _keyTarget is not { } tg) return CallNextHookEx(_keyHook, code, w, l);
        try
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(l);
            uint vk = k.Vk;
            // Modifiers, Windows keys and Alt combinations stay with Windows (Alt+Tab, Win, the emergency hotkey).
            if (vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C or 0x14 or 0x90) return CallNextHookEx(_keyHook, code, w, l);
            bool alt = (k.Flags & 0x20) != 0, up = (k.Flags & 0x80) != 0;
            if (alt) return CallNextHookEx(_keyHook, code, w, l);
            bool ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
            var lp = (IntPtr)(int)(1 | (k.Scan << 16) | ((k.Flags & 1) << 24) | (up ? 0xC0000000u : 0));
            int n = 0;
            if (!ctrl && vk is not (0x08 or 0x09 or 0x0D or 0x1B))
            {
                Array.Clear(_keyState);
                foreach (var mk in new[] { 0x10, 0xA0, 0xA1 }) if ((GetAsyncKeyState(mk) & 0x8000) != 0) _keyState[mk] = 0x80;
                if (Win32KeyToggled(0x14)) _keyState[0x14] = 0x01;
                _keyState[vk & 0xFF] = 0x80;
                n = ToUnicode(vk, k.Scan, _keyState, _chars, _chars.Length, 0x4 /* don't change keyboard state */);
            }
            if (n > 0)
            {
                // Printable: send the character only (sending the key too would type it twice).
                if (!up) for (int i = 0; i < n; i++) PostMessage(tg.Hwnd, WM_CHAR, (IntPtr)_chars[i], lp);
            }
            else PostMessage(tg.Hwnd, up ? WM_KEYUP : WM_KEYDOWN, (IntPtr)(int)vk, lp);
            ForwardedInputs++;
            return (IntPtr)1;
        }
        catch (Exception ex)
        {
            Log.Error("Frame control (keyboard)", ex);
            return CallNextHookEx(_keyHook, code, w, l);
        }
    }

    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    private static bool Win32KeyToggled(int vk) => (GetKeyState(vk) & 1) != 0;
}
