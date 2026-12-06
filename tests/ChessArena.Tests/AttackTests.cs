namespace ChessArena.Tests;

using System.Numerics;
using ChessArena.Domain;

public class AttackTests
{
    private static ulong Bit(Square sq) => 1UL << (int)sq;

    [Fact]
    public void KnightAttacks_CornerAndCenter()
    {
        ulong a1 = Attacks.Knight[(int)Square.A1];
        Assert.Equal(2, BitOperations.PopCount(a1));
        Assert.Equal(Bit(Square.B3) | Bit(Square.C2), a1);
        Assert.Equal(8, BitOperations.PopCount(Attacks.Knight[(int)Square.D4]));
    }

    [Fact]
    public void KingAttacks_CornerAndCenter()
    {
        ulong a8 = Attacks.King[(int)Square.A8];
        Assert.Equal(3, BitOperations.PopCount(a8));
        Assert.Equal(Bit(Square.A7) | Bit(Square.B8) | Bit(Square.B7), a8);
        Assert.Equal(8, BitOperations.PopCount(Attacks.King[(int)Square.D5]));
    }

    [Theory]
    [InlineData(Color.White, Square.A2, Square.B3)]
    [InlineData(Color.White, Square.H2, Square.G3)]
    [InlineData(Color.White, Square.A8, null)]
    [InlineData(Color.White, Square.H8, null)]
    [InlineData(Color.Black, Square.A7, Square.B6)]
    [InlineData(Color.Black, Square.H7, Square.G6)]
    [InlineData(Color.Black, Square.A1, null)]
    [InlineData(Color.Black, Square.H1, null)]
    public void PawnAttacks_EdgesAndCornersDoNotWrap(Color color, Square from, Square? expected)
    {
        ulong expectedMask = expected is Square sq ? Bit(sq) : 0UL;
        Assert.Equal(expectedMask, Attacks.GetPawnAttacks(color, (int)from));
    }

    [Fact]
    public void RookLazy_StopsAtBlocker()
    {
        Assert.Equal(14, BitOperations.PopCount(Attacks.GetRookAttacksLazy((int)Square.D4, 0UL)));

        ulong blocked = Attacks.GetRookAttacksLazy((int)Square.D4, Bit(Square.D6));
        Assert.NotEqual(0UL, blocked & Bit(Square.D6)); // includes blocker square
        Assert.Equal(0UL, blocked & Bit(Square.D7)); // stops before D7
    }

    [Fact]
    public void Pext_MatchesLazy_AcrossRandomOccupancies()
    {
        var rng = new Random(42);
        for (int i = 0; i < 10_000; i++)
        {
            ulong occ = ((ulong)(uint)rng.Next() << 32) | (uint)rng.Next();
            int sq = i & 63;
            Assert.Equal(
                Attacks.GetRookAttacksLazy(sq, occ),
                SliderAttacks.GetRookAttacksPext(sq, occ)
            );
            Assert.Equal(
                Attacks.GetBishopAttacksLazy(sq, occ),
                SliderAttacks.GetBishopAttacksPext(sq, occ)
            );
            Assert.Equal(
                Attacks.GetQueenAttacksLazy(sq, occ),
                SliderAttacks.GetQueenAttacksPext(sq, occ)
            );
        }
    }
}
