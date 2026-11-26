namespace Codie.Code27.Models;

/// <summary>Chat-turn lifecycle (OpenAPI ChatTurnSnapshot.state).</summary>
public enum TurnState
{
    Queued,
    Starting,
    ReceivingInput,
    Thinking,
    Responding,
    Cancelling,
    Completed,
    Failed,
    Cancelled,
    Unknown,
}

public static class TurnStateExtensions
{
    public static TurnState ParseTurnState(string? value) => value switch
    {
        "queued" => TurnState.Queued,
        "starting" => TurnState.Starting,
        "receiving_input" => TurnState.ReceivingInput,
        "thinking" => TurnState.Thinking,
        "responding" => TurnState.Responding,
        "cancelling" => TurnState.Cancelling,
        "completed" => TurnState.Completed,
        "failed" => TurnState.Failed,
        "cancelled" => TurnState.Cancelled,
        _ => TurnState.Unknown,
    };

    public static bool IsTerminal(this TurnState state)
        => state is TurnState.Completed or TurnState.Failed or TurnState.Cancelled;

    public static string ToWireValue(this TurnState state) => state switch
    {
        TurnState.Queued => "queued",
        TurnState.Starting => "starting",
        TurnState.ReceivingInput => "receiving_input",
        TurnState.Thinking => "thinking",
        TurnState.Responding => "responding",
        TurnState.Cancelling => "cancelling",
        TurnState.Completed => "completed",
        TurnState.Failed => "failed",
        TurnState.Cancelled => "cancelled",
        _ => "unknown",
    };
}
