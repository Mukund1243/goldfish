namespace ContextLayer.Capture;

/// <summary>Hardcoded privacy exclusions, checked before extraction so excluded
/// content never reaches disk. Shown verbatim in the Memory window.</summary>
public static class Exclusions
{
    public static readonly string[] Apps = { "keepass", "1password", "bitwarden" };
    public static readonly string[] Domains = { "bank", "netbanking", "paypal" };
    public static readonly string[] Titles = { "inprivate", "incognito", "password" };

    /// <summary>True if this window should be skipped. url may be null pre-extraction;
    /// call again once a URL is known to catch domain matches.</summary>
    public static bool IsExcluded(string app, string? title, string? url = null)
    {
        var a = (app ?? string.Empty).ToLowerInvariant();
        if (Apps.Any(x => a.Contains(x))) return true;

        var t = (title ?? string.Empty).ToLowerInvariant();
        if (Titles.Any(x => t.Contains(x))) return true;

        var haystack = (t + " " + (url ?? string.Empty)).ToLowerInvariant();
        if (Domains.Any(x => haystack.Contains(x))) return true;

        return false;
    }
}
