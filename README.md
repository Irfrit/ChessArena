# ChessArena

> High-performance Chess Platform & UCI Bot Arena in C# / .NET 11.

Inspired by [Optimizing Bishop, Rook, and Queen Move Generation in a Chess Engine - Aryan Naraghi - CppCon 2026](https://www.youtube.com/watch?v=i4XWhpoKPDs)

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

## Architectural Choices & Trade-offs

- **Clean Architecture & Dependency Inversion (`.Domain` / `.Application` / `.Infrastructure` / `.Api`):**
  Domain has zero dependencies: chess rules, bitboards, and Alpha-Beta search need no HTTP, PostgreSQL, or Docker. Testing and benchmarks can compile fast without spinning up a database or containers. Everything points to Domain.
- **In-process Bounded `Channel<MatchJob>` + `SemaphoreSlim` vs. RabbitMQ:**
  We put a limit on the channel so memory doesn't grow to infinity, and `SemaphoreSlim` helps us control the amount of Docker containers at once. No RabbitMQ as there is no network hopping and simpler deploy. `ChessArena.Api` writes to Postgres (`Status = Queued`) before pushing to `Channel<MatchJob>`, and upon startup `MatchWorker` requeues any unfinished matches (replaying moves for bot games), giving crash persistence.
- **SignalR (WebSockets) vs. HTTP Polling:**
  Two-way channel allows us to have a fast and responsive UI, which is crucial in bullet games.
- **Two-stage Docker Sandboxing (Build vs. UCI Runtime):**
  Pushing a bot to the server, building it once, and caching the binary saves time over continuously rebuilding binaries (at the cost of higher disk usage). Stage 2 is simply running those Docker containers for a match.
- **PostgreSQL `ORDER BY "Id" FOR UPDATE` for Elo Updates:**
  Deterministic row-locking prevents deadlocks when two concurrent matches update overlapping bots.
- **Time controls + increment:**
  `GameSession` tracks remaining time with `Stopwatch`, adds increment (or 0) after each move, and passes arguments over UCI.
- **Separate Blitz / Rapid / Classical Elo:**
  Each bot and each player has a separate Elo ranking per time control.
- **2-Byte Zero-Allocation `Move` Struct (`readonly record struct Move(ushort Raw)`):**
  Packed into 16 bits (`From` 6 bits, `To` 6 bits, `Flags` 4 bits) instead of a 24-byte heap `class`. Fits 32 moves per 64-byte L1 cache line with zero GC pressure (saving ~115 MB of heap allocations during `perft(5)` alone), exhaustively verified across all 57,344 combinations in xUnit.
- **Hybrid Flat Bitboard + Mailbox `Board` Representation:**
  Stores 12 piece bitboards in a single contiguous `ulong[12]` (indexed by `(int)color * 6 + (int)type`, fitting in two 64-byte L1 cache lines with zero jagged-array pointer chasing), 3 precomputed occupancies (`White`, `Black`, `All`), and a `byte[64]` mailbox for `O(1)` square-to-piece lookups during captures and `RemovePiece` (trading 64 extra bytes to avoid up to 12 bitboard checks). Uses Little-Endian Rank-File (`A1 = 0 .. H8 = 63`) with a `Square` enum at readable boundaries and raw `int` indices on the hot path.
- **Sliding-piece attack lookup experiments:**
  - Implemented lazy ray casting, hardware `PEXT`, fixed-stride Plain Magic, and compact Fancy Magic lookup paths for rooks, bishops, and queens.
  - Plain Magic reserves 4096 `ulong` slots per rook square and 512 per bishop square: 294,912 entries total (**2,359,296 bytes**).
  - Fancy Magic and PEXT use per-square offsets in packed tables: 107,648 entries each (**861,184 bytes**).
  - Magic numbers and attack tables are currently generated at runtime. The benchmark setup initializes them before measuring lookup time.
  - Correctness checks compare lookup results with lazy ray casting over random occupancies and every relevant blocker subset.
  - PEXT is the preferred lookup when the CPU supports BMI2 (`SliderAttacks.PextSupported`), with guarded table initialization and tests; Fancy Magic is the pure-software fallback.

## Day 4 — Sliding Attacks and Benchmark Session

### Session notes

- **Goal:** Compare sliding-piece attack lookup methods by speed, memory footprint, and trade-offs.
- **Methods:** Lazy ray casting, PEXT, Plain Magic, and Fancy Magic.
- **Pieces:** Rook, bishop, and queen.
- **Command:** `dotnet run -c Release --project benchmarks/ChessArena.Benchmarks`
- **Correctness check:** `dotnet test -c Release` — 67/67 passing in 1 s (slider attack tables, full `MoveGenerator`, `Perft` 9.16M nodes, incremental Zobrist hashing across 97,862 Kiwipete nodes, FIDE `GameRules`, and `BuiltInEnginePlayer` tactical tests).
- **Table sizes:** PEXT — 107,648 entries / 861,184 bytes; Plain Magic — 294,912 entries / 2,359,296 bytes; Fancy Magic — 107,648 entries / 861,184 bytes.
- **Machine and benchmark settings:** AMD Ryzen 7 5700X (Zen 3, hardware BMI2/PEXT), .NET 11, BenchmarkDotNet 0.15.8 (`Job.ShortRun`, `InProcessEmitToolchain`, `[MemoryDiagnoser]`).

### Lookup timing results

| Piece  |     Lazy |     PEXT | Plain Magic | Fancy Magic |
| ------ | -------: | -------: | ----------: | ----------: |
| Rook   | 5.189 ns | 1.003 ns |    1.375 ns |    1.354 ns |
| Bishop | 4.621 ns | 1.017 ns |    1.284 ns |    1.238 ns |
| Queen  | 9.661 ns | 1.509 ns |    2.351 ns |    2.216 ns |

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

### Table memory footprint

| Implementation | `ulong` Entries |      Bytes | Size       |
| -------------- | --------------: | ---------: | ---------- |
| PEXT           |         107,648 |    861,184 | ~841 KiB   |
| Plain Magic    |         294,912 |  2,359,296 | ~2.25 MiB  |
| Fancy Magic    |         107,648 |    861,184 | ~841 KiB   |

### What I took away

- **Result:** PEXT is consistently fastest (~1.00 ns for rooks/bishops, `1.51 ns` for queens), as it is essentially Fancy Magic implemented in dedicated hardware on Zen 3+.
- **Trade-off:** Fancy Magic beats Plain Magic on both speed and memory — faster lookups despite the per-square offset add, while using ~2.74x less RAM (`861,184` vs. `2,359,296` bytes), which fits much better in CPU cache.
- **Hardware caveat (microcode `PEXT` trap):** `Bmi2.X64.IsSupported` only checks instruction support, not hardware speed. On older AMD **Zen 1 / Zen+ / Zen 2** CPUs (Ryzen 1000–3000), `PEXT` is implemented in ~18-cycle microcode instead of dedicated 3-cycle silicon (Intel Haswell+ and AMD Zen 3+), making **Fancy Magic** significantly faster than `PEXT` on those processors.
- **Next:** `ChessArena.Application` (`EloCalculator`, `GameSession` with clocks/increment, `MatchmakingService`, bounded `Channel<MatchJob>`, LINQ stats).

## Roadmap

- [x] Day 1: Runtime & solution architecture design
- [x] Day 2: 6-project `.NET 11` solution scaffolding, 2-byte bit-packed `Move` struct & exhaustive xUnit suite
- [x] Day 3: Hybrid flat `ulong[12]` bitboard + `byte[64]` mailbox `Board`, `Square` enum, FEN parser & xUnit tests (`21/21` passing)
- [x] Day 4: Attack tables (Knights/Kings/Pawns), sliding attack lookups (Lazy, PEXT, Plain Magic, Fancy Magic) with BMI2 guard, exhaustive occupancy tests, BenchmarkDotNet suite, and `IsSquareAttacked`
- [x] Day 5: Complete zero-allocation `Span<Move>` pseudo-legal `MoveGenerator`, `UndoState`, branchless 64-byte `CastlingMask`, `MakeMove` / `UnmakeMove`, and `Perft` verification — Startpos Depth 5 (`4,865,609`) & Kiwipete Depth 4 (`4,085,603`) passing on first run (`55/55` in `1 s`)
- [x] Day 6: Completed `ChessArena.Domain` — incremental O(1) Zobrist hashing (`Zobrist.cs`), FIDE `GameRules` (checkmate, stalemate, 50-move, 3-fold, insufficient material), `Evaluator` (material + PSTs), `IMoveProvider` Strategy interface, and `BuiltInEnginePlayer` (Iterative Deepening, Negamax, Alpha-Beta, MVV-LVA, Quiescence, Transposition Table) — `67/67` passing in `1 s`
- [ ] `GameSession` (clocks + increment), `EloCalculator`, bounded `Channel<MatchJob>`, `MatchWorker`, SignalR `GameHub`
- [ ] Two-stage Docker UCI sandbox & PostgreSQL Elo leaderboard
- [ ] Responsive React + `react-chessboard` UI & concurrency/cache benchmarks (`BenchmarkDotNet` + Linux `perf`)
