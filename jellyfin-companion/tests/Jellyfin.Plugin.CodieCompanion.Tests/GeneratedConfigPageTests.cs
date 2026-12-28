using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.CodieCompanion.Api;
using Codie.Companion.Core.Api;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// Shape contract for the generated config page (obj\configPage.html, embedded as the
/// configuration resource): static markup plus asset references only. jellyfin-web runs the
/// fetched page through its translation pass, which rewrites every ${...} span in the raw
/// HTML — script and style bodies included — before insertion, so any inline code is
/// shredded before the browser evaluates it. Each assertion here can fail: re-inlining code,
/// reintroducing ${...}, or drifting the emitted route from the served route all break it.
/// </summary>
public class GeneratedConfigPageTests
{
    private static readonly Regex ScriptElements = new(
        @"<script\b[^>]*>.*?</script>",
        RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex ScriptOpenTags = new(
        @"<script\b[^>]*>",
        RegexOptions.CultureInvariant);

    private static readonly Regex ExternalScriptPair = new(
        "^<script src=\"([^\"]+)\"></script>$",
        RegexOptions.CultureInvariant);

    private static readonly Regex AssetRefs = new(
        "(?:^|\\s)(?:src|href)=\"([^\"]+)\"",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    private static string ReadEmbeddedPage()
    {
        using var stream = typeof(CodieCompanionPlugin).Assembly
            .GetManifestResourceStream(CodieCompanionPlugin.EmbeddedConfigPagePath);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>(5a) zero inline script bodies, zero style elements — references only.</summary>
    [Fact]
    public void GeneratedPage_HasNoInlineScriptOrStyleBodies()
    {
        string page = ReadEmbeddedPage();

        Assert.DoesNotContain("<style", page, StringComparison.OrdinalIgnoreCase);

        var closedScripts = ScriptElements.Matches(page);
        var openScripts = ScriptOpenTags.Matches(page);

        // Every <script> is an empty-bodied external reference; anything else is an inline
        // body and dies in jellyfin-web's translation pass.
        Assert.Equal(openScripts.Count, closedScripts.Count);
        Assert.Equal(4, openScripts.Count);
        foreach (Match script in closedScripts)
        {
            Assert.True(
                ExternalScriptPair.IsMatch(script.Value),
                $"inline script body found in the generated page: {script.Value}");
        }
    }

    /// <summary>
    /// (5a) zero ${ anywhere in the page: the translation pass scans the raw text —
    /// attribute values included — so even an interpolated attribute would be rewritten.
    /// </summary>
    [Fact]
    public void GeneratedPage_ContainsNoTranslationTemplateSpans()
    {
        Assert.DoesNotContain("${", ReadEmbeddedPage(), StringComparison.Ordinal);
    }

    /// <summary>
    /// (5c) the generated file on disk is what got embedded — a stale obj\configPage.html
    /// or a hand-edited resource fails here instead of shipping.
    /// </summary>
    [Fact]
    public void GeneratedPage_ObjFile_MatchesTheEmbeddedResource()
    {
        string objPage = Path.Combine(
            RepoRoot.Value, "src", "Jellyfin.Plugin.CodieCompanion", "obj", "configPage.html");
        Assert.True(File.Exists(objPage), $"generated page missing at {objPage} — build the plugin first");

        using var stream = typeof(CodieCompanionPlugin).Assembly
            .GetManifestResourceStream(CodieCompanionPlugin.EmbeddedConfigPagePath);
        Assert.NotNull(stream);
        using var buffer = new MemoryStream();
        stream!.CopyTo(buffer);

        Assert.Equal(File.ReadAllBytes(objPage), buffer.ToArray());
    }

    /// <summary>
    /// Cross-pin: every reference the generated page emits resolves through the served
    /// route's whitelist, the page references each asset exactly once, and the script order
    /// matches config-ui/index.html (strings before mock before app before dev-preview).
    /// </summary>
    [Fact]
    public void GeneratedPage_AssetRefs_MatchTheServedRouteAndWhitelist()
    {
        string page = ReadEmbeddedPage();
        string expectedPrefix = "../" + UiAssets.RoutePrefix + "/";

        var refs = AssetRefs.Matches(page)
            .Select(m => m.Groups[1].Value)
            .ToArray();

        Assert.Equal(
            new[]
            {
                expectedPrefix + "config.css",
                expectedPrefix + "strings.js",
                expectedPrefix + "mock.js",
                expectedPrefix + "app.js",
                expectedPrefix + "dev-preview.js",
            },
            refs);

        foreach (string reference in refs)
        {
            string name = reference[expectedPrefix.Length..];
            Assert.Contains(name, UiAssets.ContentTypes.Keys);
            Assert.Equal(name, Path.GetFileName(name)); // no path segments, ever
        }
    }
}
