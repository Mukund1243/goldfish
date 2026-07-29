using System.Runtime.InteropServices;
using System.Text;

namespace ContextLayer.Native;

public record WindowInfo(IntPtr Hwnd, string App, string Title);

public static class Focus
{
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr hProc, uint flags,
        StringBuilder exeName, ref uint size);

    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    public static string GetTitle(IntPtr hwnd)
    {
        var len = GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Exe file name (e.g. "msedge.exe"), lower-cased, or "unknown.exe".</summary>
    public static string GetExe(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return "unknown.exe";
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return "unknown.exe";
        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (!QueryFullProcessImageName(h, 0, sb, ref size)) return "unknown.exe";
            var full = sb.ToString();
            var name = full.Length == 0 ? "unknown.exe" : System.IO.Path.GetFileName(full);
            return name.ToLowerInvariant();
        }
        finally { CloseHandle(h); }
    }

    public static WindowInfo Describe(IntPtr hwnd) =>
        new(hwnd, GetExe(hwnd), GetTitle(hwnd));
}
