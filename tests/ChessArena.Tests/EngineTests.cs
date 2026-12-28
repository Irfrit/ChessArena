namespace ChessArena.Tests;

using ChessArena.Domain;

public class EngineTests
{
    [Fact]
    public void Evaluator_StartPosition_IsZero()
    {
        var board = Board.FromFen();
        Assert.Equal(0, Evaluator.Evaluate(board));
    }

    [Fact]
    public void BuiltInEngine_FindsMateInOne()
    {
        // White Queen on f7 delivers mate on g7 (supported by White King on g6? Let's use clean back-rank mate: Re1 -> e8#)
        var board = Board.FromFen("6k1/5ppp/8/8/8/8/5PPP/4R1K1 w - - 0 1");
        var engine = new BuiltInEnginePlayer();

        Move best = engine.SearchBestMove(board, maxDepth: 3);

        Assert.Equal((int)Square.E1, best.From);
        Assert.Equal((int)Square.E8, best.To);
    }

    [Fact]
    public void BuiltInEngine_CapturesFreeQueen()
    {
        // Black Queen hanging on d5, White Rook on d1 can capture cleanly
        var board = Board.FromFen("4k3/8/8/3q4/8/8/8/3R2K1 w - - 0 1");
        var engine = new BuiltInEnginePlayer();

        Move best = engine.SearchBestMove(board, maxDepth: 3);

        Assert.Equal((int)Square.D1, best.From);
        Assert.Equal((int)Square.D5, best.To);
        Assert.True(best.IsCapture);
    }

    [Fact]
    public void BuiltInEngine_QuiescenceAvoidsBlunderingQueenForDefendedPawn()
    {
        // White Queen on d1 can take Black pawn on d5, but Black pawn on c6 defends d5.
        // At depth 1 without quiescence, engine would blunder Qxd5; with quiescence it avoids it.
        var board = Board.FromFen("4k3/8/2p5/3p4/8/8/8/3Q2K1 w - - 0 1");
        var engine = new BuiltInEnginePlayer();

        Move best = engine.SearchBestMove(board, maxDepth: 1);

        Assert.False(best.From == (int)Square.D1 && best.To == (int)Square.D5);
    }

    [Fact]
    public async Task BuiltInEngine_GetBestMoveAsync_ReturnsLegalMoveFromStartPos()
    {
        var board = Board.FromFen();
        IMoveProvider engine = new BuiltInEnginePlayer(maxDepth: 4);

        Move best = await engine.GetBestMoveAsync(
            board,
            ReadOnlyMemory<ulong>.Empty,
            TimeSpan.FromSeconds(10),
            TimeSpan.Zero
        );

        Assert.True(board.MakeMove(best, out _));
    }

    [Fact]
    public async Task BuiltInEngine_Search_DoesNotMutateSharedBoard()
    {
        const string fen = "r1bq1rk1/pp2bppp/2n1pn2/2pp4/3P1B2/2PBPN2/PP1N1PPP/R2Q1RK1 w - - 0 1";
        var board = Board.FromFen(fen);
        ulong initialHash = board.Hash;
        ulong initialOccupancy = board.Occupancies[2];
        var engine = new BuiltInEnginePlayer();

        Task<EngineEval> search = Task.Run(() =>
            engine.EvaluatePosition(
                board,
                maxDepth: 64,
                timeLimit: TimeSpan.FromMilliseconds(200)
            )
        );

        bool mutated = false;
        while (!search.IsCompleted && !mutated)
        {
            mutated =
                Volatile.Read(ref board.Occupancies[2]) != initialOccupancy
                || board.SideToMove != Color.White;
            if (!mutated)
                Thread.Yield();
        }

        await search;
        Assert.False(mutated);
        Assert.Equal(fen, board.ToFen());
        Assert.Equal(initialHash, board.Hash);
    }
}
