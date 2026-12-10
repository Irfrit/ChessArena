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

Measured on **AMD Ryzen 7 5700X** (Zen 3, hardware `BMI2`/`PEXT`), **.NET 11**, **BenchmarkDotNet 0.15.8** (`Job.ShortRun`, `InProcessEmitToolchain`, `[MemoryDiagnoser]`).

### Lookup Latency (`0 B` allocated across all methods)

| Piece  |     Lazy |     PEXT | Plain Magic | Fancy Magic |
| ------ | -------: | -------: | ----------: | ----------: |
| Rook   | 5.189 ns | 1.003 ns |    1.375 ns |    1.354 ns |
| Bishop | 4.621 ns | 1.017 ns |    1.284 ns |    1.238 ns |
| Queen  | 9.661 ns | 1.509 ns |    2.351 ns |    2.216 ns |

<details>
<summary>Full BenchmarkDotNet output (Mean / Error / StdDev / Allocated)</summary>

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

</details>

### Table Memory Footprint

| Implementation | `ulong` Entries |     Bytes | Size      |
| -------------- | --------------: | --------: | --------- |
| PEXT           |         107,648 |   861,184 | ~841 KiB  |
| Plain Magic    |         294,912 | 2,359,296 | ~2.25 MiB |
| Fancy Magic    |         107,648 |   861,184 | ~841 KiB  |

### Takeaways
- **PEXT wins on Zen 3+ / Haswell+:** ~1.00 ns for rooks and bishops (`1.51 ns` for queens), ~5–6× faster than lazy ray casting.
- **Fancy Magic beats Plain Magic on both speed and memory:** faster lookups despite the per-square offset add, while using **2.74× less RAM** (`841 KiB` vs `2.25 MiB`) for better cache locality.
- **Microcode `PEXT` caveat:** `Bmi2.X64.IsSupported` only checks instruction availability, not speed. On AMD **Zen 1 / Zen+ / Zen 2** (Ryzen 1000–3000), `PEXT` runs in ~18-cycle microcode rather than dedicated 3-cycle silicon, making **Fancy Magic** faster there. `SliderAttacks` guards PEXT initialization behind `PextSupported` and falls back to Fancy Magic on non-BMI2 CPUs.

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
