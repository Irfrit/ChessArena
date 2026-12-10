namespace ChessArena.Tests;

using ChessArena.Application;
using ChessArena.Domain;

public class GameSessionTests
{
    private sealed class FixedMoveProvider(Move move) : IMoveProvider
    {
        public Task<Move> GetBestMoveAsync(
            Board board,
            ReadOnlyMemory<ulong> positionHistory,
            TimeSpan remainingTime,
            TimeSpan increment,
            CancellationToken ct = default
        ) => Task.FromResult(move);
    }

    private sealed class SlowBotProvider : IMoveProvider
    {
        public async Task<Move> GetBestMoveAsync(
            Board board,
            ReadOnlyMemory<ulong> positionHistory,
            TimeSpan remainingTime,
            TimeSpan increment,
            CancellationToken ct = default
        )
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return default;
        }
    }

    [Fact]
    public async Task RunAsync_IllegalMove_ForfeitsOffendingSide()
    {
        // White tries to teleport king E1 -> E8
        var illegal = new Move((int)Square.E1, (int)Square.E8);
        var session = new GameSession(
            new FixedMoveProvider(illegal),
            new BuiltInEnginePlayer(maxDepth: 2),
            TimeControl.Blitz3Plus2
        );

        GameStatus? endedStatus = null;
        session.GameEnded += (_, status) => endedStatus = status;

        GameStatus result = await session.RunAsync();

        Assert.Equal(GameStatus.BlackWinsByIllegalMove, result);
        Assert.Equal(result, endedStatus);
    }

    [Fact]
    public async Task RunAsync_ClockExpires_FlagsPlayerOnTime()
    {
        var session = new GameSession(
            new SlowBotProvider(),
            new BuiltInEnginePlayer(maxDepth: 2),
            new TimeControl(TimeSpan.FromMilliseconds(60), TimeSpan.Zero)
        );

        GameStatus result = await session.RunAsync();

        Assert.Equal(GameStatus.BlackWinsByTimeout, result);
        Assert.Equal(TimeSpan.Zero, session.WhiteRemaining);
    }

    [Fact]
    public async Task RunAsync_FoolsMatePosition_EngineDeliversMateAndFiresEvents()
    {
        // One move away from back-rank mate: Re1 -> e8#
        var board = Board.FromFen("6k1/5ppp/8/8/8/8/5PPP/4R1K1 w - - 0 1");
        var session = new GameSession(
            new BuiltInEnginePlayer(maxDepth: 3),
            new BuiltInEnginePlayer(maxDepth: 2),
            TimeControl.Blitz3Plus2,
            board
        );

        int movesObserved = 0;
        session.MovePlayed += _ => movesObserved++;

        GameStatus result = await session.RunAsync();

        Assert.Equal(GameStatus.WhiteWinsByCheckmate, result);
        Assert.Equal(1, movesObserved);
        Assert.Single(session.Moves);
    }
}
