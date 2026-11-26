namespace Codie.Code27.Retry;

/// <summary>
/// Idempotent retry policy (STRUCTURE.md §3.1): a retry resends the SAME request_id with
/// byte-identical content under a fresh nonce/signature. 409 is NEVER retried; 401-family
/// and INVALID_INPUT are terminal. Only transient failures (network, timeout, 5xx, 429)
/// are retried.
/// </summary>
public sealed class RetryPolicy
{
    public static RetryPolicy Default { get; } = new();

    public static RetryPolicy None { get; } = new() { MaxAttempts = 1 };

    /// <summary>Total attempts including the first one.</summary>
    public int MaxAttempts { get; init; } = 3;

    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Linear backoff: attempt n waits BaseDelay * n. Attempts are cheap to make visible in tests.</summary>
    public TimeSpan DelayForAttempt(int attempt) => TimeSpan.FromTicks(BaseDelay.Ticks * attempt);
}
