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

## Roadmap

- [x] Day 1: Runtime & solution architecture design
- [x] Day 2: 6-project `.NET 11` solution scaffolding, 2-byte bit-packed `Move` struct & exhaustive xUnit suite
- [ ] Zero-allocation Bitboard `Board` + move generator (`perft` verified) & built-in Alpha-Beta engine
- [ ] `GameSession`, bounded `Channel<MatchJob>`, `MatchWorker`, SignalR `GameHub`
- [ ] Two-stage Docker UCI sandbox & PostgreSQL Elo leaderboard
- [ ] Responsive React + `react-chessboard` UI & benchmarks (`BenchmarkDotNet` + Linux `perf`)
