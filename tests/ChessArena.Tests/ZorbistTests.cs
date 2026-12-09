namespace ChessArena.Tests;

using ChessArena.Domain;

public class ZobristTests
{
    private const string KiwipeteFen =
        "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";

    [Fact]
    public void Transposition_ProducesIdenticalHash()
    {
        var a = Board.FromFen();
        Assert.True(
            a.MakeMove(new Move((int)Square.E2, (int)Square.E4, MoveFlags.DoublePawnPush), out _)
        );
        Assert.True(
            a.MakeMove(new Move((int)Square.E7, (int)Square.E5, MoveFlags.DoublePawnPush), out _)
        );
        Assert.True(a.MakeMove(new Move((int)Square.G1, (int)Square.F3), out _));
        Assert.True(a.MakeMove(new Move((int)Square.B8, (int)Square.C6), out _));

        var b = Board.FromFen();
        Assert.True(b.MakeMove(new Move((int)Square.G1, (int)Square.F3), out _));
        Assert.True(b.MakeMove(new Move((int)Square.B8, (int)Square.C6), out _));
        Assert.True(
            b.MakeMove(new Move((int)Square.E2, (int)Square.E4, MoveFlags.DoublePawnPush), out _)
        );
        Assert.True(
            b.MakeMove(new Move((int)Square.E7, (int)Square.E5, MoveFlags.DoublePawnPush), out _)
        );

        Assert.True(a.MakeMove(new Move((int)Square.F1, (int)Square.B5), out _));
        Assert.True(b.MakeMove(new Move((int)Square.F1, (int)Square.B5), out _));
        Assert.Equal(a.Hash, b.Hash);
        Assert.Equal(Zobrist.ComputeHash(a), a.Hash);
    }

    [Fact]
    public void IncrementalHash_MatchesComputeHash_AcrossKiwipeteDepth3()
    {
        var board = Board.FromFen(KiwipeteFen);
        VerifyHashRecursive(board, 3);
    }

    private static void VerifyHashRecursive(Board board, int depth)
    {
        Assert.Equal(Zobrist.ComputeHash(board), board.Hash);
        if (depth == 0)
            return;

        Span<Move> moves = stackalloc Move[256];
        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);
        for (int i = 0; i < count; i++)
        {
            if (board.MakeMove(moves[i], out UndoState undo))
            {
                VerifyHashRecursive(board, depth - 1);
                board.UnmakeMove(moves[i], in undo);

                Assert.Equal(Zobrist.ComputeHash(board), board.Hash);
            }
        }
    }
}
