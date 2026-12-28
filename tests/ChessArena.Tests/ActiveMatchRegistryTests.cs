namespace ChessArena.Tests;

using ChessArena.Api;
using ChessArena.Application;
using ChessArena.Domain;

public class ActiveMatchRegistryTests
{
    private static ActiveMatch CreateMatch(Guid matchId)
    {
        var white = new HumanMoveProvider();
        var black = new HumanMoveProvider();
        var session = new GameSession(white, black, TimeControl.Blitz3Plus2, id: matchId);
        return new ActiveMatch(
            matchId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "White",
            "Black",
            session,
            white,
            black
        );
    }

    [Fact]
    public async Task WaitForMatchAsync_ResolvesAllWaiters_WhenMatchRegistersLater()
    {
        var registry = new ActiveMatchRegistry();
        Guid matchId = Guid.NewGuid();
        var match = CreateMatch(matchId);

        Task<ActiveMatch> first = registry.WaitForMatchAsync(matchId, CancellationToken.None);
        Task<ActiveMatch> second = registry.WaitForMatchAsync(matchId, CancellationToken.None);
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);

        Assert.True(registry.TryAdd(match));

        Assert.Same(match, await first.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.Same(match, await second.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task WaitForMatchAsync_CancelledWaiter_DoesNotBreakOtherWaiter()
    {
        var registry = new ActiveMatchRegistry();
        Guid matchId = Guid.NewGuid();
        var match = CreateMatch(matchId);
        using var cts = new CancellationTokenSource();

        Task<ActiveMatch> cancelled = registry.WaitForMatchAsync(matchId, cts.Token);
        Task<ActiveMatch> active = registry.WaitForMatchAsync(matchId, CancellationToken.None);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.True(registry.TryAdd(match));
        Assert.Same(match, await active.WaitAsync(TimeSpan.FromSeconds(1)));
    }
}
