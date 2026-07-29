using System.Security.Cryptography;
using System.Text;

namespace ContextLayer.Storage;

/// <summary>Pure helpers for whitespace-normalizing content and content-addressing it.</summary>
public static class TextNormalizer
{
    /// <summary>Collapse all whitespace runs to single spaces and trim. Stable across
    /// re-captures of the same page whose incidental spacing wobbles.</summary>
    public static string Normalize(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return string.Empty;
        var sb = new StringBuilder(content.Length);
        var inWs = false;
        foreach (var ch in content)
        {
            if (char.IsWhiteSpace(ch))
            {
                inWs = true;
                continue;
            }
            if (inWs && sb.Length > 0) sb.Append(' ');
            inWs = false;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>SHA-256 hex of the normalized content. Empty content still hashes
    /// (title-only snapshots dedup on their empty body + differing titles are fine
    /// because the caller mixes title into the content it hashes when body is empty).</summary>
    public static string Hash(string normalized)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
