namespace ChessArena.Tests;

using ChessArena.Domain;

public class MoveGeneratorTests
{
    [Fact]
    public void PawenDirectionAssymetry()
    {
        var board = new Board();
        board.PutPiece(Color.Black, PieceType.Pawn, (int)Square.D5);

        Assert.True(MoveGenerator.IsSquareAttacked(board, (int)Square.E4, Color.Black));
        Assert.False(MoveGenerator.IsSquareAttacked(board, (int)Square.E4, Color.White));
        Assert.False(MoveGenerator.IsSquareAttacked(board, (int)Square.E6, Color.White));

        board.PutPiece(Color.White, PieceType.Pawn, (int)Square.D3);

        Assert.True(MoveGenerator.IsSquareAttacked(board, (int)Square.E4, Color.White));
    }

    [Fact]
    public void BlockedVsUnblockedSlider()
    {
        var board = new Board();
        board.PutPiece(Color.Black, PieceType.Rook, (int)Square.A4);
        Assert.True(MoveGenerator.IsSquareAttacked(board, (int)Square.E4, Color.Black));
        board.PutPiece(Color.White, PieceType.Pawn, (int)Square.C4);
        Assert.False(MoveGenerator.IsSquareAttacked(board, (int)Square.E4, Color.Black));
    }

    [Fact]
    public void DiagonalBishopQueenBothAxes()
    {
        var board = new Board();
        board.PutPiece(Color.White, PieceType.Bishop, (int)Square.B1);
        Assert.True(MoveGenerator.IsSquareAttacked(board, (int)Square.E4, Color.White));
        Assert.False(MoveGenerator.IsSquareAttacked(board, (int)Square.E1, Color.White));
        board.PutPiece(Color.Black, PieceType.Queen, (int)Square.H7);
        Assert.True(MoveGenerator.IsSquareAttacked(board, (int)Square.E4, Color.Black));
        Assert.True(MoveGenerator.IsSquareAttacked(board, (int)Square.H1, Color.Black));
    }

    [Fact]
    public void KnightKing()
    {
        var board = new Board();
        board.PutPiece(Color.White, PieceType.Knight, (int)Square.F6);
        Assert.True(MoveGenerator.IsSquareAttacked(board, (int)Square.E4, Color.White));
        Assert.False(MoveGenerator.IsSquareAttacked(board, (int)Square.E5, Color.White));
        board.PutPiece(Color.Black, PieceType.King, (int)Square.D3);
        Assert.True(MoveGenerator.IsSquareAttacked(board, (int)Square.E4, Color.Black));
        Assert.False(MoveGenerator.IsSquareAttacked(board, (int)Square.F5, Color.Black));
    }

    [Fact]
    public void GeneratePseudoLegalMoves_BlackPawnPromotions()
    {
        // b2 can promote on b1 or capture the rook on c1 (4 + 4); a2 promotes on a1 (4).
        var board = Board.FromFen("8/8/8/8/8/8/pp6/2R1K2k b - - 0 1");
        Span<Move> moves = stackalloc Move[256];
        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);

        int pawnMoves = 0;
        int promoCaptures = 0;
        for (int i = 0; i < count; i++)
        {
            Move m = moves[i];
            if (m.From != (int)Square.A2 && m.From != (int)Square.B2)
                continue;
            pawnMoves++;
            Assert.True(m.IsPromotion);
            if (m.IsCapture)
                promoCaptures++;
        }

        Assert.Equal(12, pawnMoves);
        Assert.Equal(4, promoCaptures);
    }

    [Fact]
    public void GeneratePseudoLegalMoves_BlackEnPassant()
    {
        var board = Board.FromFen("4k3/8/8/8/3pP3/8/8/4K3 b - e3 0 1");
        Span<Move> moves = stackalloc Move[256];
        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);

        bool foundEp = false;
        bool foundPush = false;
        for (int i = 0; i < count; i++)
        {
            Move m = moves[i];
            if (m.From != (int)Square.D4)
                continue;
            if (m.Flags == MoveFlags.EnPassant && m.To == (int)Square.E3)
                foundEp = true;
            if (m.Flags == MoveFlags.Quiet && m.To == (int)Square.D3)
                foundPush = true;
        }
        Assert.True(foundEp);
        Assert.True(foundPush);
    }

    [Fact]
    public void StartPosMoveGenerator()
    {
        var board = Board.FromFen();
        Span<Move> moves = stackalloc Move[256];

        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);
        Assert.Equal(20, count);
    }

    [Fact]
    public void GeneratePseudoLegalMoves_RookStopsAtEnemyAndFlagsCapture()
    {
        var board = new Board { SideToMove = Color.White };
        board.PutPiece(Color.White, PieceType.Rook, (int)Square.D4);
        board.PutPiece(Color.Black, PieceType.Pawn, (int)Square.D6);

        Span<Move> moves = stackalloc Move[256];

        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);

        Assert.Equal(12, count);

        int captures = 0;
        for (int i = 0; i < count; i++)
        {
            if (moves[i].IsCapture)
                captures++;
        }
        Assert.Equal(1, captures);
    }

    [Fact]
    public void GeneratePseudoLegalMoves_PawnPromotions()
    {
        var board = new Board { SideToMove = Color.White };
        board.PutPiece(Color.White, PieceType.Pawn, (int)Square.A7);
        board.PutPiece(Color.Black, PieceType.Rook, (int)Square.B8);

        Span<Move> moves = stackalloc Move[256];
        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);

        Assert.Equal(8, count);

        int captures = 0;
        for (int i = 0; i < count; i++)
        {
            Assert.True(moves[i].IsPromotion);
            if (moves[i].IsCapture)
                captures++;
        }
        Assert.Equal(4, captures);
    }

    [Fact]
    public void GeneratePseudoLegalMoves_PawnEnPassant()
    {
        var board = Board.FromFen("8/8/8/3pP3/8/8/8/8 w - d6 0 1");

        Span<Move> moves = stackalloc Move[256];
        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);

        Assert.Equal(2, count);

        bool foundEp = false;
        for (int i = 0; i < count; i++)
        {
            if (moves[i].Flags == MoveFlags.EnPassant && moves[i].To == (int)Square.D6)
                foundEp = true;
        }
        Assert.True(foundEp);
    }

    [Fact]
    public void GeneratePseudoLegalMoves_KiwipeteDepth1()
    {
        var board = Board.FromFen(
            "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1"
        );
        Span<Move> moves = stackalloc Move[256];

        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);
        Assert.Equal(48, count);
    }

    [Fact]
    public void GeneratePseudoLegalMoves_CastlingBlockedThroughCheck()
    {
        var board = Board.FromFen("5r2/8/8/8/8/8/8/R3K2R w KQ - 0 1");
        Span<Move> moves = stackalloc Move[256];
        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);

        bool foundKingCastle = false;
        bool foundQueenCastle = false;
        for (int i = 0; i < count; i++)
        {
            if (moves[i].Flags == MoveFlags.KingCastle)
                foundKingCastle = true;
            if (moves[i].Flags == MoveFlags.QueenCastle)
                foundQueenCastle = true;
        }

        Assert.False(foundKingCastle);
        Assert.True(foundQueenCastle);
    }
}
