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
}
