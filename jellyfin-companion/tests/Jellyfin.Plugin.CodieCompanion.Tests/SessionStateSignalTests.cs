using Codie.Companion.Reactions;
using Jellyfin.Plugin.CodieCompanion.Playback;
using Xunit;

namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// WAVE3-SPEC §1.2: the session-state signal fans coordinator events out to the host,
/// feed and memory-card services — fail-silent, one handler's crash cannot take down the
/// pipeline, and delivery is exact per subscription.
/// </summary>
public class SessionStateSignalTests
{
    private static SessionStateEvent Event(SessionActivity activity = SessionActivity.Started)
        => new(
            activity,
            SessionId: "s1",
            UserId: "user-1",
            UserName: "Alex",
            Item: new MediaItemInfo { Id = "movie-1", Title = "Blade Runner", Year = 1982 },
            Position: TimeSpan.FromMinutes(12));

    [Fact]
    public void Publish_DeliversTheEventToEverySubscriber()
    {
        var signal = new SessionStateSignal();
        SessionStateEvent? seenA = null;
        SessionStateEvent? seenB = null;
        using var subA = signal.Subscribe(e => seenA = e);
        using var subB = signal.Subscribe(e => seenB = e);

        SessionStateEvent sent = Event(SessionActivity.Paused);
        signal.Publish(sent);

        Assert.Equal(sent, seenA);
        Assert.Equal(sent, seenB);
    }

    [Fact]
    public void Dispose_StopsDelivery_AndIsIdempotent()
    {
        var signal = new SessionStateSignal();
        int deliveries = 0;
        IDisposable subscription = signal.Subscribe(_ => deliveries++);

        signal.Publish(Event());
        Assert.Equal(1, deliveries);

        subscription.Dispose();
        subscription.Dispose(); // second Dispose is a no-op, not an error

        signal.Publish(Event(SessionActivity.Stopped));
        Assert.Equal(1, deliveries);
    }

    [Fact]
    public void ThrowingHandler_IsReportedAndSkipped_OthersStillReceive()
    {
        Exception? reported = null;
        var signal = new SessionStateSignal(ex => reported = ex);
        int healthyDeliveries = 0;
        using var _ = signal.Subscribe(_ => throw new InvalidOperationException("handler blew up"));
        using var healthy = signal.Subscribe(_ => healthyDeliveries++);

        var publish = Record.Exception(() => signal.Publish(Event()));

        Assert.Null(publish); // fail-silent: the publisher never throws
        Assert.IsType<InvalidOperationException>(reported);
        Assert.Equal(1, healthyDeliveries);
    }

    [Fact]
    public void FailingErrorReporter_StillDoesNotPropagate()
    {
        var signal = new SessionStateSignal(_ => throw new InvalidOperationException("reporter blew up"));

        var publish = Record.Exception(() => signal.Publish(Event()));

        Assert.Null(publish);
    }

    [Fact]
    public void HandlerThatSubscribesDuringPublish_IsNotInvokedForTheCurrentEvent()
    {
        var signal = new SessionStateSignal();
        int lateDeliveries = 0;
        using var first = signal.Subscribe(_ =>
        {
            // Re-entrant subscription from inside a handler: takes the lock (publish already
            // released it) and must NOT receive the event currently being delivered.
            signal.Subscribe(_ => lateDeliveries++);
        });

        signal.Publish(Event());

        Assert.Equal(0, lateDeliveries);

        signal.Publish(Event(SessionActivity.Resumed));
        Assert.Equal(1, lateDeliveries);
    }

    [Fact]
    public void SubscriberThatUnsubscribesDuringPublish_StopsReceiving()
    {
        var signal = new SessionStateSignal();
        int deliveries = 0;
        IDisposable? subscription = null;
        subscription = signal.Subscribe(_ =>
        {
            deliveries++;
            subscription!.Dispose();
        });

        signal.Publish(Event());
        signal.Publish(Event(SessionActivity.Stopped));

        Assert.Equal(1, deliveries);
    }
}
