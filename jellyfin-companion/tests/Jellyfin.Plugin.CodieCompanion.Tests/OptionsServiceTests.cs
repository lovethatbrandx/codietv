using Codie.Companion.Core.Api;
using Codie.Companion.Core.Config;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// PLEX-ARCHITECTURE §6.2 / FIX-1011 R2 at the SERVICE level (no controller in the
/// path): any <see cref="IOptionsCatalog"/> leaf failure answers 500
/// { errCode:"options-unavailable" } — never a 200 with partial/empty lists — so the
/// Plex routes inherit the fail-loud pin for free.
/// </summary>
public class OptionsServiceTests
{
    private sealed class ScriptedCatalog : IOptionsCatalog
    {
        public string? FailingLeaf { get; set; }

        public IReadOnlyList<IdNamePair> GetLibraries()
            => FailingLeaf == "libraries"
                ? throw new MissingMethodException("canned libraries leaf failure")
                : new[] { new IdNamePair { Id = "lib-1", Name = "Movies" } };

        public IReadOnlyList<IdNamePair> GetUsers()
            => FailingLeaf == "users"
                ? throw new MissingMethodException("canned users leaf failure")
                : new[] { new IdNamePair { Id = "u1", Name = "Alice" } };

        public IReadOnlyList<CodeNamePair> GetLanguages()
            => FailingLeaf == "languages"
                ? throw new MissingMethodException("canned languages leaf failure")
                : new[] { new CodeNamePair { Code = "en", Name = "English" } };
    }

    private static OptionsService Service(ScriptedCatalog catalog, CodieSettings? settings = null)
        => new(catalog, new FakeConfigSource { Current = settings ?? new CodieSettings() });

    [Theory]
    [InlineData("libraries")]
    [InlineData("users")]
    [InlineData("languages")]
    public void AnyLeafFailure_Is500OptionsUnavailable_NeverAPartial200(string leaf)
    {
        ApiResult result = Service(new ScriptedCatalog { FailingLeaf = leaf }).Get();

        Assert.Equal(500, result.StatusCode);
        var body = Assert.IsType<ActionErrorResponse>(result.Body);
        Assert.Equal("options-unavailable", body.ErrCode);
        Assert.Null(body.Error);
    }

    [Fact]
    public void AllLeavesOk_Is200WithAllListsAndTheConfiguredIntegrationId()
    {
        var settings = new CodieSettings { IntegrationId = "integration-1" };

        ApiResult result = Service(new ScriptedCatalog(), settings).Get();

        Assert.Equal(200, result.StatusCode);
        var body = Assert.IsType<OptionsResponse>(result.Body);
        Assert.Equal("lib-1", Assert.Single(body.Libraries).Id);
        Assert.Equal("u1", Assert.Single(body.Users).Id);
        Assert.Equal("en", Assert.Single(body.Languages).Code);
        Assert.Equal("integration-1", body.IntegrationId);
    }

    [Fact]
    public void AnUnreadableConfig_Is500OptionsUnavailable_TheReadNeverWrites()
    {
        // GET reads IntegrationId from IConfigSource — a throwing source is a leaf-class
        // failure here too (never a 200, never a partial body).
        ApiResult result = new OptionsService(
            new ScriptedCatalog(),
            new ThrowingConfigSource()).Get();

        Assert.Equal(500, result.StatusCode);
        var body = Assert.IsType<ActionErrorResponse>(result.Body);
        Assert.Equal("options-unavailable", body.ErrCode);
    }

    private sealed class ThrowingConfigSource : IConfigSource
    {
        public CodieSettings Current => throw new InvalidOperationException("canned config failure");

        public void Save(CodieSettings configuration) => throw new NotSupportedException();

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }
    }
}
