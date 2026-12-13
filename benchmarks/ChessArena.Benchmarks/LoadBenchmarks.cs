using System.Diagnostics;
using System.Threading.Channels;
using ChessArena.Domain;

namespace ChessArena.Benchmarks;

// Load test: rook attacks + queue/channel roundtrips under parallel load (1..16 threads).
// Not BenchmarkDotNet — a fixed-iteration throughput harness to observe scaling/contention
// when many cores hammer shared tables / queues.
public static class LoadBenchmarks
{
    public static async Task RunAsync()
    {
        RunRookLoad();
        await RunQueueLoadAsync();
    }

    private static void RunRookLoad()
    {
        const int iterations = 4_000_000;
        var occ = new ulong[1024];
        var sq = new int[1024];
        var rng = new Random(42);
        for (int i = 0; i < occ.Length; i++)
        {
            occ[i] = ((ulong)(uint)rng.Next() << 32) | (uint)rng.Next();
            sq[i] = i & 63;
        }

        // Initialize generated magic tables before measurement.
        SliderAttacks.GetRookAttacksMagic(0, 0);

        var methods = new (string Name, Func<int, ulong, ulong> Fn)[]
        {
            ("Lazy", Attacks.GetRookAttacksLazy),
            ("PEXT", SliderAttacks.GetRookAttacksPext),
            ("Magic", SliderAttacks.GetRookAttacksMagic),
            ("FancyMagic", SliderAttacks.GetRookAttacksFancyMagic),
        };

        Console.WriteLine("=== Rook attacks under load ===");
        foreach (var (name, fn) in methods)
        {
            ulong sink = 0;
            for (int i = 0; i < 200_000; i++)
                sink ^= fn(sq[i & 1023], occ[i & 1023]);

            Console.WriteLine($"--- {name} (sink={sink:X16}) ---");
            foreach (int threads in new[] { 1, 2, 4, 8, 16 })
            {
                ulong total = 0;
                object totalGate = new();
                var sw = Stopwatch.StartNew();
                if (threads == 1)
                {
                    ulong acc = 0;
                    for (int i = 0; i < iterations; i++)
                        acc ^= fn(sq[i & 1023], occ[i & 1023]);
                    total = acc;
                }
                else
                {
                    Parallel.For(
                        0,
                        iterations,
                        new ParallelOptions { MaxDegreeOfParallelism = threads },
                        () => 0UL,
                        (i, _, local) => local ^ fn(sq[i & 1023], occ[i & 1023]),
                        local =>
                        {
                            lock (totalGate)
                                total ^= local;
                        }
                    );
                }
                sw.Stop();

                double secs = sw.Elapsed.TotalSeconds;
                double mops = iterations / secs / 1_000_000.0;
                double nsPerOp = sw.Elapsed.TotalNanoseconds / iterations;
                Console.WriteLine(
                    $"  threads={threads,2}  {mops,10:N1} Mops/s  ({nsPerOp:F2} ns/op aggregate)"
                );
            }
        }
    }

    private static async Task RunQueueLoadAsync()
    {
        const int iterations = 1_000_000;
        Console.WriteLine("=== Queue roundtrip under load (shared queue, enqueue+dequeue per op) ===");

        foreach (int threads in new[] { 1, 2, 4, 8, 16 })
        {
            // lock + Queue<T>
            {
                var queue = new Queue<int>();
                object gate = new();
                long total = 0;
                var sw = Stopwatch.StartNew();
                Parallel.For(
                    0,
                    iterations,
                    new ParallelOptions { MaxDegreeOfParallelism = threads },
                    () => 0L,
                    (i, _, local) =>
                    {
                        lock (gate)
                        {
                            queue.Enqueue(i);
                            local += queue.Dequeue();
                        }
                        return local;
                    },
                    local => Interlocked.Add(ref total, local)
                );
                sw.Stop();
                Report("lock+Queue", threads, iterations, sw, total);
            }

            // Channel, synchronous TryWrite/TryRead from many threads
            {
                var channel = Channel.CreateBounded<int>(
                    new BoundedChannelOptions(1024)
                    {
                        FullMode = BoundedChannelFullMode.Wait,
                        SingleWriter = false,
                        SingleReader = false,
                    }
                );
                long total = 0;
                var sw = Stopwatch.StartNew();
                Parallel.For(
                    0,
                    iterations,
                    new ParallelOptions { MaxDegreeOfParallelism = threads },
                    () => 0L,
                    (i, _, local) =>
                    {
                        if (channel.Writer.TryWrite(i) && channel.Reader.TryRead(out int v))
                            local += v;
                        return local;
                    },
                    local => Interlocked.Add(ref total, local)
                );
                sw.Stop();
                Report("Channel sync", threads, iterations, sw, total);
            }

            // Channel, async WriteAsync/ReadAsync per thread (the MatchQueue pattern)
            {
                var channel = Channel.CreateBounded<int>(
                    new BoundedChannelOptions(1024)
                    {
                        FullMode = BoundedChannelFullMode.Wait,
                        SingleWriter = false,
                        SingleReader = false,
                    }
                );
                int perThread = iterations / threads;
                var sw = Stopwatch.StartNew();
                var tasks = Enumerable.Range(0, threads)
                    .Select(async _ =>
                    {
                        long local = 0;
                        for (int i = 0; i < perThread; i++)
                        {
                            await channel.Writer.WriteAsync(i);
                            local += await channel.Reader.ReadAsync();
                        }
                        return local;
                    })
                    .ToArray();
                long[] results = await Task.WhenAll(tasks);
                sw.Stop();
                Report("Channel async", threads, iterations, sw, results.Sum());
            }
        }
    }

    private static void Report(string name, int threads, int iterations, Stopwatch sw, long total)
    {
        double secs = sw.Elapsed.TotalSeconds;
        double mops = iterations / secs / 1_000_000.0;
        double nsPerOp = sw.Elapsed.TotalNanoseconds / iterations;
        Console.WriteLine(
            $"  {name,-14} threads={threads,2}  {mops,10:N1} Mops/s  ({nsPerOp:F2} ns/op aggregate, sum={total})"
        );
    }
}
