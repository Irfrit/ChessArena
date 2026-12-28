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
        session.MovePlayed += _ =>
        {
            movesObserved++;
            return Task.CompletedTask;
        };

        GameStatus result = await session.RunAsync();

        Assert.Equal(GameStatus.WhiteWinsByCheckmate, result);
        Assert.Equal(1, movesObserved);
        Assert.Single(session.Moves);
    }

    [Fact]
    public async Task RecoveredMoves_RestorePositionAndTerminalStatusWithoutWaiting()
    {
        Move[] fool = [
            new Move((int)Square.F2, (int)Square.F3),
            new Move((int)Square.E7, (int)Square.E5, MoveFlags.DoublePawnPush),
            new Move((int)Square.G2, (int)Square.G4, MoveFlags.DoublePawnPush),
            new Move((int)Square.D8, (int)Square.H4),
        ];
        var session = new GameSession(
            new SlowBotProvider(),
            new SlowBotProvider(),
            TimeControl.Blitz3Plus2,
            priorMoves: fool
        );

        Assert.Equal(GameStatus.BlackWinsByCheckmate, session.Status);
        Assert.Equal(4, session.Moves.Count);
        Assert.Equal("Qh4#", session.MovesSan[3]);
        Assert.Equal(
            "rnb1kbnr/pppp1ppp/8/4p3/6Pq/5P2/PPPPP2P/RNBQKBNR w KQkq - 1 3",
            session.Board.ToFen()
        );

        GameStatus result = await session.RunAsync().WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(GameStatus.BlackWinsByCheckmate, result);
    }

    [Fact]
    public async Task RunAsync_ReadyHandshakeDelay_DoesNotSubtractClockBeforeStart()
    {
        var white = new HumanMoveProvider();
        var black = new HumanMoveProvider();
        var initial = TimeSpan.FromSeconds(60);
        var session = new GameSession(white, black, new TimeControl(initial, TimeSpan.Zero));

        TimeSpan? whiteAtStarted = null;
        var startedTcs = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        session.Started += () =>
        {
            whiteAtStarted = session.WhiteRemainingNow;
            startedTcs.TrySetResult();
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<GameStatus> runTask = session.RunAsync(cts.Token);

        await Task.Delay(250, cts.Token);
        // Clock must remain completely frozen before both players click Ready.
        Assert.Equal(initial, session.WhiteRemainingNow);
        Assert.Equal(initial, session.BlackRemainingNow);

        white.MarkReady();
        black.MarkReady();

        await startedTcs.Task.WaitAsync(cts.Token);
        Assert.NotNull(whiteAtStarted);
        // Started snapshot must carry the full initial clock, not (initial - handshakeDelay).
        Assert.True(
            whiteAtStarted!.Value >= initial - TimeSpan.FromMilliseconds(100),
            $"Expected near-full clock on Started, got {whiteAtStarted.Value}"
        );

        session.TryResign(Color.White);
        await runTask;
    }

    [Fact]
    public async Task Takeback_ClearsBufferedMoveAndKeepsGameInProgress()
    {
        var white = new HumanMoveProvider();
        var black = new HumanMoveProvider();
        var session = new GameSession(
            white,
            black,
            new TimeControl(TimeSpan.FromSeconds(60), TimeSpan.Zero)
        );

        var movePlayed = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var takenBack = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        session.MovePlayed += _ =>
        {
            movePlayed.TrySetResult();
            return Task.CompletedTask;
        };
        session.TakenBack += () =>
        {
            takenBack.TrySetResult();
            return Task.CompletedTask;
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<GameStatus> runTask = session.RunAsync(cts.Token);

        white.MarkReady();
        black.MarkReady();

        // White plays e2e3 (quiet single push, default flags)
        Assert.True(white.TrySubmitMove(new Move((int)Square.E2, (int)Square.E3)));
        await movePlayed.Task.WaitAsync(cts.Token);

        // Buffer a move on White that would be illegal on the rewound starting board (e3 -> e4).
        Assert.True(white.TrySubmitMove(new Move((int)Square.E3, (int)Square.E4)));

        Assert.True(session.TryOfferTakeback(Color.White));
        Assert.True(session.TryAcceptTakeback(Color.Black));
        await takenBack.Task.WaitAsync(cts.Token);

        // Give the game loop a moment to ensure the cleared buffered move isn't played.
        await Task.Delay(50, cts.Token);
        Assert.Equal(GameStatus.InProgress, session.Status);
        Assert.Empty(session.Moves);

        session.TryResign(Color.White);
        Assert.Equal(GameStatus.BlackWinsByResignation, await runTask);
    }
}
