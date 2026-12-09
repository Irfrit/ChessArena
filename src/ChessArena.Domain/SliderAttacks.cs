using System.Numerics;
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

        var table = new List<ulong>();
        var rng = new Random(42);
        InitMagic(RookMagic, GetRookMask, Attacks.GetRookAttacksLazy, table, rng, 4096);
        InitMagic(BishopMagic, GetBishopMask, Attacks.GetBishopAttacksLazy, table, rng, 512);
        MagicTable = table.ToArray();

        var fancyTable = new List<ulong>();
        InitMagic(RookFancyMagic, GetRookMask, Attacks.GetRookAttacksLazy, fancyTable, rng, 0);
        InitMagic(
            BishopFancyMagic,
            GetBishopMask,
            Attacks.GetBishopAttacksLazy,
            fancyTable,
            rng,
            0
        );
        FancyMagicTable = fancyTable.ToArray();
    }

    public static ulong GetRookAttacksPext(int sq, ulong occupied)
    {
        var e = RookPext[sq];
        return PextTable[e.Offset + (int)Bmi2.X64.ParallelBitExtract(occupied, e.Mask)];
    }

    public static ulong GetBishopAttacksPext(int sq, ulong occupied)
    {
        var e = BishopPext[sq];
        return PextTable[e.Offset + (int)Bmi2.X64.ParallelBitExtract(occupied, e.Mask)];
    }

    public static ulong GetQueenAttacksPext(int sq, ulong occupied) =>
        GetRookAttacksPext(sq, occupied) | GetBishopAttacksPext(sq, occupied);

    // Runtime dispatch: hardware PEXT when BMI2 is supported, compact Fancy Magic fallback otherwise.
    // Note: AMD Zen 1/2 implement PEXT in slow microcode (~18 cycles) despite reporting BMI2 support.
    public static ulong GetRookAttacks(int sq, ulong occupied) =>
        PextSupported ? GetRookAttacksPext(sq, occupied) : GetRookAttacksFancyMagic(sq, occupied);

    public static ulong GetBishopAttacks(int sq, ulong occupied) =>
        PextSupported
            ? GetBishopAttacksPext(sq, occupied)
            : GetBishopAttacksFancyMagic(sq, occupied);

    public static ulong GetQueenAttacks(int sq, ulong occupied) =>
        PextSupported ? GetQueenAttacksPext(sq, occupied) : GetQueenAttacksFancyMagic(sq, occupied);

    // Plain Magic (fixed stride 4096/512) & Fancy Magic (compact variable-stride offsets).
    // Both allow constructive collisions where two blocker subsets share the same attack bitboard.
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

    public static ulong GetRookAttacksMagic(int sq, ulong occupied)
    {
        var e = RookMagic[sq];
        ulong mask = e.Mask & occupied;
        ulong hash = mask * e.Magic;
        int idx = (int)(hash >> e.Shift);

        return MagicTable[e.Offset + idx];
    }

    public static ulong GetBishopAttacksMagic(int sq, ulong occupied)
    {
        var e = BishopMagic[sq];
        ulong mask = e.Mask & occupied;
        ulong hash = mask * e.Magic;
        int idx = (int)(hash >> e.Shift);

        return MagicTable[e.Offset + idx];
    }

    public static ulong GetQueenAttacksMagic(int sq, ulong occupied) =>
        GetBishopAttacksMagic(sq, occupied) | GetRookAttacksMagic(sq, occupied);

    private static void InitMagic(
        MagicEntry[] entries,
        Func<int, ulong> getMask,
        Func<int, ulong, ulong> getLazy,
        List<ulong> table,
        Random rng,
        int fixedStride
    )
    {
        for (int sq = 0; sq < 64; sq++)
        {
            ulong mask = getMask(sq);
            int popCount = BitOperations.PopCount(mask);
            int count = 1 << popCount;
            ulong[] occupancies = new ulong[count];
            ulong[] attacks = new ulong[count];

            ulong sub = 0;
            for (int i = 0; i < count; i++)
            {
                occupancies[i] = sub;
                attacks[i] = getLazy(sq, sub);
                sub = (sub - mask) & mask;
            }

            int shift = 64 - popCount;
            ulong[] used = new ulong[count];
            ulong magic;

            while (true)
            {
                magic = RandomSparse(rng);
                if (TryMagic(magic, shift, occupancies, attacks, used))
                    break;
            }

            int offset = table.Count;
            entries[sq] = new MagicEntry(mask, magic, shift, offset);
            table.AddRange(used);

            if (fixedStride > 0)
            {
                if (count > fixedStride)
                    throw new InvalidOperationException("Magic slice exceeds its fixed stride.");

                for (int i = count; i < fixedStride; i++)
                    table.Add(0UL);
            }
        }
    }

    private static readonly MagicEntry[] RookFancyMagic = new MagicEntry[64];
    private static readonly MagicEntry[] BishopFancyMagic = new MagicEntry[64];
    private static readonly ulong[] FancyMagicTable;

    public static int PlainMagicTableLength => MagicTable.Length;
    public static int FancyMagicTableLength => FancyMagicTable.Length;
    public static int PextTableLength => PextTable.Length;

    public static ulong GetRookAttacksFancyMagic(int sq, ulong occupied)
    {
        var e = RookFancyMagic[sq];
        ulong mask = e.Mask & occupied;
        ulong hash = mask * e.Magic;
        int idx = (int)(hash >> e.Shift);

        return FancyMagicTable[e.Offset + idx];
    }

    public static ulong GetBishopAttacksFancyMagic(int sq, ulong occupied)
    {
        var e = BishopFancyMagic[sq];
        ulong mask = e.Mask & occupied;
        ulong hash = mask * e.Magic;
        int idx = (int)(hash >> e.Shift);

        return FancyMagicTable[e.Offset + idx];
    }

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
