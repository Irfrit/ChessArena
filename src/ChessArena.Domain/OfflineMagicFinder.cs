using System;
using System.Numerics;
using System.Threading.Tasks;

public static class OfflineMagicFinder
{
    private const int TriesPerWidth = 2_000_000;
    private const ulong TopRank = 0xFF00000000000000UL;

    public static void Run()
    {
        foreach (bool rook in new[] { true, false })
        {
            var magics = new ulong[64];
            var bits = new int[64];

            Parallel.For(
                0,
                64,
                sq =>
                {
                    ulong mask = rook ? RookMask(sq) : BishopMask(sq);
                    int popCount = BitOperations.PopCount(mask);

                    // Carry-Rippler: enumerate every subset of the mask once.
                    int n = 1 << popCount;
                    var occupancies = new ulong[n];
                    var attacks = new ulong[n];
                    int i = 0;
                    ulong subset = 0;
                    do
                    {
                        occupancies[i] = subset;
                        attacks[i] = rook ? RookAttacks(sq, subset) : BishopAttacks(sq, subset);
                        i++;
                        subset = (subset - mask) & mask;
                    } while (subset != 0);

                    var rng = new Random(42 + sq);
                    var table = new ulong[1 << popCount];
                    var stamp = new int[1 << popCount];
                    int epoch = 0;

                    for (int tryBits = Math.Max(1, popCount - 2); tryBits <= popCount; tryBits++)
                    {
                        bool unlimited = tryBits == popCount;
                        for (long t = 0; unlimited || t < TriesPerWidth; t++)
                        {
                            ulong c = NextU64(rng) & NextU64(rng) & NextU64(rng); // sparse
                            if (popCount >= 6 && BitOperations.PopCount((mask * c) & TopRank) < 6)
                                continue;

                            if (TryMagic(c, tryBits, occupancies, attacks, table, stamp, ++epoch))
                            {
                                magics[sq] = c; // each thread writes only its own index
                                bits[sq] = tryBits;
                                return;
                            }
                        }
                    }
                }
            );

            Print(rook ? "Rook" : "Bishop", magics, bits);
        }
    }

    private static ulong NextU64(Random rng) =>
        (ulong)rng.NextInt64() ^ ((ulong)rng.NextInt64() << 1);

    // Constructive collisions (same attack set) are allowed; destructive ones fail.
    private static bool TryMagic(
        ulong magic,
        int bits,
        ulong[] occ,
        ulong[] atk,
        ulong[] table,
        int[] stamp,
        int epoch
    )
    {
        int shift = 64 - bits;
        for (int i = 0; i < occ.Length; i++)
        {
            int idx = (int)((occ[i] * magic) >> shift);
            if (stamp[idx] != epoch)
            {
                stamp[idx] = epoch;
                table[idx] = atk[i];
            }
            else if (table[idx] != atk[i])
            {
                return false;
            }
        }
        return true;
    }

    // ---- Offline generation (provenance for GeneratedSliderAttackTables) ----
    // Not called at runtime: SliderAttacks consumes the precomputed tables.
    // Kept here to show how the plain/fancy magics and tables were produced.

    private readonly record struct MagicEntry(ulong Mask, ulong Magic, int Shift, int Offset);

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

    private static void Print(string name, ulong[] magics, int[] bits)
    {
        Console.WriteLine($"// {name} magics");
        Console.WriteLine($"public static readonly ulong[] {name}Magics =");
        Console.WriteLine("{");
        for (int r = 0; r < 8; r++)
        {
            Console.Write("    ");
            for (int f = 0; f < 8; f++)
                Console.Write($"0x{magics[r * 8 + f]:X16}UL,{(f < 7 ? " " : "")}");
            Console.WriteLine();
        }
        Console.WriteLine("};");

        Console.WriteLine($"public static readonly int[] {name}Bits =");
        Console.WriteLine("{");
        for (int r = 0; r < 8; r++)
        {
            Console.Write("    ");
            for (int f = 0; f < 8; f++)
                Console.Write($"{bits[r * 8 + f]},{(f < 7 ? " " : "")}");
            Console.WriteLine();
        }
        Console.WriteLine("};");

        long entries = 0;
        for (int sq = 0; sq < 64; sq++)
            entries += 1L << bits[sq];
        Console.WriteLine($"// {name} table: {entries} entries = {entries * 8 / 1024} KiB");
        Console.WriteLine();
    }

    // ---- masks & slow attack generation (sq = rank * 8 + file) ----

    private static ulong RookMask(int sq)
    {
        int r = sq / 8,
            f = sq % 8;
        ulong m = 0;
        for (int i = r + 1; i <= 6; i++)
            m |= 1UL << (i * 8 + f);
        for (int i = r - 1; i >= 1; i--)
            m |= 1UL << (i * 8 + f);
        for (int i = f + 1; i <= 6; i++)
            m |= 1UL << (r * 8 + i);
        for (int i = f - 1; i >= 1; i--)
            m |= 1UL << (r * 8 + i);
        return m;
    }

    private static ulong BishopMask(int sq)
    {
        int r = sq / 8,
            f = sq % 8;
        ulong m = 0;
        for (int i = r + 1, j = f + 1; i <= 6 && j <= 6; i++, j++)
            m |= 1UL << (i * 8 + j);
        for (int i = r + 1, j = f - 1; i <= 6 && j >= 1; i++, j--)
            m |= 1UL << (i * 8 + j);
        for (int i = r - 1, j = f + 1; i >= 1 && j <= 6; i--, j++)
            m |= 1UL << (i * 8 + j);
        for (int i = r - 1, j = f - 1; i >= 1 && j >= 1; i--, j--)
            m |= 1UL << (i * 8 + j);
        return m;
    }

    private static ulong RookAttacks(int sq, ulong occ) =>
        Ray(sq, occ, 1, 0) | Ray(sq, occ, -1, 0) | Ray(sq, occ, 0, 1) | Ray(sq, occ, 0, -1);

    private static ulong BishopAttacks(int sq, ulong occ) =>
        Ray(sq, occ, 1, 1) | Ray(sq, occ, 1, -1) | Ray(sq, occ, -1, 1) | Ray(sq, occ, -1, -1);

    private static ulong Ray(int sq, ulong occ, int dr, int df)
    {
        ulong a = 0;
        for (
            int r = sq / 8 + dr, f = sq % 8 + df;
            r is >= 0 and <= 7 && f is >= 0 and <= 7;
            r += dr, f += df
        )
        {
            ulong b = 1UL << (r * 8 + f);
            a |= b;
            if ((occ & b) != 0)
                break;
        }
        return a;
    }
}
