using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using ChessArena.Benchmarks;
using ChessArena.Domain;

if (args.Contains("print-magics", StringComparer.OrdinalIgnoreCase))
{
    SliderAttacks.PrintMagicNumbers();
    return;
}

if (args.Contains("export-tables", StringComparer.OrdinalIgnoreCase))
{
    SliderAttacks.ExportMagicTables(
        Path.GetFullPath("src/ChessArena.Domain/Generated/GeneratedSliderAttackTables.cs")
    );
    return;
}

var config = ManualConfig
    .Create(DefaultConfig.Instance)
    .AddJob(
        Job.ShortRun
            .WithWarmupCount(5)
            .WithIterationCount(15)
            .WithToolchain(InProcessEmitToolchain.Instance)
    );

if (args.Contains("movegen", StringComparer.OrdinalIgnoreCase))
{
    BenchmarkRunner.Run<MoveGenBenchmarks>(config, args.Skip(1).ToArray());
    return;
}

if (args.Contains("engine", StringComparer.OrdinalIgnoreCase))
{
    BenchmarkRunner.Run<EngineBenchmarks>(config, args.Skip(1).ToArray());
    return;
}


if (args.Contains("load", StringComparer.OrdinalIgnoreCase))
{
    await LoadBenchmarks.RunAsync();
    return;
}


if (args.Contains("queue", StringComparer.OrdinalIgnoreCase))
{
    BenchmarkRunner.Run<QueueBenchmarks>(config, args.Skip(1).ToArray());
    return;
}

BenchmarkRunner.Run<SliderBenchmarks>(config, args);

PrintTableSize("PEXT", SliderAttacks.PextTableLength);
PrintTableSize("Plain magic", SliderAttacks.PlainMagicTableLength);
PrintTableSize("Fancy magic", SliderAttacks.FancyMagicTableLength);

static void PrintTableSize(string name, int entries)
{
    Console.WriteLine($"{name}: {entries:N0} entries, {entries * sizeof(ulong):N0} bytes");
}

[MemoryDiagnoser]
public class SliderBenchmarks
{
    private readonly ulong[] _occ = new ulong[1024];
    private readonly int[] _sq = new int[1024];

    [GlobalSetup]
    public void Setup()
    {
        var rng = new Random(42);
        for (int i = 0; i < _occ.Length; i++)
        {
            _occ[i] = ((ulong)(uint)rng.Next() << 32) | (uint)rng.Next();
            _sq[i] = i & 63;
        }

        // Initialize generated lookup tables before measurement.
        SliderAttacks.GetRookAttacksMagic(0, 0);
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Rook_Lazy()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= Attacks.GetRookAttacksLazy(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Rook_Pext()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= SliderAttacks.GetRookAttacksPext(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Rook_Magic()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= SliderAttacks.GetRookAttacksMagic(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Rook_FancyMagic()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= SliderAttacks.GetRookAttacksFancyMagic(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Bishop_Lazy()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= Attacks.GetBishopAttacksLazy(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Bishop_Pext()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= SliderAttacks.GetBishopAttacksPext(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Bishop_Magic()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= SliderAttacks.GetBishopAttacksMagic(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Bishop_FancyMagic()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= SliderAttacks.GetBishopAttacksFancyMagic(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Queen_Lazy()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= Attacks.GetQueenAttacksLazy(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Queen_Pext()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= SliderAttacks.GetQueenAttacksPext(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Queen_Magic()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= SliderAttacks.GetQueenAttacksMagic(_sq[i], _occ[i]);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public ulong Queen_FancyMagic()
    {
        ulong acc = 0;
        for (int i = 0; i < 1024; i++)
            acc ^= SliderAttacks.GetQueenAttacksFancyMagic(_sq[i], _occ[i]);
        return acc;
    }
}
