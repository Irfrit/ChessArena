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
  - PEXT is the preferred lookup when the CPU supports BMI2; Fancy Magic is the fallback. **[Finish and verify the BMI2 guard in table initialization before claiming fallback support.]**

## Day 4 — Sliding Attacks and Benchmark Session

Use this scaffold to write the session in your own words. Replace the bracketed prompts and timing placeholders with the latest run's results.

### Session notes

- **Goal:** Which Method is fastest and what are eachother strenghts
- **Methods:** Lazy ray casting, PEXT, Plain Magic, and Fancy Magic.
- **Pieces:** Rook, bishop, and queen.
- **Command:** `dotnet run -c Release --project benchmarks/ChessArena.Benchmarks`
- **Correctness check:** [Record the latest `dotnet test` result.]
- **Table sizes:** PEXT — 107,648 entries / 861,184 bytes; Plain Magic — 294,912 entries / 2,359,296 bytes; Fancy Magic — 107,648 entries / 861,184 bytes.
- **Machine and benchmark settings:** [CPU, .NET version, BenchmarkDotNet job/toolchain.]

### Lookup timing results

| Piece              |        Lazy |        PEXT | Plain Magic | Fancy Magic |
| ------------------ | ----------: | ----------: | ----------: | ----------: |
| Rook               |        [ns] |        [ns] |        [ns] |        [ns] |
| Bishop             |        [ns] |        [ns] |        [ns] |        [ns] |
| Queen              |        [ns] |        [ns] |        [ns] |        [ns] |
| Method             |        Mean |       Error |      StdDev |   Allocated |
| ------------------ | ----------: | ----------: | ----------: | ----------: |
| Rook_Lazy          |   5.0832 ns |   0.4629 ns |   0.0254 ns |           - |
| Rook_Pext          |   1.1214 ns |   0.0687 ns |   0.0038 ns |           - |
| Rook_Magic         |   1.3595 ns |   0.0490 ns |   0.0027 ns |           - |
| Rook_FancyMagic    |   1.3293 ns |   0.0606 ns |   0.0033 ns |           - |
| Bishop_Lazy        |   4.5068 ns |   0.4027 ns |   0.0221 ns |           - |
| Bishop_Pext        |   0.9556 ns |   0.0258 ns |   0.0014 ns |           - |
| Bishop_Magic       |   1.2875 ns |   0.0065 ns |   0.0004 ns |           - |
| Bishop_FancyMagic  |   1.1869 ns |   0.0519 ns |   0.0028 ns |           - |
| Queen_Lazy         |   9.1846 ns |   0.2797 ns |   0.0153 ns |           - |
| Queen_Pext         |   1.6840 ns |   0.0155 ns |   0.0008 ns |           - |
| Queen_Magic        |   2.3145 ns |   0.0700 ns |   0.0038 ns |           - |
| Queen_FancyMagic   |   2.1965 ns |   0.2398 ns |   0.0131 ns |           - |

PEXT: 107,648 entries, 861,184 bytes
Plain magic: 294,912 entries, 2,359,296 bytes
Fancy magic: 107,648 entries, 861,184 bytes

### What I took away

- **Result:** Pext is constiently fastest as its essentailly Fancy magic implemented at hardware level.
- **Trade-off:** There aren't really any, Fancy Magic is faster and at the same has almost 3 times smaller table size.
- **Next:** [Finish and verify BMI2 fallback, pre-generate tables to reduce startup, or another next step.]

## Roadmap

- [x] Day 1: Runtime & solution architecture design
- [x] Day 2: 6-project `.NET 11` solution scaffolding, 2-byte bit-packed `Move` struct & exhaustive xUnit suite
- [x] Day 3: Hybrid flat `ulong[12]` bitboard + `byte[64]` mailbox `Board`, `Square` enum, FEN parser & xUnit tests (`21/21` passing)
- [x] Day 4: Slider attack tables (Lazy, PEXT, Plain Magic, Fancy Magic), exhaustive occupancy checks, and BenchmarkDotNet session scaffold
- [x] Attack tables (Knights/Kings/Pawns), Lazy Ray Casting & packed Hardware PEXT (33/33 passing)
- [x] Slider attack lookup implementations (Lazy, PEXT, Plain Magic, Fancy Magic) + exhaustive attack-table checks + BenchmarkDotNet comparisons
- [ ] Zero-allocation `MakeMove` / `UnmakeMove` + `perft` verification (Startpos Depth 5, Kiwipete Depth 4) & built-in Alpha-Beta engine
- [ ] `GameSession`, bounded `Channel<MatchJob>`, `MatchWorker`, SignalR `GameHub`
- [ ] Two-stage Docker UCI sandbox & PostgreSQL Elo leaderboard
- [ ] Responsive React + `react-chessboard` UI & concurrency/cache benchmarks (`BenchmarkDotNet` + Linux `perf`)
