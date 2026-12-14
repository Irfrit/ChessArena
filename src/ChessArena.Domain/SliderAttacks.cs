using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace ChessArena.Domain;

// Total packed attack entries across all 64 squares:
// Rooks:   4*2^12 (corners) + 24*2^11 (edges) + 36*2^10 (interior) = 102,400
// Bishops: 4*2^9 + 12*2^7 + 4*2^6 + 44*2^5                         =   5,248
// Combined (PEXT and Fancy Magic): 107,648 entries (~841 KiB) vs Plain Magic: 294,912 (~2.25 MiB).
public static class SliderAttacks
{
    private const ulong Rank1 = 0xFFUL;
    private const ulong Rank8 = 0xFF00000000000000UL;
    private const ulong FileA = 0x0101010101010101UL;
    private const ulong FileH = 0x8080808080808080UL;

    public static readonly bool PextSupported = Bmi2.X64.IsSupported;
    private static readonly ulong[] PextTable = PextSupported ? new ulong[107_648] : [];

    private readonly record struct PextEntry(ulong Mask, int Offset);

    private static readonly PextEntry[] RookPext = new PextEntry[64];
    private static readonly PextEntry[] BishopPext = new PextEntry[64];

    // Relevant blocker masks strip outer board edges: a piece on an edge never hides squares beyond it.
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

    // Populates PextTable using Carry-Rippler to enumerate all 2^k blocker subsets per square.
    private static void InitPext(
        PextEntry[] entries,
        Func<int, ulong> getMask,
        Func<int, ulong, ulong> getLazy,
        ref int offset
    )
    {
        for (int sq = 0; sq < 64; sq++)
        {
            ulong mask = getMask(sq);
            entries[sq] = new PextEntry(mask, offset);
            ulong sub = 0;
            do
            {
                int idx = (int)Bmi2.X64.ParallelBitExtract(sub, mask);
                PextTable[offset + idx] = getLazy(sq, sub);
                sub = (sub - mask) & mask; // Carry-Rippler: next subset of mask; wraps to 0 after all 2^k subsets
            } while (sub != 0);
            offset += 1 << BitOperations.PopCount(mask); // advance by 2^k slots with zero gaps
        }
    }

    static SliderAttacks()
    {
        // fill RookPext, BishopPext, and PextTable using the Carry-Rippler
        if (PextSupported)
        {
            int offset = 0;
            InitPext(RookPext, GetRookMask, Attacks.GetRookAttacksLazy, ref offset);
            InitPext(BishopPext, GetBishopMask, Attacks.GetBishopAttacksLazy, ref offset);
        }

    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetRookAttacksPext(int sq, ulong occupied)
    {
        ref readonly PextEntry e = ref RookPext[sq];
        return PextTable[e.Offset + (int)Bmi2.X64.ParallelBitExtract(occupied, e.Mask)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetBishopAttacksPext(int sq, ulong occupied)
    {
        ref readonly PextEntry e = ref BishopPext[sq];
        return PextTable[e.Offset + (int)Bmi2.X64.ParallelBitExtract(occupied, e.Mask)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetQueenAttacksPext(int sq, ulong occupied) =>
        GetRookAttacksPext(sq, occupied) | GetBishopAttacksPext(sq, occupied);

    // Runtime dispatch: Bmi2.X64.IsSupported is a RyuJIT constant so the dead branch folds away.
    // Note: AMD Zen 1/2 implement PEXT in slow microcode (~18 cycles) despite reporting BMI2 support.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetRookAttacks(int sq, ulong occupied) =>
        Bmi2.X64.IsSupported
            ? GetRookAttacksPext(sq, occupied)
            : GetRookAttacksFancyMagic(sq, occupied);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetBishopAttacks(int sq, ulong occupied) =>
        Bmi2.X64.IsSupported
            ? GetBishopAttacksPext(sq, occupied)
            : GetBishopAttacksFancyMagic(sq, occupied);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetQueenAttacks(int sq, ulong occupied) =>
        Bmi2.X64.IsSupported
            ? GetQueenAttacksPext(sq, occupied)
            : GetQueenAttacksFancyMagic(sq, occupied);

    // Plain Magic (fixed stride 4096/512) & Fancy Magic (compact variable-stride offsets).
    // Both allow constructive collisions where two blocker subsets share the same attack bitboard.
    private readonly record struct MagicEntry(ulong Mask, ulong Magic, int Shift, int Offset);

    private static readonly MagicEntry[] RookMagic = ToEntries(
        GeneratedSliderAttackTables.RookMagic
    );
    private static readonly MagicEntry[] BishopMagic = ToEntries(
        GeneratedSliderAttackTables.BishopMagic
    );
    private static readonly ulong[] MagicTable = GeneratedSliderAttackTables.MagicTable;

    private static MagicEntry[] ToEntries(
        (ulong Mask, ulong Magic, int Shift, int Offset)[] source
    ) => source.Select(e => new MagicEntry(e.Mask, e.Magic, e.Shift, e.Offset)).ToArray();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetRookAttacksMagic(int sq, ulong occupied)
    {
        ref readonly MagicEntry e = ref RookMagic[sq];
        ulong mask = e.Mask & occupied;
        ulong hash = mask * e.Magic;
        int idx = (int)(hash >> e.Shift);

        return MagicTable[e.Offset + idx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetBishopAttacksMagic(int sq, ulong occupied)
    {
        ref readonly MagicEntry e = ref BishopMagic[sq];
        ulong mask = e.Mask & occupied;
        ulong hash = mask * e.Magic;
        int idx = (int)(hash >> e.Shift);

        return MagicTable[e.Offset + idx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetQueenAttacksMagic(int sq, ulong occupied) =>
        GetBishopAttacksMagic(sq, occupied) | GetRookAttacksMagic(sq, occupied);

    private static readonly MagicEntry[] RookFancyMagic = ToEntries(
        GeneratedSliderAttackTables.RookFancyMagic
    );
    private static readonly MagicEntry[] BishopFancyMagic = ToEntries(
        GeneratedSliderAttackTables.BishopFancyMagic
    );
    private static readonly ulong[] FancyMagicTable = GeneratedSliderAttackTables.FancyMagicTable;

    public static int PlainMagicTableLength => MagicTable.Length;
    public static int FancyMagicTableLength => FancyMagicTable.Length;
    public static int PextTableLength => PextTable.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetRookAttacksFancyMagic(int sq, ulong occupied)
    {
        ref readonly MagicEntry e = ref RookFancyMagic[sq];
        ulong mask = e.Mask & occupied;
        ulong hash = mask * e.Magic;
        int idx = (int)(hash >> e.Shift);

        return FancyMagicTable[e.Offset + idx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetBishopAttacksFancyMagic(int sq, ulong occupied)
    {
        ref readonly MagicEntry e = ref BishopFancyMagic[sq];
        ulong mask = e.Mask & occupied;
        ulong hash = mask * e.Magic;
        int idx = (int)(hash >> e.Shift);

        return FancyMagicTable[e.Offset + idx];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetQueenAttacksFancyMagic(int sq, ulong occupied) =>
        GetBishopAttacksFancyMagic(sq, occupied) | GetRookAttacksFancyMagic(sq, occupied);

    public static void PrintMagicNumbers()
    {
        PrintEntries("RookMagic", RookMagic);
        PrintEntries("BishopMagic", BishopMagic);
        PrintEntries("RookFancyMagic", RookFancyMagic);
        PrintEntries("BishopFancyMagic", BishopFancyMagic);
    }

    private static void PrintEntries(string name, MagicEntry[] entries)
    {
        Console.WriteLine($"// {name}");
        foreach (var entry in entries)
        {
            Console.WriteLine(
                $"new MagicEntry(0x{entry.Mask:X16}UL, 0x{entry.Magic:X16}UL, {entry.Shift}, {entry.Offset}),"
            );
        }
    }

    public static void ExportMagicTables(string path)
    {
        var output = new StringBuilder();

        output.AppendLine("namespace ChessArena.Domain;");
        output.AppendLine();
        output.AppendLine("internal static class GeneratedSliderAttackTables");
        output.AppendLine("{");

        AppendEntries(output, "RookMagic", RookMagic);
        AppendEntries(output, "BishopMagic", BishopMagic);
        AppendEntries(output, "RookFancyMagic", RookFancyMagic);
        AppendEntries(output, "BishopFancyMagic", BishopFancyMagic);
        AppendTable(output, "MagicTable", MagicTable);
        AppendTable(output, "FancyMagicTable", FancyMagicTable);

        output.AppendLine("}");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, output.ToString());
    }

    private static void AppendEntries(StringBuilder output, string name, MagicEntry[] entries)
    {
        output.AppendLine(
            $"    internal static readonly (ulong Mask, ulong Magic, int Shift, int Offset)[] {name} ="
        );
        output.AppendLine("    [");

        foreach (var entry in entries)
        {
            output.AppendLine(
                $"        (0x{entry.Mask:X16}UL, 0x{entry.Magic:X16}UL, {entry.Shift}, {entry.Offset}),"
            );
        }

        output.AppendLine("    ];");
        output.AppendLine();
    }

    private static void AppendTable(StringBuilder output, string name, ulong[] table)
    {
        output.AppendLine($"    internal static readonly ulong[] {name} =");
        output.AppendLine("    [");

        foreach (ulong attack in table)
            output.AppendLine($"        0x{attack:X16}UL,");

        output.AppendLine("    ];");
        output.AppendLine();
    }
}
