using Codie.Code27.Models;
using Xunit;

namespace Codie.BringUp.Tests;

/// <summary>
/// REVIEW-LAURIE 🟡8: BRINGUP.md §3 promises a wait-budget timeout prints "treated as HEARD
/// (never resent)" AND exits 0 (STRUCTURE.md §3.1 "timed-out = heard") — the harness used to
/// return 1 for exactly that non-terminal snapshot.
/// </summary>
public class TurnExitCodeTests
{
    private static ChatTurnSnapshot Snap(TurnState state)
        => new() { TurnId = "t1", State = state };

    [Theory]
    [InlineData(TurnState.Queued)] // wait-budget timeout states — HEARD, exit 0
    [InlineData(TurnState.Starting)]
    [InlineData(TurnState.Thinking)]
    [InlineData(TurnState.Responding)]
    [InlineData(TurnState.Cancelling)]
    [InlineData(TurnState.Unknown)]
    public void NonTerminalSnapshot_Exits0_TreatedAsHeard(TurnState state)
    {
        Assert.False(Snap(state).IsTerminal);
        Assert.Equal(0, Program.TurnExitCode(Snap(state)));
    }

    [Fact]
    public void Completed_Exits0()
    {
        Assert.Equal(0, Program.TurnExitCode(Snap(TurnState.Completed)));
    }

    [Theory]
    [InlineData(TurnState.Failed)]
    [InlineData(TurnState.Cancelled)]
    public void TerminalFailure_Exits1(TurnState state)
    {
        Assert.Equal(1, Program.TurnExitCode(Snap(state)));
    }
}
