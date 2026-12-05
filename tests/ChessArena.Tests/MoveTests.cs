using System.Runtime.CompilerServices;
using ChessArena.Domain;

namespace ChessArena.Tests;

public class MoveTests
{
    [Fact]
    public void SizeIsTwoBytes()
    {
        Assert.Equal(2, Unsafe.SizeOf<Move>());
    }

    [Fact]
    public void PackUnpack()
    {
        var move = new Move(63, 0, MoveFlags.QueenPromoCapture);
        Assert.Equal(63, move.From);
        Assert.Equal(0, move.To);
        Assert.Equal(MoveFlags.QueenPromoCapture, move.Flags);
    }

    [Theory]
    [InlineData(MoveFlags.Quiet, false, false)]
    [InlineData(MoveFlags.EnPassant, true, false)]
    [InlineData(MoveFlags.DoublePawnPush, false, false)]
    [InlineData(MoveFlags.KingCastle, false, false)]
    [InlineData(MoveFlags.QueenCastle, false, false)]
    [InlineData(MoveFlags.Capture, true, false)]
    [InlineData(MoveFlags.KnightPromo, false, true)]
    [InlineData(MoveFlags.BishopPromo, false, true)]
    [InlineData(MoveFlags.RookPromo, false, true)]
    [InlineData(MoveFlags.QueenPromo, false, true)]
    [InlineData(MoveFlags.KnightPromoCapture, true, true)]
    [InlineData(MoveFlags.BishopPromoCapture, true, true)]
    [InlineData(MoveFlags.RookPromoCapture, true, true)]
    [InlineData(MoveFlags.QueenPromoCapture, true, true)]
    public void Flags_ReportCaptureAndPromotion(
        MoveFlags flag,
        bool expectedCapture,
        bool expectedPromo
    )
    {
        var move = new Move(12, 20, flag);
        Assert.Equal(expectedCapture, move.IsCapture);
        Assert.Equal(expectedPromo, move.IsPromotion);
    }

    [Fact]
    public void Equality_ComparesByValue()
    {
        var a = new Move(12, 28, MoveFlags.DoublePawnPush);
        var b = new Move(12, 28, MoveFlags.DoublePawnPush);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Exhaustive_AllSquaresAndFlags_RoundTrip()
    {
        foreach (var flag in Enum.GetValues<MoveFlags>())
            for (int from = 0; from < 64; from++)
            for (int to = 0; to < 64; to++)
            {
                var move = new Move(from, to, flag);
                Assert.Equal(from, move.From);
                Assert.Equal(to, move.To);
                Assert.Equal(flag, move.Flags);
            }
    }
}
