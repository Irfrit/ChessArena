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
    public void StartPosMoveGenerator()
    {
        var board = Board.FromFen();
        Span<Move> moves = stackalloc Move[256];

        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);
        Assert.Equal(4, count);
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
}
