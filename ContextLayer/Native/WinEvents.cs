using System.Runtime.InteropServices;

namespace ContextLayer.Native;

/// <summary>Push-based foreground-window detection via SetWinEventHook.</summary>
public static class WinEvents
{
    delegate void WinEventDelegate(IntPtr hook, uint evt, IntPtr hwnd,
        int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod,
        WinEventDelegate proc, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    // CRITICAL: static field. If the delegate is a local it gets GC'd and the hook
    // silently stops firing after ~a minute — the classic bug of this API.
    static WinEventDelegate? _proc;
    static IntPtr _hook;

    public static event Action<IntPtr>? ForegroundChanged;

    /// <summary>Install on the WPF main thread — out-of-context hooks require a message pump.</summary>
    public static void Install()
    {
        _proc = (_, _, hwnd, idObject, _, _, _) =>
        {
            // idObject 0 (OBJID_WINDOW) filters out caret/menu sub-object noise.
            if (hwnd != IntPtr.Zero) ForegroundChanged?.Invoke(hwnd);
        };
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT);
    }

    public static void Uninstall()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
        _proc = null;
    }
}
