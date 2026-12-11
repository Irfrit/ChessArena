# ChessArena

> High-performance Chess Platform & UCI Bot Arena built in C# / .NET 11.

Inspired by [Optimizing Bishop, Rook, and Queen Move Generation in a Chess Engine — Aryan Naraghi (CppCon)](https://www.youtube.com/watch?v=i4XWhpoKPDs).

## Overview

ChessArena is a full-stack chess platform and bot arena where humans and sandboxed UCI chess bots compete across Blitz, Rapid, and Classical time controls with live games and Elo leaderboards. The core chess engine (`ChessArena.Domain`) is written from scratch in zero-allocation C# using bitboards, hardware `BMI2`/`PEXT` and Fancy Magic slider lookups, incremental Zobrist hashing, and an Alpha-Beta/Quiescence/Transposition-Table search.

## Architecture

![ChessArena Runtime Architecture](docs/architecture.png)

### Solution Dependency Graph

```mermaid
flowchart LR
    Api["ChessArena.Api"] --> Application["ChessArena.Application"]
    Api --> Infrastructure["ChessArena.Infrastructure"]
    Infrastructure --> Application
    Application --> Domain["ChessArena.Domain"]
    Tests["ChessArena.Tests"] --> Domain & Application & Infrastructure
    Benchmarks["ChessArena.Benchmarks"] --> Domain & Application
```

- **Clean Architecture & Dependency Inversion:** `ChessArena.Domain` has zero external dependencies — rules, bitboards, and engine search compile and run in ~1 s without spinning up PostgreSQL, HTTP, or Docker.

## Key Engineering Decisions

### Chess Engine (`ChessArena.Domain`)
- **2-Byte Zero-Allocation `Move` (`readonly record struct Move(ushort Raw)`):** Packs `From` (6 bits), `To` (6 bits), and `Flags` (4 bits) into 16 bits instead of a 24+ byte heap `class` — fits 32 moves per 64-byte L1 cache line with zero GC pressure.
- **Hybrid Flat Bitboard + Mailbox `Board`:** Contiguous `ulong[12]` piece bitboards (2 L1 cache lines, no jagged arrays), `ulong[3]` occupancies (`White`, `Black`, `All`), and a `byte[64]` mailbox for `O(1)` square-to-piece lookups during captures and `RemovePiece`. Uses Little-Endian Rank-File (`A1 = 0 .. H8 = 63`).
- **Zero-Alloc Move Generation & `MakeMove`/`UnmakeMove`:** Generates pseudo-legal moves into caller-owned `stackalloc Move[256]` (`Span<Move>`), updates castling rights via a branchless 64-byte `CastlingMask`, and restores irreversible state from a stack-only `UndoState` struct. Verified with `Perft` on **Startpos Depth 5 (`4,865,609`)** and **Kiwipete Depth 4 (`4,085,603`)**.
- **Incremental Zobrist Hashing & FIDE `GameRules`:** `O(1)` XOR hash updates in `PutPiece`/`RemovePiece`/`MakeMove` (verified across all 97,862 Kiwipete Depth 3 nodes + transpositions) and FIDE-priority game status detection (checkmate, stalemate, 50-move, 3-fold repetition, insufficient material).
- **Built-in Engine (`BuiltInEnginePlayer : IMoveProvider`):** Strategy-pattern move provider implementing Iterative Deepening, Negamax with Alpha-Beta pruning, MVV-LVA move ordering (`PickNextMove`), Quiescence search, and a 262,144-entry fixed-size Transposition Table.

### Platform & Infrastructure (In Progress)
- **Bounded `Channel<MatchJob>` + `SemaphoreSlim`:** Caps queued matches in memory and limits concurrent Docker bot containers without RabbitMQ overhead; unfinished matches persist in PostgreSQL (`Status = Queued`) for crash recovery on startup.
- **Two-Stage Docker UCI Sandboxing:** Stage 1 builds and caches uploaded bot binaries once; Stage 2 runs matches inside locked-down containers (`--network none`, CPU/RAM/PID limits, read-only root FS).
- **Deadlock-Free Elo Updates:** Separate Blitz/Rapid/Classical Elo ratings updated in PostgreSQL using deterministic `ORDER BY "Id" FOR UPDATE` row locking.
- **Real-Time UI:** ASP.NET Core SignalR (WebSockets) paired with **Svelte 5 + `chessground`** (Lichess's open-source board library) for smooth bullet clocks and GPU-composited piece movement.

## Benchmarks — Sliding-Piece Attack Lookups

Measured with **.NET 11**, **BenchmarkDotNet 0.15.8** (`Job.ShortRun`, `InProcessEmitToolchain`, `[MemoryDiagnoser]`, **`0 B` allocated** across all methods) on two AMD microarchitectures to empirically verify the **Zen 2 microcode `PEXT` trap**:

- **Zen 3 (hardware `BMI2`/`PEXT`):** AMD Ryzen 7 5700X (8c/16t, Linux)
- **Zen 2 (microcode `BMI2`/`PEXT`):** AMD Ryzen 5 3600 (6c/12t, Windows 11, median across 5 runs)

### Zen 3 vs. Zen 2 Lookup Latency (`0 B` allocated)

| Piece  | CPU   |      Lazy |      PEXT | Plain Magic | Fancy Magic | Winner on CPU              |
| ------ | ----- | --------: | --------: | ----------: | ----------: | -------------------------- |
| Rook   | Zen 3 |  5.189 ns | **1.003 ns** |    1.375 ns |    1.354 ns | **PEXT** (1.35× vs Fancy)  |
| Rook   | Zen 2 |  7.135 ns | 15.444 ns |    1.817 ns | **1.832 ns** | **Magic/Fancy** (**8.4× vs PEXT!**) |
| Bishop | Zen 3 |  4.621 ns | **1.017 ns** |    1.284 ns |    1.238 ns | **PEXT** (1.22× vs Fancy)  |
| Bishop | Zen 2 |  6.712 ns | 12.038 ns |    1.784 ns | **1.670 ns** | **Fancy Magic** (**7.2× vs PEXT!**) |
| Queen  | Zen 3 |  9.661 ns | **1.509 ns** |    2.351 ns |    2.216 ns | **PEXT** (1.47× vs Fancy)  |
| Queen  | Zen 2 | 13.742 ns | 25.190 ns |    3.095 ns | **3.000 ns** | **Fancy Magic** (**8.4× vs PEXT!**) |

<details>
<summary>Full BenchmarkDotNet output (Zen 3 single run &amp; Zen 2 5-run median/mean)</summary>

#### AMD Ryzen 7 5700X (Zen 3)

| Method            |     Mean |     Error |    StdDev | Allocated |
| ----------------- | -------: | --------: | --------: | --------: |
| Rook_Lazy         | 5.189 ns | 0.1355 ns | 0.0074 ns |         - |
| Rook_Pext         | 1.003 ns | 0.0784 ns | 0.0043 ns |         - |
| Rook_Magic        | 1.375 ns | 0.0830 ns | 0.0046 ns |         - |
| Rook_FancyMagic   | 1.354 ns | 0.0721 ns | 0.0039 ns |         - |
| Bishop_Lazy       | 4.621 ns | 0.3947 ns | 0.0216 ns |         - |
| Bishop_Pext       | 1.017 ns | 0.7892 ns | 0.0433 ns |         - |
| Bishop_Magic      | 1.284 ns | 0.1559 ns | 0.0085 ns |         - |
| Bishop_FancyMagic | 1.238 ns | 0.7902 ns | 0.0433 ns |         - |
| Queen_Lazy        | 9.661 ns | 1.3504 ns | 0.0740 ns |         - |
| Queen_Pext        | 1.509 ns | 0.3201 ns | 0.0175 ns |         - |
| Queen_Magic       | 2.351 ns | 0.5375 ns | 0.0295 ns |         - |
| Queen_FancyMagic  | 2.216 ns | 0.1721 ns | 0.0094 ns |         - |

#### AMD Ryzen 5 3600 (Zen 2, 5 runs)

| Method            |   Median |     Mean |    Run 1 |    Run 2 |    Run 3 |    Run 4 |    Run 5 |
| ----------------- | -------: | -------: | -------: | -------: | -------: | -------: | -------: |
| Rook_Lazy         |  7.135 ns |  7.138 ns |  7.135 ns |  6.890 ns |  7.086 ns |  7.286 ns |  7.293 ns |
| Rook_Pext         | 15.444 ns | 15.455 ns | 15.546 ns | 15.361 ns | 15.444 ns | 15.440 ns | 15.482 ns |
| Rook_Magic        |  1.817 ns |  1.842 ns |  1.814 ns |  1.920 ns |  1.817 ns |  1.841 ns |  1.817 ns |
| Rook_FancyMagic   |  1.832 ns |  1.815 ns |  1.892 ns |  1.882 ns |  1.743 ns |  1.832 ns |  1.727 ns |
| Bishop_Lazy       |  6.712 ns |  6.841 ns |  6.670 ns |  6.712 ns |  6.786 ns |  7.413 ns |  6.623 ns |
| Bishop_Pext       | 12.038 ns | 12.262 ns | 12.055 ns | 12.032 ns | 12.038 ns | 13.156 ns | 12.027 ns |
| Bishop_Magic      |  1.784 ns |  1.803 ns |  1.784 ns |  1.848 ns |  1.698 ns |  1.997 ns |  1.690 ns |
| Bishop_FancyMagic |  1.670 ns |  1.706 ns |  1.665 ns |  1.670 ns |  1.660 ns |  1.862 ns |  1.674 ns |
| Queen_Lazy        | 13.742 ns | 13.723 ns | 13.558 ns | 13.458 ns | 13.826 ns | 14.033 ns | 13.742 ns |
| Queen_Pext        | 25.190 ns | 25.734 ns | 24.897 ns | 25.263 ns | 25.190 ns | 28.492 ns | 24.828 ns |
| Queen_Magic       |  3.095 ns |  3.237 ns |  3.095 ns |  3.364 ns |  3.064 ns |  3.620 ns |  3.040 ns |
| Queen_FancyMagic  |  3.000 ns |  3.013 ns |  3.000 ns |  3.041 ns |  2.838 ns |  3.186 ns |  3.000 ns |

</details>

### Table Memory Footprint

| Implementation | `ulong` Entries |     Bytes | Size      |
| -------------- | --------------: | --------: | --------- |
| PEXT           |         107,648 |   861,184 | ~841 KiB  |
| Plain Magic    |         294,912 | 2,359,296 | ~2.25 MiB |
| Fancy Magic    |         107,648 |   861,184 | ~841 KiB  |

### Takeaways
- **Within-CPU comparison proves the Zen 2 microcode `PEXT` trap (apples-to-apples, independent of clock speed or OS):**
  - On **Zen 3** (hardware `BMI2`), `PEXT` beats Fancy Magic by **1.22–1.47×** (`1.003 ns` vs `1.354 ns` rook; `1.509 ns` vs `2.216 ns` queen).
  - On **Zen 2** (microcode `BMI2`), `Bmi2.X64.IsSupported` still returns `true`, yet `PEXT` is **7.2–8.4× slower** than Fancy Magic on the exact same CPU (`15.444 ns` vs `1.832 ns` rook; `25.190 ns` vs `3.000 ns` queen) — and even **1.8–2.2× slower** than naive Lazy ray casting!
- **Fancy Magic beats Plain Magic on both speed and memory:** uses **2.74× less RAM** (`841 KiB` vs `2.25 MiB`) for better cache locality while beating Plain Magic on both CPUs (overall 5-run mean on Zen 2 and single run on Zen 3).
- **Engineering takeaway:** Checking `Bmi2.X64.IsSupported` alone is not enough for optimal dispatch — production engines either ship separate `bmi2` vs `avx2` builds (Stockfish) or run a quick startup micro-benchmark / CPUID family check to fall back to Fancy Magic on Zen 1–2.

## Running Locally

```bash
# Run all unit, Perft, Zobrist, GameRules, Engine, Application, and EF Core tests (76/76 passing in ~1 s)
dotnet test -c Release

# Run the sliding-attack BenchmarkDotNet suite
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks
```

## Roadmap

- [x] **Architecture & Solution Setup:** Runtime diagram, 6-project `.NET 11` Clean Architecture solution
- [x] **Core Domain & Move Generation:** 2-byte `Move`, hybrid bitboard+mailbox `Board`, FEN parser, attack tables (Lazy, PEXT, Plain & Fancy Magic), zero-alloc `MoveGenerator`, `MakeMove`/`UnmakeMove`, `Perft` (Startpos D5 & Kiwipete D4)
- [x] **Rules & Built-in Engine:** Incremental Zobrist hashing, FIDE `GameRules`, `Evaluator` (material + PSTs), `IMoveProvider`, `BuiltInEnginePlayer` (Alpha-Beta, MVV-LVA, Quiescence, Transposition Table) — `67/67` tests passing
- [x] **Application Layer:** `TimeControl`, `EloCalculator`, `GameSession` (clocks + increment + Observer events), `MoveProviderFactory` (Factory + DI), bounded `MatchQueue` (`Channel<MatchJob>`), and LINQ `LeaderboardService` (`76/76` tests passing)
- [ ] **Infrastructure Layer (in progress):** EF Core `Entities` & `AppDbContext` (`Npgsql.EntityFrameworkCore.PostgreSQL` + `Microsoft.EntityFrameworkCore.Sqlite`) done; next: `MatchRepository` (deadlock-free Elo transactions + crash recovery), SQLite integration tests, and two-stage Docker `UciDockerBotPlayer`
- [ ] **API & Frontend:** REST API + JWT + SignalR `GameHub` + `MatchWorker` + **Svelte 5 + `chessground`** UI
- [ ] **Final Benchmarks:** Naive vs. Bitboard move gen, `lock` vs. `Channel`, and Linux `perf stat` cache analysis
