using System.Reflection;
using Jellyfin.Plugin.CodieCompanion.Api;
using Codie.Companion.Core.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// GET /CodieCompanion/ui/{name}: exact-filename whitelist (unknown names 404 — no path
/// traversal surface exists), correct MIME types, anonymous by attribute (browser
/// script/link fetches cannot carry the Jellyfin auth header), and served bytes equal to
/// both the embedded resources and the config-ui sources the build embedded.
/// </summary>
public class CodieUiAssetEndpointTests
{
    private static readonly string[] ExpectedWhitelist =
    {
        "config.css", "strings.js", "mock.js", "app.js", "dev-preview.js",
    };

    public static IEnumerable<object[]> AssetNames() =>
        ExpectedWhitelist.Select(name => new object[] { name });

    private static byte[] EmbeddedBytes(string name)
    {
        using var stream = typeof(CodieCompanionPlugin).Assembly
            .GetManifestResourceStream(CodieUiAssets.ResourceNameFor(name));
        Assert.NotNull(stream);
        using var buffer = new MemoryStream();
        stream!.CopyTo(buffer);
        return buffer.ToArray();
    }

    [Fact]
    public void Whitelist_IsExactlyTheConfigUiFiles()
    {
        Assert.Equal(ExpectedWhitelist, UiAssets.ContentTypes.Keys.ToArray());
    }

    [Theory]
    [MemberData(nameof(AssetNames))]
    public void Get_KnownName_ReturnsTheEmbeddedBytes_WithTheServedContentType(string name)
    {
        var controller = new CodieUiAssetsController();

        var file = Assert.IsType<FileContentResult>(controller.Get(name));

        Assert.Equal(
            name.EndsWith(".css", StringComparison.Ordinal) ? "text/css" : "application/javascript",
            file.ContentType);
        Assert.Equal(EmbeddedBytes(name), file.FileContents);
        // The build must have embedded the CURRENT config-ui bytes, not a stale copy.
        Assert.Equal(
            File.ReadAllBytes(Path.Combine(RepoRoot.Value, "config-ui", name)),
            file.FileContents);
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData("app.JS")]
    [InlineData("APP.JS")]
    [InlineData("dev-preview")]
    [InlineData("config.css.map")]
    [InlineData("config.css ")]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../app.js")]
    [InlineData("..%2fapp.js")]
    [InlineData("app.js/")]
    [InlineData("app.js%00")]
    [InlineData("codie-config.js")]
    public void Get_UnknownName_IsNotFound(string name)
    {
        var controller = new CodieUiAssetsController();

        Assert.IsType<NotFoundResult>(controller.Get(name));
    }

    [Fact]
    public void Controller_IsAnAnonymousApiController_OnTheServedRoute()
    {
        var controllerType = typeof(CodieUiAssetsController);

        Assert.NotNull(controllerType.GetCustomAttribute<ApiControllerAttribute>());
        Assert.NotNull(controllerType.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Null(controllerType.GetCustomAttribute<AuthorizeAttribute>());
        Assert.Equal(
            UiAssets.RoutePrefix,
            controllerType.GetCustomAttribute<RouteAttribute>()?.Template);
    }
}
