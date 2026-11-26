using System.Net;
using Codie.Code27.Signing;

namespace Codie.Code27.Tests;

/// <summary>Deterministic clock: fixed instant, advanceable for poll/timeout tests. AutoAdvance
/// advances on each read so deadline-based loops terminate without real sleeps.
/// Millisecond precision: sub-second advances count (a100 ms step must not truncate to 0).</summary>
public sealed class TestClock : ICode27Clock
{
    private long _unixMilliseconds;
    private readonly TimeSpan _autoAdvance;

    public TestClock(long unixSeconds = 1_700_000_000, TimeSpan? autoAdvance = null)
    {
        _unixMilliseconds = unixSeconds * 1000;
        _autoAdvance = autoAdvance ?? TimeSpan.Zero;
    }

    public DateTimeOffset UtcNow
    {
        get
        {
            var now = DateTimeOffset.FromUnixTimeMilliseconds(_unixMilliseconds);
            if (_autoAdvance > TimeSpan.Zero)
            {
                _unixMilliseconds += (long)_autoAdvance.TotalMilliseconds;
            }

            return now;
        }
    }

    public void AdvanceSeconds(long seconds) => _unixMilliseconds += seconds * 1000;

    public void Advance(TimeSpan span) => _unixMilliseconds += (long)span.TotalMilliseconds;
}

/// <summary>Deterministic monotonic channel for DeadPeerWatchdog: every Timestamp read advances
/// by the step (TestClock's auto-advance pattern). Keep the step BELOW the watchdog silence
/// window so measured post-activity silence stays under the window.</summary>
public sealed class TestMonotonicClock : IMonotonicClock
{
    private long _ticks;
    private readonly long _stepTicks;

    public TestMonotonicClock(TimeSpan? autoAdvance = null)
        => _stepTicks = (autoAdvance ?? TimeSpan.Zero).Ticks;

    public long Timestamp
    {
        get
        {
            long now = _ticks;
            _ticks += _stepTicks;
            return now;
        }
    }

    public TimeSpan Elapsed(long sinceTimestamp) => TimeSpan.FromTicks(Timestamp - sinceTimestamp);
}

/// <summary>Deterministic nonce source for golden-vector assertions.</summary>
public sealed class TestNonce : INonceSource
{
    private int _counter;

    public string NextNonce() => $"nonce-{++_counter:D4}";
}

/// <summary>
/// Fake HttpMessageHandler: records every request (with its exact body bytes) and replays a
/// scripted sequence of responses. Lets tests assert signing headers, byte-identical retry
/// bodies, and the 200+snapshot+poll flow without a device.
/// </summary>
public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _script = new();

    public List<RecordedRequest> Requests { get; } = new();

    public FakeHttpMessageHandler Respond(HttpStatusCode status, string jsonBody)
    {
        _script.Enqueue(_ => JsonResponse(status, jsonBody));
        return this;
    }

    public FakeHttpMessageHandler Respond(Func<HttpRequestMessage, HttpResponseMessage> factory)
    {
        _script.Enqueue(factory);
        return this;
    }

    /// <summary>A factory that serves every request (Respond's factory is one-shot).</summary>
    public FakeHttpMessageHandler RespondAlways(Func<HttpRequestMessage, HttpResponseMessage> factory)
    {
        void Enqueue()
        {
            _script.Enqueue(request =>
            {
                Enqueue();
                return factory(request);
            });
        }

        Enqueue();
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        byte[] body = request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers)
        {
            headers[h.Key] = string.Join(",", h.Value);
        }

        if (request.Content is not null)
        {
            foreach (var h in request.Content.Headers)
            {
                headers[h.Key] = string.Join(",", h.Value);
            }
        }

        // OriginalString keeps the transport's %-escapes (Uri.ToString() decodes %20 back to ' ').
        Requests.Add(new RecordedRequest(request.Method.Method, request.RequestUri!.ToString(), body, headers, request.RequestUri.OriginalString));

        if (_script.Count == 0)
        {
            throw new InvalidOperationException($"no scripted response for {request.Method} {request.RequestUri}");
        }

        return _script.Dequeue()(request);
    }

    public static HttpResponseMessage JsonResponse(HttpStatusCode status, string jsonBody)
    {
        var response = new HttpResponseMessage(status);
        response.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
        return response;
    }
}

public sealed record RecordedRequest(string Method, string Url, byte[] Body, IReadOnlyDictionary<string, string> Headers, string? RawUrl = null)
{
    public string BodyText => System.Text.Encoding.UTF8.GetString(Body);

    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
}
