namespace ChessArena.Tests;

using ChessArena.Application;
using Xunit;

public class MatchmakingServiceTests
{
    private static MatchmakingEntry Entry(
        Guid playerId,
        int initial = 180,
        int increment = 2,
        int elo = 1200,
        DateTimeOffset? at = null
    ) =>
        new(
            Guid.NewGuid(),
            playerId,
            "Player",
            initial,
            increment,
            at ?? DateTimeOffset.UtcNow,
            elo
        );

    [Fact]
    public void Enqueue_PairsSecondArrivalWithWaitingPlayerOfSameTimeControl()
    {
        var service = new MatchmakingService();
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();

        var first = Entry(alice);
        Assert.Null(service.Enqueue(first)); // nobody waiting -> alice queues
        Assert.True(service.IsWaiting(first.QueueId));

        var pairing = service.Enqueue(Entry(bob));
        Assert.NotNull(pairing);
        Assert.Equal(alice, pairing!.Waiting.PlayerId);
        Assert.Equal(bob, pairing.NewArrival.PlayerId);
        Assert.False(service.IsWaiting(first.QueueId));
    }

    [Fact]
    public void Enqueue_DoesNotPairDifferentTimeControls()
    {
        var service = new MatchmakingService();

        var blitz = Entry(Guid.NewGuid(), initial: 180, increment: 2);
        var rapid = Entry(Guid.NewGuid(), initial: 600, increment: 0);
        Assert.Null(service.Enqueue(blitz));
        Assert.Null(service.Enqueue(rapid));
        Assert.True(service.IsWaiting(blitz.QueueId));
        Assert.True(service.IsWaiting(rapid.QueueId));
    }

    [Fact]
    public void Enqueue_PairsClosestEloAmongWaitingOpponents()
    {
        var service = new MatchmakingService();
        var low = Guid.NewGuid();
        var mid = Guid.NewGuid();
        var seeker = Guid.NewGuid();

        service.Enqueue(Entry(low, elo: 1100));
        service.Enqueue(Entry(mid, elo: 1250));

        var pairing = service.Enqueue(Entry(seeker, elo: 1230));
        Assert.NotNull(pairing);
        Assert.Equal(mid, pairing!.Waiting.PlayerId);
    }

    [Fact]
    public void Enqueue_SamePlayerRequeueingReplacesTheirTicket()
    {
        var service = new MatchmakingService();
        var alice = Guid.NewGuid();

        var first = Entry(alice);
        var second = Entry(alice);
        service.Enqueue(first);
        Assert.Null(service.Enqueue(second)); // must not pair with herself
        Assert.False(service.IsWaiting(first.QueueId)); // old ticket was replaced
        Assert.True(service.IsWaiting(second.QueueId));
    }

    [Fact]
    public void WaitingPlayerCanPollTheirMatchResult()
    {
        var service = new MatchmakingService();
        var waiting = Entry(Guid.NewGuid());
        service.Enqueue(waiting);

        Assert.True(service.IsWaiting(waiting.QueueId));
        Assert.False(service.TryGetResult(waiting.QueueId, out Guid? before));
        Assert.Null(before);

        var matchId = Guid.NewGuid();
        var pairing = service.Enqueue(Entry(Guid.NewGuid()));
        Assert.NotNull(pairing);
        service.RecordResult(waiting.QueueId, matchId);

        Assert.True(service.TryGetResult(waiting.QueueId, out Guid? polled));
        Assert.Equal(matchId, polled);
        Assert.False(service.IsWaiting(waiting.QueueId));
    }

    [Fact]
    public void Cancel_RemovesTicketAndResult()
    {
        var service = new MatchmakingService();
        var entry = Entry(Guid.NewGuid());
        service.Enqueue(entry);

        service.Cancel(entry.QueueId);

        Assert.False(service.IsWaiting(entry.QueueId));
    }

    [Fact]
    public void Enqueue_ExpiresTicketsOlderThanTenMinutes()
    {
        var service = new MatchmakingService();
        var stale = Entry(Guid.NewGuid(), at: DateTimeOffset.UtcNow.AddMinutes(-11));
        service.Enqueue(stale);
        Assert.False(service.IsWaiting(stale.QueueId)); // pruned on the next operation

        var fresh = Entry(Guid.NewGuid());
        Assert.Null(service.Enqueue(fresh));
        Assert.True(service.IsWaiting(fresh.QueueId));
    }

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void OwnersAndResults_ExpireWithTicketTtl()
    {
        var time = new FakeTime(DateTimeOffset.UtcNow);
        var service = new MatchmakingService(time);
        var waiting = Entry(Guid.NewGuid(), at: time.Now);
        service.Enqueue(waiting);
        Guid matchId = Guid.NewGuid();
        service.RecordResult(waiting.QueueId, matchId);

        Assert.True(service.TryGetResult(waiting.QueueId, out Guid? found));
        Assert.Equal(matchId, found);
        Assert.True(service.TryGetOwner(waiting.QueueId, out Guid owner));
        Assert.Equal(waiting.PlayerId, owner);

        time.Now += TimeSpan.FromMinutes(11);

        Assert.False(service.TryGetResult(waiting.QueueId, out _));
        Assert.False(service.TryGetOwner(waiting.QueueId, out _));
        Assert.False(service.IsWaiting(waiting.QueueId));
    }

    [Fact]
    public void Requeue_ReleasesPreviousTicketOwnership()
    {
        var service = new MatchmakingService();
        var player = Guid.NewGuid();
        var first = Entry(player);
        var second = Entry(player);
        service.Enqueue(first);
        Assert.Null(service.Enqueue(second));

        Assert.False(service.TryGetOwner(first.QueueId, out _));
        Assert.True(service.TryGetOwner(second.QueueId, out Guid owner));
        Assert.Equal(player, owner);
    }
}
