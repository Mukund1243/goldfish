using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ContextLayer.Storage;

namespace ContextLayer.Retrieval;

/// <summary>Anthropic Messages API via raw HttpClient. The assembled prompt is exactly
/// what the "Show exact prompt" expander displays — that verbatim string IS the
/// see-what-leaves-the-machine feature.</summary>
public static class Llm
{
    const string Model = "claude-sonnet-4-6";
    const int CurrentClip = 3000;
    const int HistoryClip = 1200;
    const int TotalCap = 12000;

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    static readonly string System =
        "You are a context-aware Windows assistant. Answer using the CURRENT CONTEXT " +
        "and HISTORY blocks. Be concise. If the context doesn't contain the answer, say so.";

    static string Clip(string? s, int max) =>
        string.IsNullOrEmpty(s) ? string.Empty : (s.Length <= max ? s : s[..max]);

    public static string BuildPrompt(Retrieved r, string question)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## CURRENT CONTEXT");
        if (r.Current is { } c)
        {
            sb.AppendLine($"[{c.App} — \"{c.WindowTitle}\" — {c.Url}]");
            sb.AppendLine(Clip(c.Content, CurrentClip));
        }
        else sb.AppendLine("(none)");

        sb.AppendLine();
        sb.AppendLine("## HISTORY (top matches from local memory)");
        if (r.History.Count == 0) sb.AppendLine("(no matches)");
        var i = 1;
        foreach (var h in r.History)
        {
            sb.AppendLine($"[{i}] {h.App} — \"{h.WindowTitle}\" — {h.Url} — {h.SightingCount}x");
            sb.AppendLine(Clip(h.Content, HistoryClip));
            i++;
        }

        sb.AppendLine();
        sb.AppendLine("## QUESTION");
        sb.AppendLine(question);

        var full = sb.ToString();
        return full.Length <= TotalCap ? full : full[..TotalCap];
    }

    public static IReadOnlyList<long> InjectedIds(Retrieved r)
    {
        var ids = new List<long>();
        if (r.Current is { } c) ids.Add(c.Id);
        ids.AddRange(r.History.Select(h => h.Id));
        return ids;
    }

    /// <summary>Returns the model's answer text, or a friendly error string (never throws).</summary>
    public static async Task<string> AskAsync(string prompt)
    {
        var apiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
            return "ANTHROPIC_API_KEY is not set. Set it and restart to enable answers.";

        try
        {
            var body = new
            {
                model = Model,
                max_tokens = 1024,
                system = System,
                messages = new[] { new { role = "user", content = prompt } }
            };
            using var req = new HttpRequestMessage(HttpMethod.Post,
                "https://api.anthropic.com/v1/messages");
            req.Headers.Add("x-api-key", apiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
            req.Content = JsonContent.Create(body);

            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return $"LLM error {(int)resp.StatusCode}: {Trim(raw)}";

            return ParseText(raw);
        }
        catch (TaskCanceledException) { return "LLM request timed out. Try again."; }
        catch (Exception ex) { return $"LLM request failed: {ex.Message}"; }
    }

    static string Trim(string s) => s.Length <= 300 ? s : s[..300];

    static string ParseText(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("content", out var content))
                return "LLM returned an unexpected response.";
            var sb = new StringBuilder();
            foreach (var block in content.EnumerateArray())
                if (block.TryGetProperty("type", out var t) && t.GetString() == "text")
                    sb.Append(block.GetProperty("text").GetString());
            var s = sb.ToString();
            return string.IsNullOrWhiteSpace(s) ? "(empty answer)" : s;
        }
        catch (Exception ex) { return $"Could not parse LLM response: {ex.Message}"; }
    }
}
