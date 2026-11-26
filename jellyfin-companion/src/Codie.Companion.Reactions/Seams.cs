namespace Codie.Companion.Reactions;

/// <summary>
/// Submits a reaction to the device (or a future media-session surface — §3.5).
/// The designed extension point: v1 ships a chat-turn sink in the plugin.
/// </summary>
public interface IReactionSink
{
    Task<ReactionOutcome> SubmitAsync(ReactionRequest request, CancellationToken cancellationToken);
}

/// <summary>What the device pre-check concluded — reaches the status panel verbatim as a skip reason (§3.3).</summary>
public enum DeviceGateVerdict
{
    /// <summary>Device reachable, not blocked, and no turn in flight.</summary>
    Available = 0,

    /// <summary>Reachable but another turn is in flight (F9/Q4 turn lock) → <see cref="ReactionSkipReason.DeviceBusy"/>.</summary>
    Busy,

    /// <summary>Unreachable / conversation_blocked → <see cref="ReactionSkipReason.DeviceUnavailable"/>.</summary>
    Unavailable,
}

/// <summary>
/// Device pre-check (§3.3): reachability / conversation_blocked / turn-lock busy, so a skipped
/// reaction costs nothing. Implemented by the plugin in Wave 3. <see cref="DeviceGateVerdict.Busy"/>
/// exists so the turn lock's "skip while busy" (F9/Q4) never masquerades as DeviceUnavailable.
/// </summary>
public interface IDeviceGate
{
    Task<DeviceGateVerdict> EvaluateAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Frame supply seam for the engine: pulls a frame only after every skip check has passed,
/// so cooldown/quiet ticks never spawn ffmpeg. Implemented by the plugin over Capture's
/// IFrameExtractor.
/// </summary>
public interface IReactionFrameSource
{
    Task<ReactionFrame> ExtractAsync(TimeSpan position, CancellationToken cancellationToken);
}
