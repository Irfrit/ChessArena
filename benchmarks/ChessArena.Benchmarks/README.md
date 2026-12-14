# ChessArena Benchmarks

Reproducible [BenchmarkDotNet](https://benchmarkdotnet.org/) and multi-threaded contention harnesses for `ChessArena.Domain` and `ChessArena.Application`.

## Harnesses

| File | Workload |
| --- | --- |
| [`MoveGenBenchmarks.cs`](MoveGenBenchmarks.cs) | Naive `[8,8]` board vs. bitboard legal move generation and `Perft(3)` (97,862 nodes) on Kiwipete |
| [`EngineBenchmarks.cs`](EngineBenchmarks.cs) | Leaf `Evaluator.Evaluate` and fixed-depth cold-transposition-table searches across 4 phases (Kiwipete D4, Startpos D5, Middlegame D4, Endgame D5) |
| [`Program.cs`](Program.cs) (`SliderBenchmarks`) | Sliding-piece attack lookups (`Rook`, `Bishop`, `Queen`): Lazy vs. `BMI2`/`PEXT` vs. Plain Magic vs. Fancy Magic (`OperationsPerInvoke = 1024`, deterministic `Random(42)` masks) |
| [`QueueBenchmarks.cs`](QueueBenchmarks.cs) | Single-threaded roundtrip latency: `lock + Queue<T>` vs. `Channel<T>` |
| [`LoadBenchmarks.cs`](LoadBenchmarks.cs) | Multi-threaded producer/consumer contention harness: `lock + Queue<T>` vs. `Channel<T>` |

## How to reproduce

Run from the repository root (requires .NET 11 SDK):

```bash
# MoveGenBenchmarks: Naive [8,8] vs. Bitboard on Kiwipete (legal movegen + Perft(3))
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks -- movegen

# EngineBenchmarks: evaluator and fixed-depth searches (cold TT)
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks -- engine

# SliderBenchmarks: Lazy vs. PEXT vs. Plain Magic vs. Fancy Magic (default)
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks

# QueueBenchmarks: single-threaded lock+Queue vs. Channel<T>
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks -- queue

# LoadBenchmarks: multi-threaded contention (lock+Queue vs. Channel<T>)
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks -- load
```

BenchmarkDotNet writes raw GitHub Markdown, CSV, and HTML reports to `BenchmarkDotNet.Artifacts/results/`.

## Raw BenchmarkDotNet output

### 1. Move generation (`MoveGenBenchmarks` — Kiwipete, 48 legal moves, `Perft(3)` = 97,862 nodes)

```
BenchmarkDotNet v0.15.8, Linux Omarchy
AMD Ryzen 7 5700X 1.74GHz, 1 CPU, 16 logical and 8 physical cores
.NET SDK 11.0.101
  [Host] : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3

Job=ShortRun  Toolchain=InProcessEmitToolchain  IterationCount=15
LaunchCount=1  WarmupCount=5
```

| Method                  | Mean           | Error        | StdDev       | Allocated |
| ----------------------- | -------------: | -----------: | -----------: | --------: |
| LegalMoveCount_Naive    |     2,580.3 ns |      8.87 ns |      7.86 ns |         - |
| LegalMoveCount_Bitboard |       843.2 ns |      1.64 ns |      1.54 ns |         - |
| Perft3_Naive            | 5,988,563.3 ns | 15,323.43 ns | 13,583.82 ns |         - |
| Perft3_Bitboard         | 1,863,473.2 ns |  4,832.93 ns |  4,520.73 ns |         - |

### 2. Sliding-piece attacks (`SliderBenchmarks` — hardware `BMI2`/`PEXT`)

```
BenchmarkDotNet v0.15.8, Linux Omarchy
AMD Ryzen 7 5700X 1.74GHz, 1 CPU, 16 logical and 8 physical cores
.NET SDK 11.0.101
  [Host] : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3

Job=ShortRun  Toolchain=InProcessEmitToolchain  IterationCount=15
LaunchCount=1  WarmupCount=5
```

| Method            |      Mean |     Error |    StdDev | Allocated |
| ----------------- | --------: | --------: | --------: | --------: |
| Rook_Lazy         | 5.2250 ns | 0.0290 ns | 0.0271 ns |         - |
| Rook_Pext         | 1.1196 ns | 0.0017 ns | 0.0014 ns |         - |
| Rook_Magic        | 1.3591 ns | 0.0034 ns | 0.0028 ns |         - |
| Rook_FancyMagic   | 1.3493 ns | 0.0026 ns | 0.0023 ns |         - |
| Bishop_Lazy       | 4.7338 ns | 0.0216 ns | 0.0202 ns |         - |
| Bishop_Pext       | 0.9577 ns | 0.0019 ns | 0.0018 ns |         - |
| Bishop_Magic      | 1.3269 ns | 0.0029 ns | 0.0027 ns |         - |
| Bishop_FancyMagic | 1.1670 ns | 0.0027 ns | 0.0024 ns |         - |
| Queen_Lazy        | 9.4455 ns | 0.0329 ns | 0.0292 ns |         - |
| Queen_Pext        | 1.6764 ns | 0.0043 ns | 0.0038 ns |         - |
| Queen_Magic       | 2.3386 ns | 0.0080 ns | 0.0075 ns |         - |
| Queen_FancyMagic  | 2.1988 ns | 0.0117 ns | 0.0103 ns |         - |

### 3. Engine search (`EngineBenchmarks` — incremental evaluation)

```
BenchmarkDotNet v0.15.8, Linux Omarchy
AMD Ryzen 7 5700X 1.74GHz, 1 CPU, 16 logical and 8 physical cores
.NET SDK 11.0.101
  [Host] : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3

Job=ShortRun  Toolchain=InProcessEmitToolchain  IterationCount=15
LaunchCount=1  WarmupCount=5
```

Each search calls `ResetTranspositionTable()` inside the benchmark body so every invocation searches from scratch instead of replaying a warm table (note: the 4 MiB `Array.Clear` is therefore included in the search timing).

| Method                   | Baseline      | Pass 2 (DeepSeek V4.1 Flash) | Pass 3 (Gemini 4 Neon) | Pass 4 (Gemini 4 Neon) | Pass 5 (Gemini 4 Neon) | Pass 6 (DeepSeek V4.1 Flash) | Total Gain           | Allocated |
| ------------------------ | ------------: | ---------------------------: | ---------------------: | ---------------------: | ---------------------: | ---------------------------: | -------------------: | --------: |
| Evaluate_Kiwipete        |     22.45 ns  |                    19.41 ns  |              18.96 ns  |              19.55 ns  |              19.55 ns  |              19.55 ns (same) | -12.9% (1.15x)       |         - |
| Evaluate_Middlegame      |     22.18 ns  |                    19.45 ns  |              18.72 ns  |              19.51 ns  |              19.51 ns  |              19.51 ns (same) | -12.0% (1.14x)       |         - |
| Search_Depth4_Kiwipete   |  6,498,987 ns |                 5,414,526 ns |           3,560,320 ns |           3,073,678 ns |           2,892,100 ns |                 2,825,209 ns | -56.5% (2.30x)       |         - |
| Search_Depth5_StartPos   |  1,373,201 ns |                 1,128,527 ns |             887,108 ns |             673,346 ns |             646,516 ns |                   517,761 ns | -62.3% (2.65x)       |         - |
| Search_Depth4_Middlegame |            —  |                           —  |                     —  |           1,694,500 ns |           1,541,200 ns |                 1,404,181 ns | -17.1% (1.21x vs P4) |         - |
| Search_Depth5_Endgame    |            —  |                           —  |                     —  |             284,974 ns |             253,850 ns |                   237,386 ns | -16.7% (1.20x vs P4) |         - |

`Evaluator.Evaluate` is the public O(pieces) reference using a single flat `int[12 * 64]` signed table; the engine itself reads an O(1) running score (`WhiteScore` seeded once, `MoveDelta` per make/unmake) and quiescence uses a dedicated capture/promotion-only move generator (`GeneratePseudoLegalCaptures`), skipping quiet moves and castling attack checks at leaf nodes.

Pass 6 added killer-move ordering in `Negamax` (two quiet cutoff moves per ply, folded into the existing capture-partition pass at scores below captures and promotions). Rerun in the same session against Pass 5 to remove thermal/frequency drift, it measured: `Search_Depth4_Kiwipete` 2,818,448 ns → 2,825,209 ns (+0.2%, neutral), `Search_Depth5_StartPos` 644,928 ns → 517,761 ns (-19.7%), `Search_Depth4_Middlegame` 1,502,124 ns → 1,404,181 ns (-6.5%), and `Search_Depth5_Endgame` 253,728 ns → 237,386 ns (-6.4%). Three other Pass 6 candidates — bitboard-shift full pawn generation, history-heuristic quiet ordering, and 16-byte `UndoState` packing — were neutral or regressive and reverted; see the root README's "What BenchmarkDotNet caught and reverted".

### 4. Queue concurrency (`QueueBenchmarks` — single-threaded baseline)

```
BenchmarkDotNet v0.15.8, Linux Omarchy
AMD Ryzen 7 5700X 1.74GHz, 1 CPU, 16 logical and 8 physical cores
.NET SDK 11.0.101
  [Host] : .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3

Job=ShortRun  Toolchain=InProcessEmitToolchain  IterationCount=3
LaunchCount=1  WarmupCount=3
```

| Method                 |      Mean |     Error |    StdDev | Allocated |
| ---------------------- | --------: | --------: | --------: | --------: |
| LockQueue_Roundtrip    |  9.174 ns | 5.0468 ns | 0.2766 ns |         - |
| ChannelSync_Roundtrip  | 20.943 ns | 5.2674 ns | 0.2887 ns |         - |
| ChannelAsync_Roundtrip | 28.800 ns | 0.8642 ns | 0.0474 ns |         - |

Under multi-threaded contention (`LoadBenchmarks`), `lock + Queue<T>` drops from 43.9 Mops/s to ~11 Mops/s due to coarse `Monitor` contention, while `Channel<T>` sustains ~34 Mops/s with async backpressure.
