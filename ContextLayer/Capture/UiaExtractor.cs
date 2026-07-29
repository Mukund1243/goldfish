using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace ContextLayer.Capture;

public record Extracted(string Content, string? Url);

/// <summary>FlaUI UIA text extraction with a hard timeout and a fallback chain:
/// TextPattern → capped tree walk → nothing (caller keeps title-only). Runs on the
/// worker thread; every call is wrapped so a hung app can never freeze the app.</summary>
public sealed class UiaExtractor : IDisposable
{
    const int MaxChars = 20000;
    const int WalkDepth = 4;
    const int WalkCount = 300;

    readonly UIA3Automation _automation = new();

    /// <summary>Extract with a timeout. Returns null on timeout or when nothing useful
    /// was found (caller then stores a title-only snapshot).</summary>
    public async Task<Extracted?> ExtractAsync(IntPtr hwnd, string app, int timeoutMs = 1500)
    {
        var work = Task.Run(() => Extract(hwnd, app));
        var done = await Task.WhenAny(work, Task.Delay(timeoutMs)).ConfigureAwait(false);
        if (done != work) return null; // timed out
        try { return work.Result; }
        catch (Exception ex) { Trace.WriteLine($"[uia] extract error: {ex.Message}"); return null; }
    }

    Extracted? Extract(IntPtr hwnd, string app)
    {
        var isEdge = app == "msedge.exe";
        var window = _automation.FromHandle(hwnd);
        if (window == null) return null;

        var url = isEdge ? ReadEdgeUrl(window) : null;

        var text = TryTextPattern(window)
                   ?? Retry(() => TryTextPattern(window), isEdge) // Chromium lazy a11y tree
                   ?? TryTreeWalk(window);

        var selection = TrySelection(window);
        if (!string.IsNullOrWhiteSpace(selection))
            text = string.IsNullOrWhiteSpace(text)
                ? "[SELECTED] " + selection
                : text + "\n[SELECTED] " + selection;

        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(url))
            return null;

        return new Extracted(text ?? string.Empty, url);
    }

    static string? Retry(Func<string?> f, bool enabled)
    {
        if (!enabled) return null;
        Thread.Sleep(300);
        return f();
    }

    string? TryTextPattern(AutomationElement window)
    {
        try
        {
            var focused = _automation.FocusedElement();
            var target = NearestWithText(focused) ?? NearestWithText(window);
            if (target == null) return null;
            var tp = target.Patterns.Text.PatternOrDefault;
            if (tp == null) return null;
            var s = tp.DocumentRange.GetText(MaxChars);
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        catch { return null; }
    }

    AutomationElement? NearestWithText(AutomationElement? el)
    {
        var cur = el;
        for (var i = 0; i < 6 && cur != null; i++)
        {
            if (cur.Patterns.Text.IsSupported) return cur;
            try { cur = cur.Parent; } catch { break; }
        }
        return null;
    }

    string? TrySelection(AutomationElement window)
    {
        try
        {
            var focused = _automation.FocusedElement();
            var tp = focused?.Patterns.Text.PatternOrDefault;
            var ranges = tp?.GetSelection();
            if (ranges == null || ranges.Length == 0) return null;
            var s = ranges[0].GetText(MaxChars);
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        catch { return null; }
    }

    string? TryTreeWalk(AutomationElement window)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            var count = 0;
            void Recurse(AutomationElement el, int depth)
            {
                if (depth > WalkDepth || count > WalkCount) return;
                foreach (var child in el.FindAllChildren())
                {
                    if (count > WalkCount) return;
                    count++;
                    try
                    {
                        var ct = child.ControlType;
                        if (ct is ControlType.Edit or ControlType.Document)
                        {
                            var v = child.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault;
                            if (!string.IsNullOrWhiteSpace(v)) sb.Append(v).Append(' ');
                        }
                        else if (ct is ControlType.Text or ControlType.ListItem or ControlType.Button)
                        {
                            if (!string.IsNullOrWhiteSpace(child.Name)) sb.Append(child.Name).Append(' ');
                        }
                    }
                    catch { /* skip flaky element */ }
                    Recurse(child, depth + 1);
                }
            }
            Recurse(window, 0);
            var s = sb.ToString();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        catch { return null; }
    }

    string? ReadEdgeUrl(AutomationElement window)
    {
        try
        {
            var bar = window.FindFirstDescendant(cf =>
                cf.ByControlType(ControlType.Edit).And(cf.ByName("Address and search bar")));
            var v = bar?.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault;
            return string.IsNullOrWhiteSpace(v) ? null : v;
        }
        catch { return null; }
    }

    public void Dispose() => _automation.Dispose();
}
