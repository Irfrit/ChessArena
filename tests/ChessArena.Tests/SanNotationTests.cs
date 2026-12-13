namespace ChessArena.Tests;

using ChessArena.Domain;
using ChessArena.Infrastructure;
using Xunit;

public class SanNotationTests
{
    private static string SanAfter(string fen, string uci)
    {
        var board = Board.FromFen(fen);
        Move move = UciProtocol.ParseUci(uci, board)
            ?? throw new Xunit.Sdk.XunitException($"Illegal test move {uci} on {fen}");
        return SanNotation.Format(board, move);
    }

    [Theory]
    [InlineData("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1", "e2e4", "e4")]
    [InlineData("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq - 0 1", "b8c6", "Nc6")]
    [InlineData("rnbqkbnr/ppp1pppp/8/3p4/4P3/8/PPPP1PPP/RNBQKBNR w KQkq - 0 2", "e4d5", "exd5")]
    [InlineData("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1", "e1g1", "O-O")]
    [InlineData("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1", "e1c1", "O-O-O")]
    [InlineData("8/4P3/8/8/8/8/8/4K2k w - - 0 1", "e7e8q", "e8=Q")]
    [InlineData("8/8/8/8/8/5N2/8/1N2K2k w - - 0 1", "b1d2", "Nbd2")]
    [InlineData("8/8/8/8/8/5N2/8/1N2K2k w - - 0 1", "f3d2", "Nfd2")]
    [InlineData("4k3/8/8/8/8/8/8/3QK3 w - - 0 1", "d1e2", "Qe2+")]
    [InlineData("rnbqk1nr/pppp1ppp/2n5/2b1p3/2B1P3/5Q2/PPPP1PPP/RNB1K1NR w KQkq - 4 4", "f3f7", "Qxf7#")]
    public void Format_MatchesStandardAlgebraicNotation(string fen, string uci, string expected)
    {
        Assert.Equal(expected, SanAfter(fen, uci));
    }
}
