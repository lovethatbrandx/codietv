using Codie.Code27.Http;
using Xunit;

namespace Codie.Code27.Tests;

/// <summary>REVIEW-WAVE1 🟡10/🟡13: credential ToString redaction and base-URL path rejection.</summary>
public class OptionsAndCredentialsTests
{
    [Fact]
    public void Options_RejectsBaseUrlWithPath()
    {
        var ex = Assert.Throws<ArgumentException>(() => new Code27ClientOptions
        {
            BaseAddress = new Uri("http://device:8081/jellyfin"),
        }.Validate());

        Assert.Contains("/jellyfin", ex.Message);
    }

    [Theory]
    [InlineData("http://device:8081")]
    [InlineData("http://device:8081/")]
    [InlineData("https://device:8443")]
    public void Options_AcceptsRootUrl(string url)
    {
        new Code27ClientOptions { BaseAddress = new Uri(url) }.Validate();
    }

    [Fact]
    public void Credentials_ToString_RedactsLocalSecret()
    {
        var creds = new Code27Credentials
        {
            LocalSecret = "s3cr3t-key-ünïcode",
            UserId = "user-1",
            LocalSessionId = "sess-1",
            AuthScope = AuthScope.Permanent,
        };

        string text = creds.ToString();

        Assert.DoesNotContain("s3cr3t-key-ünïcode", text);
        Assert.Contains("<redacted>", text);
        Assert.Contains("user-1", text);
        Assert.Contains("sess-1", text);
    }

    [Fact]
    public void Credentials_HasSession_MatchesPresence()
    {
        Assert.True(new Code27Credentials { LocalSecret = "s", UserId = "u", LocalSessionId = "x" }.HasSession);
        Assert.False(new Code27Credentials { LocalSecret = "s", UserId = "u" }.HasSession);
        Assert.False(new Code27Credentials { LocalSecret = "s", UserId = "u", LocalSessionId = "" }.HasSession);
    }
}
