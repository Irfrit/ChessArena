namespace ChessArena.Tests;

using System.Numerics;
using ChessArena.Domain;

public class BoardTests
{
    [Fact]
    public void FromFen_StartPosition_SetsPiecesAndState()
    {
        var board = Board.FromFen();
        Assert.Equal(32, BitOperations.PopCount(board.Occupancies[2]));
        Assert.Equal(16, BitOperations.PopCount(board.Occupancies[0]));
        Assert.Equal(16, BitOperations.PopCount(board.Occupancies[1]));
        Assert.Equal(8, BitOperations.PopCount(board.Bitboards[0]));
        Assert.Equal(8, BitOperations.PopCount(board.Bitboards[6]));
        Assert.Equal((byte)PieceType.Rook, board.Mailbox[(int)Square.A1]);
        Assert.Equal(Board.Empty, board.Mailbox[(int)Square.E4]);
        Assert.Equal(Color.White, board.SideToMove);
        Assert.Equal(
            CastlingRights.WhiteKing
                | CastlingRights.WhiteQueen
                | CastlingRights.BlackKing
                | CastlingRights.BlackQueen,
            board.Castling
        );
        Assert.Equal(-1, board.EnPassantSquare);
    }

    [Fact]
    public void RemovePiece()
    {
        var board = Board.FromFen("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1");
        Assert.Equal(Color.Black, board.SideToMove);
        Assert.Equal(20, board.EnPassantSquare);
        Assert.Equal(Board.Empty, board.Mailbox[(int)Square.E2]);
        Assert.Equal((byte)PieceType.Pawn, board.Mailbox[(int)Square.E4]);
    }

    [Fact]
    public void RemovePiece_ClearsBitboardsOccupancyAndMailBOx()
    {
        //Given
        var board = Board.FromFen();
        board.RemovePiece(0);
        Assert.Equal(31, BitOperations.PopCount(board.Occupancies[2]));
        Assert.Equal(Board.Empty, board.Mailbox[(int)Square.A1]);
        Assert.Equal(0UL, board.Bitboards[3] & 1UL);
        //When

        //Then
    }

    [Fact]
    public void ToFen_RoundTrips_StartPosAndKiwipete()
    {
        Assert.Equal(Board.StartFen, Board.FromFen().ToFen());

        const string kiwipete =
            "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";
        Assert.Equal(kiwipete, Board.FromFen(kiwipete).ToFen());
    }

    // The engine's incremental score must match a WhiteScore recomputation after every move
    // type: quiet, capture, en passant, castling and all four promotions.
    [Theory]
    [InlineData(Board.StartFen)]
    [InlineData("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1")]
    [InlineData("r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1")]
    [InlineData("4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1")]
    [InlineData("4k3/8/8/8/3pP3/8/8/4K3 b - e3 0 1")]
    [InlineData("4k3/P7/8/8/8/8/8/4K3 w - - 0 1")]
    [InlineData("4k3/8/8/8/8/8/p7/1R2K3 b - - 0 1")]
    [InlineData("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1")]
    public void MoveDelta_MatchesWhiteScoreChange_ForEveryLegalMove(string fen)
    {
        var board = Board.FromFen(fen);
        Span<Move> legal = stackalloc Move[256];
        int count = GameRules.GenerateLegalMoves(board, legal);

        for (int i = 0; i < count; i++)
        {
            Move move = legal[i];
            int before = Evaluator.WhiteScore(board);
            int delta = Evaluator.MoveDelta(board, move);

            Assert.True(board.MakeMove(move, out UndoState undo));
            Assert.Equal(before + delta, Evaluator.WhiteScore(board));

            board.UnmakeMove(move, in undo);
            Assert.Equal(before, Evaluator.WhiteScore(board));
        }
    }

    [Fact]
    public void MoveDelta_MatchesWhiteScoreChange_DuringRandomPlayout()
    {
        // Deterministic playout: exercises capture/promotion/castling sequences that a
        // single-move check cannot reach.
        var board = Board.FromFen(
            "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1"
        );
        var rng = new Random(42);
        Span<Move> legal = stackalloc Move[256];

        for (int ply = 0; ply < 300; ply++)
        {
            int count = GameRules.GenerateLegalMoves(board, legal);
            if (count == 0)
                break;

            Move move = legal[rng.Next(count)];
            int before = Evaluator.WhiteScore(board);
            int delta = Evaluator.MoveDelta(board, move);

            Assert.True(board.MakeMove(move, out UndoState undo));
            Assert.Equal(before + delta, Evaluator.WhiteScore(board));

            board.UnmakeMove(move, in undo);
            Assert.Equal(before, Evaluator.WhiteScore(board));

            board.MakeMove(move, out _);
        }
    }

    [Theory]
    [InlineData(Board.StartFen)]
    [InlineData("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1")]
    [InlineData("r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1")]
    [InlineData("4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1")]
    [InlineData("4k3/8/8/8/3pP3/8/8/4K3 b - e3 0 1")]
    [InlineData("4k3/P7/8/8/8/8/8/4K3 w - - 0 1")]
    [InlineData("4k3/8/8/8/8/8/p7/1R2K3 b - - 0 1")]
    [InlineData("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1")]
    public void GeneratePseudoLegalCaptures_MatchesFilteredPseudoLegalMoves(string fen)
    {
        var board = Board.FromFen(fen);
        Span<Move> all = stackalloc Move[256];
        int allCount = MoveGenerator.GeneratePseudoLegalMoves(board, all);

        var expected = new List<ushort>();
        for (int i = 0; i < allCount; i++)
        {
            if (all[i].IsCapture || all[i].IsPromotion)
                expected.Add(all[i].Raw);
        }

        Span<Move> captures = stackalloc Move[128];
        int capCount = MoveGenerator.GeneratePseudoLegalCaptures(board, captures);
        var actual = new List<ushort>(capCount);
        for (int i = 0; i < capCount; i++)
            actual.Add(captures[i].Raw);

        expected.Sort();
        actual.Sort();
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(Board.StartFen)]
    [InlineData("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1")]
    [InlineData("r3k2r/8/8/8/8/8/8/R3K2R b KQkq - 0 1")]
    [InlineData("4k3/8/8/3pP3/8/8/8/4K3 w - d6 0 1")]
    [InlineData("4k3/8/8/8/3pP3/8/8/4K3 b - e3 0 1")]
    [InlineData("4k3/P7/8/8/8/8/8/4K3 w - - 0 1")]
    [InlineData("4k3/8/8/8/8/8/p7/1R2K3 b - - 0 1")]
    [InlineData("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1")]
    public void IsPseudoLegal_AcceptsAllGeneratedMoves_AndRejectsInvalidOnes(string fen)
    {
        var board = Board.FromFen(fen);
        Span<Move> pseudo = stackalloc Move[256];
        int count = MoveGenerator.GeneratePseudoLegalMoves(board, pseudo);

        var valid = new HashSet<ushort>();
        for (int i = 0; i < count; i++)
        {
            Assert.True(MoveGenerator.IsPseudoLegal(board, pseudo[i]));
            valid.Add(pseudo[i].Raw);
        }

        Assert.False(MoveGenerator.IsPseudoLegal(board, default));

        // Sample bogus moves from another position and corrupted flags to verify collision safety.
        Move[] probes =
        [
            new Move((int)Square.E2, (int)Square.E5, MoveFlags.Quiet),
            new Move((int)Square.A1, (int)Square.H8, MoveFlags.Capture),
            new Move((int)Square.E1, (int)Square.G1, MoveFlags.KingCastle),
            new Move((int)Square.E1, (int)Square.C1, MoveFlags.QueenCastle),
            new Move((int)Square.E8, (int)Square.G8, MoveFlags.KingCastle),
            new Move((int)Square.E5, (int)Square.D6, MoveFlags.EnPassant),
            new Move((int)Square.A7, (int)Square.A8, MoveFlags.QueenPromo),
            new Move((int)Square.A7, (int)Square.A8, MoveFlags.Quiet),
        ];

        foreach (Move probe in probes)
            Assert.Equal(valid.Contains(probe.Raw), MoveGenerator.IsPseudoLegal(board, probe));
    }
}
