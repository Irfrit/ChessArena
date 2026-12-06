using System.Numerics;
using System.Runtime.Intrinsics.X86;

namespace ChessArena.Domain;

// after rooks offset  = 4 * 2^12 + 24 * 2 ^ 11 + 36 * 2&10 = 102 400
// bishop cetner : 4 * 2^9 + inner ring 12 & 2& 7 + corner 4 * 2^ 6 + 44 remaint 44 * 2^5 = 5 248

public static class SliderAttacks
{
    private const ulong Rank1 = 0xFFUL;
    private const ulong Rank8 = 0xFF00000000000000UL;
    private const ulong FileA = 0x0101010101010101UL;
    private const ulong FileH = 0x8080808080808080UL;

    private readonly record struct PextEntry(ulong Mask, int Offset);

    private static readonly PextEntry[] RookPext = new PextEntry[64];
    private static readonly PextEntry[] BishopPext = new PextEntry[64];
    private static readonly ulong[] PextTable = new ulong[107_648];

    public static ulong GetBishopMask(int sq)
    {
        ulong mask = Attacks.GetBishopAttacksLazy(sq, 0ul) & ~(Rank1 | Rank8 | FileA | FileH);
        return mask;
    }

    public static ulong GetRookMask(int sq)
    {
        int r = sq >> 3,
            f = sq & 7;
        ulong edges =
            (r > 0 ? Rank1 : 0UL)
            | (r < 7 ? Rank8 : 0UL)
            | (f > 0 ? FileA : 0UL)
            | (f < 7 ? FileH : 0UL);
        return Attacks.GetRookAttacksLazy(sq, 0UL) & ~edges;
    }

    private static void InitPext(
        PextEntry[] entries,
        Func<int, ulong> getMask,
        Func<int, ulong, ulong> getLazy, // getLazy is method passed
        ref int offset
    )
    {
        for (int sq = 0; sq < 64; sq++)
        {
            ulong mask = getMask(sq); // relevacny mask
            entries[sq] = new PextEntry(mask, offset); // bookmark sq mask and where its slice start
            ulong sub = 0; // at start no pieces on releant square
            do
            {
                int idx = (int)Bmi2.X64.ParallelBitExtract(sub, mask);
                PextTable[offset + idx] = getLazy(sq, sub);
                sub = (sub - mask) & mask; // Carry-Rippler: setp to the next blocker subset of mask, wraps to 0 once 2^k subsets are done
            } while (sub != 0);
            offset += 1 << BitOperations.PopCount(mask); //1 <<k is 2^k number of slots sq filled, advancing offset to the next square's starting slot with zero gaps
        }
    }

    static SliderAttacks()
    {
        // fill RookPext, BishopPext, and PextTable using the Carry-Rippler
        int offset = 0;
        InitPext(RookPext, GetRookMask, Attacks.GetRookAttacksLazy, ref offset);
        InitPext(BishopPext, GetBishopMask, Attacks.GetBishopAttacksLazy, ref offset);
    }

    public static ulong GetRookAttacksPext(int sq, ulong occupied)
    {
        var e = RookPext[sq];
        return PextTable[e.Offset + (int)Bmi2.X64.ParallelBitExtract(occupied, e.Mask)];
    }

    // add GetRookMask, GetBishopMask, GetRookAttacksPext, GetBishopAttacksPext, GetQueenAttacksPext

    public static ulong GetBishopAttacksPext(int sq, ulong occupied)
    {
        var e = BishopPext[sq];
        return PextTable[e.Offset + (int)Bmi2.X64.ParallelBitExtract(occupied, e.Mask)];
    }

    public static ulong GetQueenAttacksPext(int sq, ulong occupied) =>
        GetRookAttacksPext(sq, occupied) | GetBishopAttacksPext(sq, occupied);

    // Plain Magic & Fancy Magic (construcvtive collisions)
    //
    //
    private readonly record struct MagicEntry(ulong Mask, ulong Magic, int Shift, int Offset);

    private static readonly MagicEntry[] RookMagic = new MagicEntry[64];
    private static readonly MagicEntry[] BishopMagic = new MagicEntry[64];
    private static readonly ulong[] MagicTable;

    private static ulong RandomSparse(Random rng)
    {
        static ulong NextU64(Random r) => ((ulong)(uint)r.Next() << 32) | (uint)r.Next();
        return NextU64(rng) & NextU64(rng) & NextU64(rng);
    }

    private static bool TryMagic(
        ulong Magic,
        int shift,
        ulong[] occupancies,
        ulong[] attacks,
        ulong[] used
    )
    {
        Array.Fill(used, ulong.MaxValue);
        for (int i = 0; i < occupancies.Length; i++)
        {
            int idx = (int)((occupancies[i] * Magic) >> shift);
            if (used[idx] == ulong.MaxValue)
                used[idx] = attacks[i];
            else if (used[idx] != attacks[i])
                return false;
        }
        return true;
    }
}
