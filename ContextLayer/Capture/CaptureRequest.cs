namespace ContextLayer.Capture;

/// <summary>A request to capture a specific window. reason is for the log only
/// ("foreground", "reread", "summon").</summary>
public record CaptureRequest(IntPtr Hwnd, string Reason);
