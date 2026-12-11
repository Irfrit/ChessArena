# ChessArena

> Chess platform and UCI bot arena written from scratch in C# / .NET 11.

Inspired by [Optimizing Bishop, Rook, and Queen Move Generation in a Chess Engine — Aryan Naraghi (CppCon)](https://www.youtube.com/watch?v=i4XWhpoKPDs).

## What This Project Does

ChessArena lets humans and sandboxed UCI chess bots play timed games (Bullet, Blitz, Rapid, Classical) with separate Elo leaderboards per time control and live board updates over SignalR.

The chess engine (`ChessArena.Domain`) is built from scratch with zero third-party chess libraries: 64-bit bitboards, hardware `BMI2`/`PEXT` and compact Fancy Magic sliding attacks, zero-allocation move generation, incremental Zobrist hashing, FIDE end-of-game rules, and an Alpha-Beta/Quiescence/Transposition-Table search.

## Architecture

![ChessArena Runtime Architecture](docs/architecture.png)

### Solution Layout (6 Projects)

```mermaid
flowchart LR
    Api["ChessArena.Api"] --> Application["ChessArena.Application"]
    Api --> Infrastructure["ChessArena.Infrastructure"]
    Infrastructure --> Application
    Application --> Domain["ChessArena.Domain"]
    Tests["ChessArena.Tests"] --> Domain & Application & Infrastructure
    Benchmarks["ChessArena.Benchmarks"] --> Domain & Application
```

| Project | Role | Dependencies |
| --- | --- | --- |
| `ChessArena.Domain` | Bitboards, attack tables, move gen, `MakeMove`/`UnmakeMove`, `Perft`, Zobrist, FIDE rules, built-in engine, `IMoveProvider` | None (pure C#) |
| `ChessArena.Application` | `TimeControl`, `EloCalculator`, `GameSession`, `MoveProviderFactory`, bounded `MatchQueue`, LINQ `LeaderboardService` | `Domain` |
| `ChessArena.Infrastructure` | EF Core (`Entities`, `AppDbContext`, `MatchRepository`), `UciProtocol`, hardened Docker `UciDockerBotPlayer` | `Application` |
| `ChessArena.Api` | Minimal API REST endpoints, SignalR `GameHub`, background `MatchWorker`, `GlobalExceptionHandler`, Serilog | `Application`, `Infrastructure` |
| `ChessArena.Tests` | 82 xUnit tests (`Move`, `Board`, `Attacks`, `MoveGenerator`, `Perft`, `Zobrist`, `GameRules`, `Engine`, `Elo`, `GameSession`, `Application`, SQLite EF Core, `UciProtocol`) | `Domain`, `Application`, `Infrastructure` |
| `ChessArena.Benchmarks` | `BenchmarkDotNet` suite comparing Lazy, `PEXT`, Plain Magic, and Fancy Magic lookups | `Domain`, `Application` |

`ChessArena.Domain` has zero external dependencies on purpose: rules, move generation, and search compile and run all 82 tests in ~1 second without starting PostgreSQL, HTTP, or Docker.

## How Each Layer Works

### 1. Chess Engine (`ChessArena.Domain`)
- **2-byte `Move` (`readonly record struct Move(ushort Raw)`):** Packs `From` (6 bits), `To` (6 bits), and `Flags` (4 bits) into 16 bits instead of a 24+ byte heap `class`. 32 moves fit in one 64-byte L1 cache line with zero GC pressure.
- **Hybrid Bitboard + Mailbox `Board`:** 12 flat `ulong` piece bitboards (`(int)color * 6 + (int)type`), 3 precomputed occupancies (`White`, `Black`, `All`), and a `byte[64]` mailbox so `RemovePiece` and capture lookups run in `O(1)` instead of checking up to 12 bitboards. Coordinates use Little-Endian Rank-File (`A1 = 0 .. H8 = 63`).
- **Zero-Allocation Move Generation & `Perft`:** `GeneratePseudoLegalMoves` writes into a caller-owned `stackalloc Move[256]` (`Span<Move>`) using `BitOperations.TrailingZeroCount` (`tzcnt`) and `bb &= bb - 1`. `MakeMove` mutates the board in place, strips castling rights via a branchless 64-byte `CastlingMask`, saves only the 5 irreversibly overwritten fields in a stack `UndoState` struct, and filters self-check lazily. Verified to the exact node on **Startpos Depth 5 (`4,865,609`)** and **Kiwipete Depth 4 (`4,085,603`)**.
- **Incremental Zobrist Hashing & FIDE `GameRules`:** `PutPiece`, `RemovePiece`, and `MakeMove` update `Board.Hash` in `O(1)` via XOR (verified against from-scratch `ComputeHash` across all 97,862 Kiwipete Depth 3 nodes + transpositions). `GameRules.GetStatus` enforces FIDE priority order (checkmate/stalemate before 50-move, 3-fold repetition, and insufficient material).
- **Built-in Engine (`BuiltInEnginePlayer : IMoveProvider`):** Material + Piece-Square Tables (using `sq ^ 56` rank mirroring), Iterative Deepening, Negamax with Alpha-Beta pruning, MVV-LVA move ordering (`PickNextMove`), Quiescence search at `depth == 0` (fixes horizon blunders), and a 262,144-entry fixed-size Transposition Table.

### 2. Application Layer (`ChessArena.Application`)
- **Strategy + Factory + Dependency Inversion:** `GameSession` only talks to `IMoveProvider` — it never knows whether a player is `BuiltInEnginePlayer`, a Docker UCI bot, or a human. `MoveProviderFactory` creates the right provider and delegates Docker creation to `IUciBotFactory` (defined in `Application`, implemented in `Infrastructure`).
- **`GameSession` Clocks & Observer Events:** Measures elapsed thinking time with monotonic `Stopwatch.GetTimestamp()` (immune to NTP wall-clock jumps), enforces timeouts via a linked `CancellationTokenSource` (`CancelAfter`), validates every move against `GameRules.GenerateLegalMoves` (forfeiting buggy UCI bots immediately), and publishes `MovePlayed` / `GameEnded` C# `event`s so SignalR and tests can subscribe without coupling `Application` to ASP.NET Core.
- **Bounded `MatchQueue` (`Channel<MatchJob>`):** Decouples fast HTTP `POST /api/matches` requests from multi-minute chess games. `BoundedChannelFullMode.Wait` applies async backpressure so traffic spikes cannot grow memory without bound.
- **LINQ `LeaderboardService`:** Filters active players by `TimeControlCategory` (`Bullet`, `Blitz`, `Rapid`, `Classical`) and optional `botsOnly`, sorts by `Elo` then `Wins`, assigns ranks via indexed `Select`, and computes per-category aggregates (`GroupBy`, `Count`, `Average`, `Max`).

### 3. Infrastructure Layer (`ChessArena.Infrastructure`)
- **EF Core Persistence (`Entities`, `AppDbContext`, `MatchRepository`):** Maps `Players`, `PlayerRatings` (unique composite index on `(PlayerId, Category)`), `Matches`, and `Moves` (unique index on `(MatchId, Ply)`). Supports PostgreSQL (`Npgsql`) in production and local SQLite for zero-setup dev/tests.
- **Atomic Elo Updates & Crash Recovery:** `CompleteMatchAndUpdateEloAsync` runs inside an explicit SQL transaction, loading both rating rows sorted by `PlayerId` (`OrderBy(r => r.PlayerId)`) to prevent circular-wait deadlocks when concurrent matches finish simultaneously. `GetUnfinishedMatchesAsync` loads `Queued`/`InProgress` matches with their persisted moves for startup recovery.
- **UCI Protocol & Hardened Docker Sandbox (`UciProtocol`, `UciDockerBotPlayer`):** `ParseUci` matches UCI strings (`e1g1`, `e5d6`, `a7b8q`) against `GameRules.GenerateLegalMoves` so `MoveFlags` are recovered automatically and illegal UCI strings return `null`. `UciDockerBotPlayer` launches containers via `ProcessStartInfo.ArgumentList` (no shell injection) with `--network none`, `--memory=256m --memory-swap=256m`, `--cpus=1`, `--pids-limit=32`, `--read-only`, `--cap-drop=ALL`, `--security-opt=no-new-privileges`, and kills the container tree on `DisposeAsync()`.

### 4. API & Real-Time Layer (`ChessArena.Api`)
- **`MatchWorker` (`BackgroundService`):** Reads `MatchJob`s from `IMatchQueue`, caps concurrent games with `SemaphoreSlim(4, 4)`, opens a fresh DI scope (`IServiceScopeFactory`) per match for `AppDbContext`/`MatchRepository`, streams `MovePlayed`/`GameEnded` updates to SignalR groups, and disposes bot containers in `finally`.
- **`GameHub` (SignalR):** Groups WebSocket connections by `matchId` (`JoinMatch` / `LeaveMatch`).
- **`GlobalExceptionHandler` (`IExceptionHandler`) + Serilog:** Maps `ArgumentException` → `400`, `KeyNotFoundException` → `404`, and unexpected errors → `500` as RFC 7807 `ProblemDetails` JSON while logging structured errors via Serilog.

## .NET Features, Patterns & NuGet Packages

- **C# / .NET mechanisms:** `readonly record struct`, `Span<T>` / `stackalloc`, `CollectionsMarshal.AsSpan`, `Bmi2.X64` / `BitOperations` hardware intrinsics, `System.Threading.Channels`, `SemaphoreSlim`, `BackgroundService`, `IExceptionHandler`, `IAsyncDisposable`, `async`/`await` + linked `CancellationTokenSource`, primary constructors, pattern matching, LINQ, EF Core Fluent API.
- **Design patterns (beyond DI):** Strategy (`IMoveProvider`), Factory (`MoveProviderFactory` + `IUciBotFactory`), Observer (`GameSession.MovePlayed` / `GameEnded`), Repository (`MatchRepository`).
- **NuGet packages:**
  - `Npgsql.EntityFrameworkCore.PostgreSQL` — PostgreSQL EF Core provider
  - `Microsoft.EntityFrameworkCore.Sqlite` — local dev DB and fast in-memory EF Core integration tests
  - `Serilog.AspNetCore` — structured request and error logging
  - `BenchmarkDotNet` — statistically rigorous microbenchmarks with `[MemoryDiagnoser]`
  - `xunit` — automated unit, `Perft`, Zobrist, EF Core, and UCI tests

## Benchmarks — Sliding-Piece Attack Lookups

Measured with **.NET 11**, **BenchmarkDotNet 0.15.8** (`Job.ShortRun`, `InProcessEmitToolchain`, `[MemoryDiagnoser]`, **`0 B` allocated** across all methods).

The two machines below run different CPUs and OSes (Linux vs. Windows 11), so **raw nanoseconds are not compared across machines** — each table compares **lookup methods within the same machine** to isolate hardware `PEXT` vs. microcoded `PEXT`.

### Machine A — Hardware `BMI2`/`PEXT` (AMD Ryzen 7 5700X, Zen 3, Linux)

| Piece  |     Lazy |         PEXT | Plain Magic | Fancy Magic | `PEXT` vs. Fancy Magic |
| ------ | -------: | -----------: | ----------: | ----------: | --- |
| Rook   | 5.189 ns | **1.003 ns** |    1.375 ns |    1.354 ns | **1.35× faster** |
| Bishop | 4.621 ns | **1.017 ns** |    1.284 ns |    1.238 ns | **1.22× faster** |
| Queen  | 9.661 ns | **1.509 ns** |    2.351 ns |    2.216 ns | **1.47× faster** |

### Machine B — Microcoded `BMI2`/`PEXT` (AMD Ryzen 5 3600, Zen 2, Windows 11, 5-run median)

| Piece  |      Lazy |      PEXT | Plain Magic |  Fancy Magic | `PEXT` vs. Fancy Magic |
| ------ | --------: | --------: | ----------: | -----------: | --- |
| Rook   |  7.135 ns | 15.444 ns |    1.817 ns | **1.832 ns** | **8.4× slower** (2.2× slower than Lazy) |
| Bishop |  6.712 ns | 12.038 ns |    1.784 ns | **1.670 ns** | **7.2× slower** (1.8× slower than Lazy) |
| Queen  | 13.742 ns | 25.190 ns |    3.095 ns | **3.000 ns** | **8.4× slower** (1.8× slower than Lazy) |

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
  - On **Zen 2** (microcode `BMI2`), `Bmi2.X64.IsSupported` still returns `true`, yet `PEXT` is **7.2–8.4× slower** than Fancy Magic on the exact same CPU (`15.444 ns` vs `1.832 ns` rook; `25.190 ns` vs `3.000 ns` queen) — and even **1.8–2.2× slower** than naive Lazy ray casting.
- **Fancy Magic beats Plain Magic on both speed and memory:** uses **2.74× less RAM** (`841 KiB` vs `2.25 MiB`) so hot slices stay in L2 (512 KiB) instead of spilling to L3.
- **Dispatch lesson:** Checking `Bmi2.X64.IsSupported` alone is not enough — production engines either ship separate `bmi2`/`avx2` builds (Stockfish) or run a startup CPUID/micro-benchmark check to fall back to Fancy Magic on Zen 1–2.

## Running Locally

```bash
# Build all 6 projects
dotnet build

# Run all 82 unit, Perft, Zobrist, GameRules, Engine, Application, EF Core, and UCI tests (~1 s)
dotnet test -c Release

# Start the API (uses local SQLite chessarena.db by default; set ConnectionStrings__Postgres for PostgreSQL)
dotnet run --project src/ChessArena.Api

# Run the sliding-attack BenchmarkDotNet suite
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks
```

### API Endpoints
- `GET /health` — health check
- `POST /api/players` — create a player/bot with default `1200` Elo across all 4 time controls
- `GET /api/players` — list players and bots
- `POST /api/matches` — queue a new match (`202 Accepted`, processed asynchronously by `MatchWorker`)
- `GET /api/matches/{id}` — match state, outcome, and UCI move list
- `GET /api/leaderboard/{category}` — top players (`?top=10&botsOnly=true`)
- `WS /hubs/game` — SignalR hub (`JoinMatch(matchId)`, `LeaveMatch(matchId)`)

## Roadmap

- [x] **Architecture & Solution Setup:** Runtime diagram, 6-project `.NET 11` Clean Architecture solution
- [x] **Chess Engine (`ChessArena.Domain`):** 2-byte `Move`, hybrid bitboard+mailbox `Board` + FEN, Lazy/`PEXT`/Plain/Fancy Magic attacks, zero-alloc `MoveGenerator`, `MakeMove`/`UnmakeMove`, `Perft` (Startpos D5 & Kiwipete D4), incremental Zobrist, FIDE `GameRules`, `Evaluator`, `IMoveProvider`, `BuiltInEnginePlayer`
- [x] **Application Layer (`ChessArena.Application`):** `TimeControl`, `EloCalculator`, `GameSession` (monotonic clocks + Observer events), `MoveProviderFactory`, bounded `MatchQueue`, LINQ `LeaderboardService`
- [x] **Infrastructure Layer (`ChessArena.Infrastructure`):** EF Core PostgreSQL/SQLite (`Entities`, `AppDbContext`, `MatchRepository` atomic Elo transactions + crash recovery), `UciProtocol`, hardened Docker `UciDockerBotPlayer` + `DockerUciBotFactory`
- [x] **API & Real-Time Layer (`ChessArena.Api`):** Minimal API REST endpoints, SignalR `GameHub`, `MatchWorker` (`BackgroundService` + `SemaphoreSlim`), `GlobalExceptionHandler`, Serilog (`82/82` passing)
- [ ] **Frontend:** **Svelte 5 + `chessground`** live board & leaderboard UI
- [ ] **Final Benchmarks:** Naive vs. Bitboard move gen, `lock` vs. `Channel`, and Linux `perf stat` cache analysis
