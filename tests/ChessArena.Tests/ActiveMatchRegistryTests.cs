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

    private sealed class SequenceProvider(params Move[] moves) : IMoveProvider
    {
        private int _index;

        public async Task<Move> GetBestMoveAsync(
            Board board,
            ReadOnlyMemory<ulong> positionHistory,
            TimeSpan remainingTime,
            TimeSpan increment,
            CancellationToken ct = default
        )
        {
            if (_index < moves.Length)
                return moves[_index++];
            await Task.Delay(Timeout.Infinite, ct);
            return default;
        }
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

    [Fact]
    public async Task RefreshSnapshot_IncrementallyAppendsMovesAndServesLegalDests()
    {
        var white = new SequenceProvider(
            new Move((int)Square.E2, (int)Square.E4, MoveFlags.DoublePawnPush)
        );
        var black = new SequenceProvider(
            new Move((int)Square.E7, (int)Square.E5, MoveFlags.DoublePawnPush)
        );
        var session = new GameSession(white, black, TimeControl.Blitz3Plus2);
        var active = new ActiveMatch(
            session.Id,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "White",
            "Black",
            session,
            null,
            null
        );
        active.RefreshSnapshot();
        var twoMoves = new TaskCompletionSource<MatchSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        session.MovePlayed += _ =>
        {
            active.RefreshSnapshot();
            if (session.Moves.Count == 2)
                twoMoves.TrySetResult(active.GetCachedSnapshot()!);
            return Task.CompletedTask;
        };

        using var cts = new CancellationTokenSource();
        Task run = session.RunAsync(cts.Token);
        MatchSnapshot snapshot = await twoMoves.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.Equal(["e2e4", "e7e5"], snapshot.Moves);
        Assert.Equal(["e4", "e5"], snapshot.MovesSan);
        Assert.True(snapshot.LegalDests.ContainsKey("g1"));
        Assert.Equal("White", snapshot.SideToMove);
    }

    [Fact]
    public async Task GetLiveSnapshot_FreezesClockUntilReady_ThenProjectsElapsedTime()
    {
        var white = new HumanMoveProvider();
        var black = new HumanMoveProvider();
        var session = new GameSession(
            white,
            black,
            new TimeControl(TimeSpan.FromSeconds(60), TimeSpan.Zero)
        );
        var active = new ActiveMatch(
            session.Id,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "White",
            "Black",
            session,
            white,
            black
        );
        active.RefreshSnapshot();

        MatchSnapshot waiting = active.GetLiveSnapshot()!;
        await Task.Delay(60);
        MatchSnapshot stillWaiting = active.GetLiveSnapshot()!;
        Assert.Equal(waiting.WhiteRemaining, stillWaiting.WhiteRemaining);

        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        session.Started += () => started.TrySetResult();
        using var cts = new CancellationTokenSource();
        Task run = session.RunAsync(cts.Token);
        white.MarkReady();
        black.MarkReady();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        lock (session.BoardLock)
            active.RefreshSnapshot();
        MatchSnapshot snapshot = active.GetCachedSnapshot()!;
        await Task.Delay(80);
        MatchSnapshot live = active.GetLiveSnapshot()!;

        Assert.True(live.WhiteRemaining < snapshot.WhiteRemaining);
        Assert.Equal(snapshot.BlackRemaining, live.BlackRemaining);
        Assert.True(live.ServerNowMs > snapshot.ServerNowMs);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }
}
