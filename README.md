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
- **Planned Sliding-Piece Attack Benchmarks (Lazy vs. Plain Magic vs. Fancy Magic vs. `PEXT`):**
  Will implement and benchmark four slider attack generators head-to-head in `ChessArena.Benchmarks` (`BenchmarkDotNet` + Linux `perf stat`): lazy ray casting (~20 ns baseline), plain 1-to-1 Magic Bitboards, **Fancy Magic Bitboards** exploiting constructive collisions to shrink the packed attack table by 30–50% for better L2 cache fit, and x86 BMI2 hardware `PEXT` (`Bmi2.X64.ParallelBitExtract`).
- **\ Attacks.cs & SliderAttacks.cs**
  - precomputed non-sliding attack tables (Knight[64], King[64], Pawn[128]), preventing edge masks to wrap around
  - Hardware **PEXT** (Bmi.X64.ParallelBitExtract) packed into a single flat 107,648 entry ulong[] (~861 KB vs 2 MB for fixed 64 * 4096) using per-square offset and Carry-Rippler subset enumeration - verified against Lazy Ray Casting across 10,000 random occupancies

## Roadmap

- [x] Day 1: Runtime & solution architecture design
- [x] Day 2: 6-project `.NET 11` solution scaffolding, 2-byte bit-packed `Move` struct & exhaustive xUnit suite
- [x] Day 3: Hybrid flat `ulong[12]` bitboard + `byte[64]` mailbox `Board`, `Square` enum, FEN parser & xUnit tests (`21/21` passing)
- [x] Attack tables (Knights/Kings/Pawns), Lazy Ray Casting & packed Hardware PEXT (33/33 passing)
- [ ] Fancy Magic(constructive collisions) + Simple Magic + BenchmarkDotNet
- [ ] Zero-allocation `MakeMove` / `UnmakeMove` + `perft` verification (Startpos Depth 5, Kiwipete Depth 4) & built-in Alpha-Beta engine
- [ ] `GameSession`, bounded `Channel<MatchJob>`, `MatchWorker`, SignalR `GameHub`
- [ ] Two-stage Docker UCI sandbox & PostgreSQL Elo leaderboard
- [ ] Responsive React + `react-chessboard` UI & concurrency/cache benchmarks (`BenchmarkDotNet` + Linux `perf`)
