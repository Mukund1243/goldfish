using ContextLayer.Capture;
using ContextLayer.Retrieval;
using ContextLayer.Storage;
using Xunit;

namespace ContextLayer.Tests;

public class TextNormalizerTests
{
    [Fact]
    public void Normalize_collapses_whitespace_runs_and_trims()
    {
        Assert.Equal("a b c", TextNormalizer.Normalize("  a\t\t b\n\n  c  "));
    }

    [Fact]
    public void Normalize_of_null_or_blank_is_empty()
    {
        Assert.Equal("", TextNormalizer.Normalize(null));
        Assert.Equal("", TextNormalizer.Normalize("   \n\t "));
    }

    [Fact]
    public void Hash_is_stable_for_equivalent_whitespace()
    {
        var a = TextNormalizer.Hash(TextNormalizer.Normalize("hello   world"));
        var b = TextNormalizer.Hash(TextNormalizer.Normalize("hello\nworld"));
        Assert.Equal(a, b);
    }

    [Fact]
    public void Hash_differs_for_different_content()
    {
        var a = TextNormalizer.Hash(TextNormalizer.Normalize("alpha"));
        var b = TextNormalizer.Hash(TextNormalizer.Normalize("beta"));
        Assert.NotEqual(a, b);
    }
}

public class SanitizeQueryTests
{
    [Theory]
    [InlineData("C#", "\"C#\"")]
    [InlineData("don't", "\"don't\"")]
    [InlineData("-flag", "\"-flag\"")]
    [InlineData("hailo datasheet", "\"hailo\" AND \"datasheet\"")]
    public void Wraps_each_term_in_quotes(string input, string expected)
    {
        Assert.Equal(expected, Retriever.SanitizeQuery(input));
    }

    [Fact]
    public void Empty_input_yields_empty_string()
    {
        Assert.Equal("", Retriever.SanitizeQuery(""));
        Assert.Equal("", Retriever.SanitizeQuery("   "));
        Assert.Equal("", Retriever.SanitizeQuery(null));
    }

    [Fact]
    public void Embedded_quotes_are_doubled()
    {
        Assert.Equal("\"a\"\"b\"", Retriever.SanitizeQuery("a\"b"));
    }
}

public class ExclusionTests
{
    [Theory]
    [InlineData("1password.exe", "vault", null, true)]
    [InlineData("keepass.exe", "db", null, true)]
    [InlineData("msedge.exe", "My InPrivate window", null, true)]
    [InlineData("msedge.exe", "chase login", "https://bank.example.com", true)]
    [InlineData("msedge.exe", "Hailo-8 datasheet", "https://hailo.ai", false)]
    [InlineData("notepad.exe", "notes.txt", null, false)]
    public void Matches_apps_titles_and_domains(string app, string title, string? url, bool excluded)
    {
        Assert.Equal(excluded, Exclusions.IsExcluded(app, title, url));
    }
}
