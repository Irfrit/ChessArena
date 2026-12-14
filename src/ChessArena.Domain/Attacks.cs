using System.Runtime.CompilerServices;

namespace ChessArena.Domain;

// Precomputed non-sliding attack tables (Knight, King, Pawn) plus lazy ray casting
// used as the reference oracle for SliderAttacks table initialization and tests.
public static class Attacks
{
    private const ulong FileA = 0x0101010101010101UL;
    private const ulong FileH = 0x8080808080808080UL;
    private const ulong NotAFile = ~FileA;
    private const ulong NotHFile = ~FileH;

    public static readonly ulong[] Knight = new ulong[64];
    public static readonly ulong[] King = new ulong[64];
    public static readonly ulong[] Pawn = new ulong[128]; // [0..63] = White, [64..127] = Black
    // Empty-board slider rays (512 B each, L1-resident) to pre-filter IsSquareAttacked before
    // probing the 841 KiB PEXT/Magic tables.
    public static readonly ulong[] RookPseudo = new ulong[64];
    public static readonly ulong[] BishopPseudo = new ulong[64];

    private enum Dir
    {
        N,
        S,
        E,
        W,
        NE,
        NW,
        SE,
        SW,
    }

    // Shifts a bitboard 1 step; post-shift file masks drop bits that wrapped across H<->A edges.
    private static ulong Shift(ulong bb, Dir dir) =>
        dir switch
        {
            Dir.N => bb << 8,
            Dir.S => bb >> 8,
            Dir.E => (bb << 1) & NotAFile,
            Dir.W => (bb >> 1) & NotHFile,
            Dir.NE => (bb << 9) & NotAFile,
            Dir.NW => (bb << 7) & NotHFile,
            Dir.SE => (bb >> 7) & NotAFile,
            Dir.SW => (bb >> 9) & NotHFile,
            _ => 0UL,
        };

    static Attacks()
    {
        for (int sq = 0; sq < 64; sq++)
        {
            ulong b = 1UL << sq;
            Pawn[sq] = Shift(b, Dir.NE) | Shift(b, Dir.NW);
            Pawn[64 + sq] = Shift(b, Dir.SE) | Shift(b, Dir.SW);
            Knight[sq] =
                Shift(Shift(b, Dir.N), Dir.NE)
                | Shift(Shift(b, Dir.N), Dir.NW)
                | Shift(Shift(b, Dir.S), Dir.SE)
                | Shift(Shift(b, Dir.S), Dir.SW)
                | Shift(Shift(b, Dir.E), Dir.NE)
                | Shift(Shift(b, Dir.E), Dir.SE)
                | Shift(Shift(b, Dir.W), Dir.NW)
                | Shift(Shift(b, Dir.W), Dir.SW);
            King[sq] =
                Shift(b, Dir.N)
                | Shift(b, Dir.S)
                | Shift(b, Dir.E)
                | Shift(b, Dir.W)
                | Shift(b, Dir.NE)
                | Shift(b, Dir.NW)
                | Shift(b, Dir.SE)
                | Shift(b, Dir.SW);
            RookPseudo[sq] = GetRookAttacksLazy(sq, 0UL);
            BishopPseudo[sq] = GetBishopAttacksLazy(sq, 0UL);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetPawnAttacks(Color color, int sq) => Pawn[(int)color * 64 + sq];

    // Walks a single ray until board edge or first blocker (blocker square is included in attacks).
    private static ulong GenerateRay(int sq, ulong occupied, Dir dir)
    {
        ulong attacks = 0;
        ulong curr = 1ul << sq;
        while (curr != 0)
        {
            curr = Shift(curr, dir);
            attacks |= curr;
            if ((curr & occupied) != 0)
                break;
        }
        return attacks;
    }

    public static ulong GetRookAttacksLazy(int sq, ulong occupied) =>
        GenerateRay(sq, occupied, Dir.N)
        | GenerateRay(sq, occupied, Dir.S)
        | GenerateRay(sq, occupied, Dir.E)
        | GenerateRay(sq, occupied, Dir.W);

    public static ulong GetBishopAttacksLazy(int sq, ulong occupied) =>
        GenerateRay(sq, occupied, Dir.NE)
        | GenerateRay(sq, occupied, Dir.NW)
        | GenerateRay(sq, occupied, Dir.SE)
        | GenerateRay(sq, occupied, Dir.SW);

    public static ulong GetQueenAttacksLazy(int sq, ulong occupied) =>
        GetRookAttacksLazy(sq, occupied) | GetBishopAttacksLazy(sq, occupied);
}
