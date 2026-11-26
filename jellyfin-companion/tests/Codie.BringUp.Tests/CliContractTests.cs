using Codie.Code27.Http;
using Xunit;

namespace Codie.BringUp.Tests;

/// <summary>
/// REVIEW-USERTEST-R1 #9/#10: usage/help/unknown/missing-arg are decided BEFORE the CODIE_URL
/// check (an env error never masks usage), missing args are exit-2 usage errors whose message
/// names the argument, and transport failures print without the empty "[HTTP ]" bracket.
/// </summary>
public class CliContractTests
{
    private static (int Exit, string Out, string Err) Run(string[] args, string? url = null, string? credPath = null)
    {
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            int exit = Program.RunAsync(args, url, credPath).GetAwaiter().GetResult();
            return (exit, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("help")]
    public void Help_PrintsUsage_Exit0_WithOrWithoutEnv(string helpArg)
    {
        foreach (string? url in new[] { (string?)null, "http://192.168.1.253:8081" })
        {
            var (exit, stdout, stderr) = Run(new[] { helpArg }, url);

            Assert.Equal(0, exit);
            Assert.Contains("commands:", stdout);
            Assert.Contains("probe <jpeg>", stdout);
            Assert.Contains("--help, help", stdout);
            Assert.Equal(string.Empty, stderr);
        }
    }

    [Fact]
    public void NoArgs_PrintsUsage_Exit2_NotMaskedByEnv()
    {
        var (exit, stdout, stderr) = Run(Array.Empty<string>(), url: null);

        Assert.Equal(2, exit);
        Assert.Contains("commands:", stdout);
        Assert.DoesNotContain("CODIE_URL", stderr);
    }

    [Fact]
    public void UnknownCommand_Exit2_WithUsage_NotMaskedByEnv()
    {
        var (exit, stdout, stderr) = Run(new[] { "frobnicate" }, url: null);

        Assert.Equal(2, exit);
        Assert.Contains("unknown command 'frobnicate'", stderr);
        Assert.Contains("commands:", stdout);
        Assert.DoesNotContain("CODIE_URL", stderr);
    }

    [Theory]
    [InlineData("turn", "turn requires <text>")]
    [InlineData("imageturn", "imageturn requires <jpeg>")]
    [InlineData("probe", "probe requires <jpeg>")]
    [InlineData("catalog", "catalog requires an integration id")]
    [InlineData("wsdial", "wsdial requires an integration id")]
    public void MissingRequiredArg_Exit2_NamesArgument_BeforeEnvCheck(string command, string expectedMessage)
    {
        var (exit, _, stderr) = Run(new[] { command }, url: null);

        Assert.Equal(2, exit);
        Assert.Contains(expectedMessage, stderr);
        // The env check must never mask a usage error.
        Assert.DoesNotContain("CODIE_URL", stderr);
        Assert.DoesNotContain("harness failure", stderr);
        Assert.DoesNotContain("image not found", stderr);
    }

    [Fact]
    public void MissingArg_FlagInPositionalSlot_IsUsageError()
    {
        // `probe --sha256` has no jpeg — it must not reach ReadImage with "--sha256" as a path.
        var (exit, _, stderr) = Run(new[] { "probe", "--sha256" }, url: null);

        Assert.Equal(2, exit);
        Assert.Contains("probe requires <jpeg>", stderr);
        Assert.DoesNotContain("image not found", stderr);
    }

    [Fact]
    public void ValidArgs_StillRequireEnv_AfterArgHandling()
    {
        var (exit, _, stderr) = Run(new[] { "sys" }, url: null);

        Assert.Equal(2, exit);
        Assert.Contains("CODIE_URL is not set", stderr);
    }

    [Fact]
    public void Probe_FlagIsNotSwallowedAsText()
    {
        // REVIEW-SLOP R2 item 4: `probe photo.jpg --sha256` used to send "--sha256" AS the
        // probe text while HasFlag also honored it — flag parsed twice, text corrupted.
        var (jpeg, text, sha256) = Program.ParseProbeArgs(new[] { "probe", "img.jpg", "--sha256" });

        Assert.Equal("img.jpg", jpeg);
        Assert.Equal(string.Empty, text); // default probe text, not the flag
        Assert.True(sha256);

        // A real text argument still lands, and --sha256 after it is still a flag.
        var withText = Program.ParseProbeArgs(new[] { "probe", "img.jpg", "hello" });
        Assert.Equal("hello", withText.Text);
        Assert.False(withText.Sha256);

        var textThenFlag = Program.ParseProbeArgs(new[] { "probe", "img.jpg", "hello", "--sha256" });
        Assert.Equal("hello", textThenFlag.Text);
        Assert.True(textThenFlag.Sha256);
    }

    [Fact]
    public void TransportFailure_PrintsWithoutEmptyHttpBracket()
    {
        var ex = new Code27ApiException(
            "network failure: GET /v1/api/data/user/system: no such host is not known",
            null,
            null,
            Code27ErrorKind.Network);

        string detail = Program.DeviceErrorDetail(ex);

        Assert.Equal("network failure: GET /v1/api/data/user/system: no such host is not known", detail);
        Assert.DoesNotContain("[HTTP", detail);
    }

    [Fact]
    public void DeviceErrorDetail_NeverDoublesOrDropsLabels()
    {
        // ToApiException already embeds [CODE] — the old formatter prefixed it a second time.
        var classified = new Code27ApiException(
            "[INVALID_SIGNATURE] bad sig", 401, "INVALID_SIGNATURE", Code27ErrorKind.SignatureRejection);
        Assert.Equal("[INVALID_SIGNATURE] bad sig", Program.DeviceErrorDetail(classified));

        // EnsureSuccess builds a bare message — the code must still appear exactly once.
        var bare = new Code27ApiException(
            "Wrong verification code", 200, "PAIR_CODE_INVALID", Code27ErrorKind.InvalidInput);
        Assert.Equal("[PAIR_CODE_INVALID] Wrong verification code", Program.DeviceErrorDetail(bare));

        // Status-only failures keep their label; the "HTTP nnn" fallback is not doubled.
        Assert.Equal("[HTTP 502] bad gateway", Program.DeviceErrorDetail(
            new Code27ApiException("bad gateway", 502, null, Code27ErrorKind.ServiceNotReady)));
        Assert.Equal("HTTP 502", Program.DeviceErrorDetail(
            new Code27ApiException("HTTP 502", 502, null, Code27ErrorKind.ServiceNotReady)));
    }
}
