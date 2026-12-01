using System.Windows.Interop;
using BubbyBeam.App.Native;

namespace BubbyBeam.App.Services;

/// <summary>
/// Registers the global emergency hotkey (Ctrl+Alt+Shift+B) on a message-only window.
/// RegisterHotKey is a normal, supported API — no keyboard hooks.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int EmergencyId = 0xB0B;
    private const uint VK_B = 0x42;
    private readonly HwndSource _source;
    private bool _disposed;

    public HotkeyService()
    {
        var p = new HwndSourceParameters("BubbyBeamHotkeys") { ParentWindow = Win32.HWND_MESSAGE, WindowStyle = 0 };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
        IsRegistered = Win32.RegisterHotKey(_source.Handle, EmergencyId,
            Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_SHIFT | Win32.MOD_NOREPEAT, VK_B);
        if (!IsRegistered) Log.Warn("Emergency hotkey Ctrl+Alt+Shift+B is already used by another program. Use the tray menu instead.");
    }

    public const string EmergencyHotkeyText = "Ctrl + Alt + Shift + B";

    public bool IsRegistered { get; }

    public event EventHandler? EmergencyPressed;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY && wParam.ToInt32() == EmergencyId)
        {
            handled = true;
            EmergencyPressed?.Invoke(this, EventArgs.Empty);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (IsRegistered) Win32.UnregisterHotKey(_source.Handle, EmergencyId);
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
