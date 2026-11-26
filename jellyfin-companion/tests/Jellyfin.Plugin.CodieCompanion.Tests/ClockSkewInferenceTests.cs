using Codie.Code27.Http;
using Jellyfin.Plugin.CodieCompanion.Status;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §2b clock-skew inference: the first REQUEST_EXPIRED carrying a device clock
/// sample publishes skew seconds; without a sample the value stays null (the UI renders no
/// magnitude — shipped §5.1.8 rule); other errors never touch it.
/// </summary>
public class ClockSkewInferenceTests
{
    private static readonly DateTimeOffset LocalNow = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    private static Code27ApiException Expired(string? body)
        => new(
            "request expired",
            401,
            "REQUEST_EXPIRED",
            Code27ErrorKind.SignatureRejection,
            responseBody: body);

    [Fact]
    public void DeviceClockSample_InSeconds_ProducesSkew()
    {
        // Device clock is 62 s ahead of ours → skew = +62.
        long deviceUnix = LocalNow.ToUnixTimeSeconds() + 62;
        var status = new RuntimeStatusPublisher();

        ClockSkewInference.Record(Expired($"{{\"success\":false,\"code\":\"REQUEST_EXPIRED\",\"time\":{deviceUnix}}}"), LocalNow, status);

        Assert.Equal(62, status.Snapshot().ClockSkewSeconds);
    }

    [Fact]
    public void DeviceClockSample_InMilliseconds_IsAccepted()
    {
        long deviceUnixMs = (LocalNow.ToUnixTimeMilliseconds() / 1000 * 1000) + 1500;
        var status = new RuntimeStatusPublisher();

        ClockSkewInference.Record(Expired($"{{\"code\":\"REQUEST_EXPIRED\",\"device_time\":{deviceUnixMs}}}"), LocalNow, status);

        Assert.NotNull(status.Snapshot().ClockSkewSeconds);
        Assert.InRange(status.Snapshot().ClockSkewSeconds!.Value, 1, 2);
    }

    [Fact]
    public void NoDeviceSample_LeavesSkewNull()
    {
        var status = new RuntimeStatusPublisher();

        ClockSkewInference.Record(Expired("{\"code\":\"REQUEST_EXPIRED\",\"message\":\"stale\"}"), LocalNow, status);

        Assert.Null(status.Snapshot().ClockSkewSeconds); // UI renders no magnitude
    }

    [Fact]
    public void NonExpiredErrors_NeverTouchSkew()
    {
        var status = new RuntimeStatusPublisher();
        status.ReportClockSkew(42);
        var other = new Code27ApiException("bad sig", 401, "INVALID_SIGNATURE", Code27ErrorKind.SignatureRejection, responseBody: "{\"time\":1}");

        ClockSkewInference.Record(other, LocalNow, status);

        Assert.Equal(42, status.Snapshot().ClockSkewSeconds); // cached until the NEXT sample
    }

    [Fact]
    public void ASecondExpiredSample_ReplacesTheFirst()
    {
        var status = new RuntimeStatusPublisher();
        long first = LocalNow.ToUnixTimeSeconds() + 30;
        long second = LocalNow.ToUnixTimeSeconds() + 90;

        ClockSkewInference.Record(Expired($"{{\"code\":\"REQUEST_EXPIRED\",\"time\":{first}}}"), LocalNow, status);
        ClockSkewInference.Record(Expired($"{{\"code\":\"REQUEST_EXPIRED\",\"time\":{second}}}"), LocalNow, status);

        Assert.Equal(90, status.Snapshot().ClockSkewSeconds);
    }
}
