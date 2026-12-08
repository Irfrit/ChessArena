namespace ChessArena.Tests;

using ChessArena.Domain;

public class PerftTests
{
    private const string KiwipeteFen =
        "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";

    [Theory]
    [InlineData(1, 20UL)]
    [InlineData(2, 400UL)]
    [InlineData(3, 8_902UL)]
    [InlineData(4, 197_281UL)]
    [InlineData(5, 4_865_609UL)]
    public void Perft_StartPosition(int depth, ulong expected)
    {
        var board = Board.FromFen();
        Assert.Equal(expected, MoveGenerator.Perft(board, depth));
    }

    [Theory]
    [InlineData(1, 48UL)]
    [InlineData(2, 2_039UL)]
    [InlineData(3, 97_862UL)]
    [InlineData(4, 4_085_603UL)]
    public void Perft_Kiwipete(int depth, ulong expected)
    {
        var board = Board.FromFen(KiwipeteFen);
        Assert.Equal(expected, MoveGenerator.Perft(board, depth));
    }
}
