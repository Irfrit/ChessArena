namespace ChessArena.Tests;

using ChessArena.Api;
using ChessArena.Application;
using ChessArena.Domain;

public class ActiveMatchRegistryTests
{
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
}
