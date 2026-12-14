# ChessArena

> Full-stack chess platform and sandboxed UCI bot arena written from scratch in C# / .NET 11 and Svelte 5.

Inspired by [Optimizing Bishop, Rook, and Queen Move Generation in a Chess Engine (Aryan Naraghi, CppCon)](https://www.youtube.com/watch?v=i4XWhpoKPDs).

## What this project does

ChessArena lets humans, guests, a built-in engine, and user-submitted Dockerised UCI bots play timed games (Bullet, Blitz, Rapid, Classical) with live SignalR boards, in-game controls (ready handshake, resign, draw offers, takebacks, promotion picker, SAN move history), shareable invite links, Elo-window matchmaking, and per-category leaderboards.

The chess engine (`ChessArena.Domain`) is built from scratch with zero third-party chess libraries: 64-bit bitboards, precomputed hardware `BMI2`/`PEXT` and compact Fancy Magic sliding attacks, zero-allocation move generation, incremental Zobrist hashing, SAN notation, FIDE end-of-game rules, and an Alpha-Beta/Quiescence/Transposition-Table search.

## Architecture

![ChessArena Runtime Architecture](docs/architecture.png)

### Solution layout (6 .NET projects + Svelte 5 frontend)

```mermaid
flowchart LR
    Frontend["frontend (Svelte 5 + chessground)"] --> Api["ChessArena.Api"]
    Api --> Application["ChessArena.Application"]
    Api --> Infrastructure["ChessArena.Infrastructure"]
    Infrastructure --> Application
    Application --> Domain["ChessArena.Domain"]
    Tests["ChessArena.Tests"] --> Domain & Application & Infrastructure & Api
    Benchmarks["ChessArena.Benchmarks"] --> Domain & Application
```

| Project | Role | Dependencies |
| --- | --- | --- |
| `ChessArena.Domain` | Bitboards, precomputed attack tables, move gen, `MakeMove`/`UnmakeMove`, `Perft`, Zobrist, SAN notation, FIDE rules, built-in engine, `IMoveProvider` | None (pure C#) |
| `ChessArena.Application` | `TimeControl`, `EloCalculator`, `GameSession` (clocks, `BoardLock`, live actions), `HumanMoveProvider`, `MoveProviderFactory`, bounded `MatchQueue`, `MatchmakingService`, LINQ `LeaderboardService` | `Domain` |
| `ChessArena.Infrastructure` | EF Core (`Entities`, `AppDbContext`, `MatchRepository`), `UciProtocol`, hardened Docker `UciDockerBotPlayer`, `PastedBotBuilder` | `Application` |
| `ChessArena.Api` | Minimal API REST endpoints, `AuthService` (PBKDF2 + HMAC-SHA256), SignalR `GameHub`, `ActiveMatchRegistry`, `MatchWorker`, `InviteExpiryWorker`, `GlobalExceptionHandler`, Serilog | `Application`, `Infrastructure` |
| `ChessArena.Tests` | 169 xUnit tests (Domain engine/`Perft`/Zobrist/SAN, `HumanMoveProvider`, `MatchmakingService`, `PastedBotBuilder`, SQLite EF Core, SignalR `GameHub` behaviour, full `WebApplicationFactory` HTTP API specs) | `Domain`, `Application`, `Infrastructure`, `Api` |
| `ChessArena.Benchmarks` | `BenchmarkDotNet` and multi-threaded load harness (Lazy/`PEXT`/Magic/Fancy Magic, Naive vs. Bitboard MoveGen, `lock+Queue` vs. `Channel`) | `Domain`, `Application` |
| `frontend/` | Svelte 5, TypeScript, `chessground`, and `@microsoft/signalr` client (16 Vitest tests) | REST + SignalR |

`ChessArena.Domain` has zero external dependencies by design, so rules, move generation, SAN, and search compile and run without starting PostgreSQL, HTTP, or Docker.

## Course rubric and engineering evidence

| Requirement | Implementation in ChessArena |
| --- | --- |
| >= 3 projects / Clean Architecture | 6 `.NET 11` projects (`Domain`, `Application`, `Infrastructure`, `Api`, `Tests`, `Benchmarks`) plus `frontend/` |
| Modern C# / .NET 11 | `readonly record struct`, `Span<T>` / `ReadOnlySpan<T>` / `stackalloc`, `Bmi2.X64` / `BitOperations` intrinsics, primary constructors, pattern matching, `IAsyncDisposable`, `ExecuteUpdateAsync` |
| Dependency injection | Constructor DI across `Program.cs`, `MatchWorker`, `GameHub`, `AuthService`, `MoveProviderFactory`, and `IUciBotFactory` (Dependency Inversion) |
| Design patterns (beyond DI) | Strategy (`IMoveProvider`), Factory (`MoveProviderFactory` + `IUciBotFactory`), Observer (`GameSession` events), Repository (`MatchRepository`), Producer-Consumer (`MatchQueue` + `MatchWorker`) |
| LINQ | `LeaderboardService` (`Where`, `OrderByDescending`, `ThenByDescending`, `Take`, indexed `Select`, `GroupBy`, `Average`, `Max`) and EF Core projections in `MatchRepository` and `Program.cs` |
| Async/await and concurrency | `GameSession` linked `CancellationTokenSource`, `TaskCompletionSource` mailboxes (`HumanMoveProvider`, `WaitForTurnAsync`), `Channel<MatchJob>`, `SemaphoreSlim(4,4)`, `BackgroundService`, `BoardLock`, and lock-free cached snapshots |
| EF Core persistence | `AppDbContext` Fluent API (composite unique indexes, explicit FKs), PostgreSQL (`Npgsql`) and SQLite, atomic Elo transactions (`OrderBy(r => r.PlayerId)` deadlock avoidance), atomic `ExecuteUpdateAsync` invite join |
| Error handling and validation | `GlobalExceptionHandler` (`IExceptionHandler`) mapping domain, auth, and not-found errors to RFC 7807 `ProblemDetails` JSON, `409 Conflict` duplicate checks, and `401`/`403` auth and ticket-ownership checks |
| Logging | `Serilog.AspNetCore` structured application and exception logging, with ASP.NET request logging raised to `Warning` |
| Automated behaviour tests | 169/169 xUnit tests (`Perft`, Zobrist, SAN, EF Core, SignalR Hub, HTTP API) and 16/16 Vitest frontend tests |
| Benchmarks | `BenchmarkDotNet` (`[MemoryDiagnoser]`, `0 B` allocated) and a multi-threaded contention harness |

### External NuGet packages

| Package | Project | Why it is used |
| --- | --- | --- |
| `Serilog.AspNetCore` | `ChessArena.Api` | Structured console/request/exception logging integrated with `ILogger` and `GlobalExceptionHandler` |
| `Microsoft.EntityFrameworkCore.Sqlite` | `ChessArena.Infrastructure` | Zero-setup local SQLite persistence and fast isolated database tests |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | `ChessArena.Infrastructure` | Production PostgreSQL provider for EF Core when `ConnectionStrings__Postgres` is configured |
| `BenchmarkDotNet` | `ChessArena.Benchmarks` | Statistically rigorous microbenchmarking with confidence intervals and `[MemoryDiagnoser]` allocation checks |
| `xunit` / `xunit.runner.visualstudio` | `ChessArena.Tests` | Automated unit and behaviour test runner |
| `Microsoft.AspNetCore.Mvc.Testing` | `ChessArena.Tests` | In-memory `WebApplicationFactory` integration tests for HTTP Minimal API endpoints |
| `Microsoft.AspNetCore.SignalR.Client` | `ChessArena.Tests` | End-to-end real-time SignalR `GameHub` behaviour tests |

## How each layer works

### 1. Chess engine (`ChessArena.Domain`)
- `Move` is a 2-byte `readonly record struct Move(ushort Raw)` that packs `From` (6 bits), `To` (6 bits), and `Flags` (4 bits) into 16 bits instead of a heap `class`. Thirty-two moves fit in one 64-byte L1 cache line with zero GC pressure.
- `Board` uses a hybrid bitboard and mailbox layout: 12 flat `ulong` piece bitboards (`(int)color * 6 + (int)type`), 3 precomputed occupancies (`White`, `Black`, `All`), and a `byte[64]` mailbox for `O(1)` capture and piece-type lookups. Coordinates use Little-Endian Rank-File (`A1 = 0 .. H8 = 63`).
- `GeneratedSliderAttackTables.cs` bakes precomputed magic/PEXT tables into source for instant startup. `GeneratePseudoLegalMoves` writes into a caller-owned `stackalloc Move[256]` (`Span<Move>`) using `BitOperations.TrailingZeroCount` (`tzcnt`) and `bb &= bb - 1`. Perft is verified to the exact node on Startpos Depth 5 (`4,865,609`) and Kiwipete Depth 4 (`4,085,603`).
- `PutPiece`, `RemovePiece`, and `MakeMove` update `Board.Hash` in `O(1)` via XOR. `SanNotation` formats full disambiguated algebraic notation (`Raxd1+`, `e8=Q#`), and `GameRules.GetStatus` checks FIDE end conditions in priority order (checkmate and stalemate before 50-move, 3-fold repetition, and insufficient material).
- `BuiltInEnginePlayer` implements `IMoveProvider` with material and Piece-Square Tables (`sq ^ 56` rank mirroring), Iterative Deepening, Negamax with Alpha-Beta pruning, MVV-LVA move ordering, Quiescence search at `depth == 0`, and a 262,144-entry Transposition Table packed into 16-byte entries. The search keeps a running white-positive score: it is seeded once from `Evaluator.WhiteScore`, updated per make/unmake by `Evaluator.MoveDelta`, and read directly at leaves, so evaluation is O(1) instead of walking every piece.

### 2. Application layer (`ChessArena.Application`)
- `HumanMoveProvider` bridges SignalR `SubmitMove` calls into `GameSession` using an idempotent `TaskCompletionSource<Move>` mailbox and a `WaitReadyAsync` handshake gate so clocks stay paused until both humans are connected.
- `GameSession` tracks elapsed time with monotonic `Stopwatch.GetTimestamp()` and enforces timeouts with a linked `CancellationTokenSource`. All live `Board` mutations (legality checks, SAN formatting, `MakeMove`/`UnmakeMove`, end-of-game rules, UCI parsing, snapshot rebuilds) run under `BoardLock`. Each turn generates legal moves twice at most — once for validation and SAN disambiguation, once for the opponent's reply and FIDE status — and a flat history buffer feeds providers without a per-turn `ToArray()` copy. Resign, draw offers, and takebacks are synchronized under `_actionGate`, interrupting pending waits through `_interruptCts` and waking `SubmitMove` waiters via `PulseTurnWaiters()`.
- `MatchmakingService` pairs players on the same time control using a widening Elo window (`100 + waitedSeconds * 5`) and tracks per-ticket ownership.
- `MatchQueue` wraps a bounded `Channel<MatchJob>` (`BoundedChannelFullMode.Wait`) to decouple HTTP requests from multi-minute games with async backpressure.
- `LeaderboardService` ranks active players per `TimeControlCategory` (`Bullet`, `Blitz`, `Rapid`, `Classical`) with optional `botsOnly` filtering and per-category LINQ aggregates.

### 3. Infrastructure layer (`ChessArena.Infrastructure`)
- `Entities`, `AppDbContext`, and `MatchRepository` map `Players`, `PlayerRatings` (unique `(PlayerId, Category)`), `Matches`, and `Moves` (unique `(MatchId, Ply)`). The app uses PostgreSQL (`Npgsql`) when configured and SQLite locally for zero-setup dev and tests.
- `CompleteMatchAndUpdateEloAsync` checks for prior completion inside an explicit SQL transaction and loads rating rows ordered by `PlayerId` (`OrderBy(r => r.PlayerId)`) to avoid circular-wait deadlocks. Guests, friendly invites, and human-vs-bot matches are unrated; human-vs-human and bot-vs-bot matches update Elo.
- `UciDockerBotPlayer` starts bot containers through `ProcessStartInfo.ArgumentList` (avoiding shell injection) with `--network none`, `--memory=256m --memory-swap=256m`, `--cpus=1`, `--pids-limit=32`, `--read-only`, `--cap-drop=ALL`, and `--security-opt=no-new-privileges`, cleaning up in `DisposeAsync()`. `PastedBotBuilder` packages user-pasted Python, C++, C#, JavaScript, or Go bot code into a local Docker UCI image.

### 4. API and real-time layer (`ChessArena.Api`)
- The host uses `WebApplication.CreateSlimBuilder`, source-generated `System.Text.Json` metadata for HTTP and SignalR payloads, `MapStaticAssets` (build-time manifest, precompressed variants, ETags), and a `Microsoft.AspNetCore: Warning` Serilog override so requests are not logged twice.
- `AuthService` hashes passwords with PBKDF2 (`PasswordHasher<PlayerEntity>`) and signs stateless HMAC-SHA256 bearer tokens verified with `CryptographicOperations.FixedTimeEquals`.
- `MatchWorker` caps concurrent games with `SemaphoreSlim(4, 4)`, opens a fresh DI scope per match, and rebuilds an immutable `MatchSnapshot` under `BoardLock` whenever the board changes (`Started`, `MovePlayed`, `TakenBack`). `GameHub` and `GET /api/matches/live` serve that cached snapshot from `ActiveMatchRegistry`, so spectators never touch the live board or stall the game loop.
- `InviteExpiryWorker` aborts unclaimed invites after 10 minutes, and `POST /api/matches/{id}/join` uses a single conditional `ExecuteUpdateAsync(... WHERE State = WaitingForOpponent)` so concurrent joins cannot enqueue duplicate jobs.
- `GlobalExceptionHandler` (`IExceptionHandler`) maps `ArgumentException` to 400, `UnauthorizedAccessException` to 401, `KeyNotFoundException` to 404, and unexpected errors to 500 as RFC 7807 `ProblemDetails` JSON, logged through Serilog.

## Benchmarks

Measured with .NET 11 and BenchmarkDotNet 0.15.8 (`Job.ShortRun`, `InProcessEmitToolchain`, 5 warmup + 15 measurement iterations, `[MemoryDiagnoser]`, `0 B` allocated across all engine and move-generation hot paths; full reproducible harness and raw BenchmarkDotNet reports in [`benchmarks/ChessArena.Benchmarks/`](benchmarks/ChessArena.Benchmarks/README.md)). Slider benchmarks use `OperationsPerInvoke = 1024` over deterministic `Random(42)` occupancy masks.

### 1. Sliding-piece attack lookups: hardware `PEXT` vs. microcoded `PEXT`

The two machines below run different CPUs and OSes (Linux vs. Windows 11), so raw nanoseconds are not compared across machines. Each table compares lookup methods within the same CPU to isolate hardware `BMI2`/`PEXT` from microcoded `PEXT`.

#### Machine A: hardware `BMI2`/`PEXT` (AMD Ryzen 7 5700X, Zen 3, Linux, 15 iterations)

| Piece  |     Lazy |         PEXT | Plain Magic | Fancy Magic | `PEXT` vs. Fancy Magic |
| ------ | -------: | -----------: | ----------: | ----------: | --- |
| Rook   | 5.225 ns | **1.120 ns** |    1.359 ns |    1.349 ns | **1.20x faster** |
| Bishop | 4.734 ns | **0.958 ns** |    1.327 ns |    1.167 ns | **1.22x faster** |
| Queen  | 9.446 ns | **1.676 ns** |    2.339 ns |    2.199 ns | **1.31x faster** |

#### Machine B: microcoded `BMI2`/`PEXT` (AMD Ryzen 5 3600, Zen 2, Windows 11, 5-run median)

| Piece  |      Lazy |      PEXT | Plain Magic |  Fancy Magic | `PEXT` vs. Fancy Magic |
| ------ | --------: | --------: | ----------: | -----------: | --- |
| Rook   |  7.135 ns | 15.444 ns |    1.817 ns | **1.832 ns** | **8.4x slower** (2.2x slower than Lazy) |
| Bishop |  6.712 ns | 12.038 ns |    1.784 ns | **1.670 ns** | **7.2x slower** (1.8x slower than Lazy) |
| Queen  | 13.742 ns | 25.190 ns |    3.095 ns | **3.000 ns** | **8.4x slower** (1.8x slower than Lazy) |

<details>
<summary>Full BenchmarkDotNet output and table memory footprint</summary>

#### Table memory footprint

| Implementation | `ulong` Entries |     Bytes | Size      |
| -------------- | --------------: | --------: | --------- |
| PEXT           |         107,648 |   861,184 | ~841 KiB  |
| Plain Magic    |         294,912 | 2,359,296 | ~2.25 MiB |
| Fancy Magic    |         107,648 |   861,184 | ~841 KiB  |

#### AMD Ryzen 7 5700X (Zen 3, 5 warmups + 15 iterations)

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

### 2. Move generation: Naive `[8,8]` array vs. bitboards (Kiwipete, Zen 3, 15 iterations)

`[GlobalSetup]` verifies both implementations agree on Kiwipete (48 legal moves, `Perft(3) = 97,862`). Measured with 5 warmup iterations and 15 actual iterations (99.9% CI error under 0.35% of mean).

| Workload | Naive `[8,8]` | Bitboard (Before Tuning) | Bitboard (Tuned) | vs. Naive | Tuning Gain | Allocated |
| --- | ---: | ---: | ---: | --- | --- | ---: |
| Legal move generation (1 position) | 2,580.3 ns +/- 8.9 ns | 1,374.0 ns | **976.2 ns +/- 3.1 ns** | **2.64x faster** | **-29.0% (1.41x)** | 0 B |
| `Perft(3)` (97,862 nodes) | 5.989 ms +/- 0.015 ms | 3.248 ms | **2.208 ms +/- 0.006 ms** | **2.71x faster** | **-32.0% (1.47x)** | 0 B |

Tuned with [BlazingFastDotnet](https://github.com/EgorBo/BlazingFastDotnet) and Gemini 4 Neon (Pass 1 — 100% safe C#, zero `unsafe`, verified step-by-step against BenchmarkDotNet):
- Replaced `RemovePiece` and `PutPiece` in `Board.MakeMove` and `UnmakeMove` with a 3-XOR `fromTo` fast path, cached array references and `Hash` in locals, skipped dead Zobrist lookups in `UnmakeMove`, skipped unchanged castling Zobrist loads, and replaced `/ 6`, `% 6`, and `% 8` with compare/mask operations.
- Cached `ref int count` in a local register and split quiet and capture bitboards in `MoveGenerator.AddMoves`; replaced signed `sq / 8` with `sq >> 3` and sliced `board.Bitboards.AsSpan(offset, 6)` in `IsSquareAttacked`.
- Tested and reverted full White/Black SWAR pawn unrolling after `Perft(3)` slowed down by 10% (from 2.33 ms to 2.57 ms) because the larger method exceeded RyuJIT's inlining budget and increased L1i cache pressure.

### 3. Engine search: incremental evaluation & capture-only quiescence (Zen 3, 15 iterations)

[`EngineBenchmarks`](benchmarks/ChessArena.Benchmarks/EngineBenchmarks.cs) measures the leaf evaluator and fixed-depth searches. Each search clears the transposition table first, so a warm table cannot mask evaluation cost.

| Workload | Baseline | Pass 2 (DeepSeek V4.1 Flash) | Pass 3 (Gemini 4 Neon) | Total Gain | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: |
| `Evaluate` — Kiwipete | 22.45 ns | 19.41 ns (-13.5%) | **18.96 ns** | **-15.5% (1.18x)** | 0 B |
| `Evaluate` — dense middlegame | 22.18 ns | 19.45 ns (-12.3%) | **18.72 ns** | **-15.6% (1.18x)** | 0 B |
| Search depth 4 — Kiwipete | 6.499 ms | 5.414 ms (-16.7%) | **3.560 ms** | **-45.2% (1.83x)** | 0 B |
| Search depth 5 — Startpos | 1.373 ms | 1.129 ms (-17.8%) | **0.887 ms** | **-35.4% (1.55x)** | 0 B |

Tuned with [BlazingFastDotnet](https://github.com/EgorBo/BlazingFastDotnet) across two follow-up passes (100% safe C#, zero `unsafe`, verified against BenchmarkDotNet):
- **Pass 2 (DeepSeek V4.1 Flash):**
  - *Engine:* flattened jagged `int[][]` PSTs into precombined `material + PST` tables, moved evaluation into the search (`Evaluator.WhiteScore` + incremental `Evaluator.MoveDelta` per make/unmake so leaves read O(1) while `Perft(3)` stays ~2.21 ms), repacked `TtEntry` from 24 to 16 bytes (4 MiB instead of 6 MiB), and replaced `% 6` with compare/subtract in `ScoreMove`.
  - *API & game loop:* switched to `WebApplication.CreateSlimBuilder`, added source-generated JSON (`AppJsonContext`) and typed wire payloads for HTTP + SignalR, enabled `MapStaticAssets`, raised default `Microsoft.AspNetCore` logging to `Warning`, merged `GameSession` legal-move generation + `BoardLock`-protected end-of-game status, replaced per-turn history `ToArray()` with a flat buffer, and cached 64 UCI square strings.
- **Pass 3 (Gemini 4 Neon — review + hot-path pass):**
  - *Engine:* added a dedicated capture/promotion-only generator (`MoveGenerator.GeneratePseudoLegalCaptures`) with fixed-size `stackalloc` buffers for `Quiesce`—eliminating quiet move generation, compaction, and castling `IsSquareAttacked` checks in leaf nodes (another -34.2% on Kiwipete D4 and -21.4% on Startpos D5)—and collapsed `WhiteValues`/`BlackValues` into a single `int[12 * 64]` `SignedValues` table for branchless `SignedValue`.
  - *Review fixes:* renamed the suffixless SAN helper to `SanNotation.FormatWithoutSuffix`, ordered Serilog's `Microsoft.AspNetCore` override before `ReadFrom.Configuration`, and added Black-to-move `MoveDelta` and capture-generator parity tests.

### 4. Queue concurrency: `lock + Queue<T>` vs. `Channel<T>` (Zen 3)

| Benchmark | `lock + Queue<T>` | `Channel<T>` | Takeaway |
| --- | --- | --- | --- |
| Single-threaded BDN (`QueueBenchmarks`) | **9.2 ns** | 28.8 ns | Uncontended thin-lock beats channel bookkeeping |
| Multi-threaded load (`LoadBenchmarks`) | Drops from 43.9 to ~11 Mops/s | Holds ~34 Mops/s (async) | Coarse `Monitor` degrades under contention while `Channel<T>` scales with async backpressure |

### Performance takeaways
- On Zen 2, `Bmi2.X64.IsSupported` returns `true` even though `PEXT` is microcoded (7.2x to 8.4x slower than Fancy Magic). Fancy Magic uses 2.74x less RAM than Plain Magic (`841 KiB` vs. `2.25 MiB`) and stays fast across every x86-64 CPU.
- Combining bitboards (`tzcnt` + O(1) magic lookups) with safe .NET 11 JIT tuning brings `Perft(3)` on Kiwipete to 2.208 ms (~44.3M nodes/sec, 2.71x faster than the `[8,8]` array board) with `0 B` heap allocations.
- Incremental evaluation and capture-only quiescence move generation move leaf cost off the search path: depth-4 Kiwipete drops from 6.499 ms to 3.560 ms (-45.2%, 1.83x faster) and depth-5 Startpos drops from 1.373 ms to 0.887 ms (-35.4%, 1.55x faster) while `Perft(3)` stays at ~2.21 ms.
- Single-threaded microbenchmarks can mislead on concurrency primitives: `lock + Queue<T>` is 3x faster at 1 thread (9.2 ns vs. 28.8 ns) but loses nearly 4x throughput under multi-thread contention, which is why `MatchQueue` uses `System.Threading.Channels`.

## Running locally

### Quick deploy (single port: API + built frontend)

```bash
# Builds Svelte frontend into wwwroot and publishes API to publish/chessarena-portable/
./publish-portable.sh
cd publish/chessarena-portable
ASPNETCORE_URLS=http://0.0.0.0:5125 ./ChessArena.Api
```

Open `http://localhost:5125` in your browser. Pass `--self-contained` to bundle the .NET runtime into the output folder.

### Development mode (hot reload)

```bash
# Terminal 1: API (use --no-launch-profile so ASPNETCORE_URLS is respected)
ASPNETCORE_URLS=http://0.0.0.0:5125 dotnet run --no-launch-profile --project src/ChessArena.Api

# Terminal 2: Svelte 5 dev server
VITE_API_URL=http://localhost:5125 npm --prefix frontend run dev -- --host 0.0.0.0 --port 5173
```

### Tests and benchmarks

```bash
# Full .NET test suite (169 tests, ~2 s)
dotnet test -c Release

# Frontend typecheck and Vitest suite (16 tests)
npm --prefix frontend run check && npm --prefix frontend test

# BenchmarkDotNet suites (5 warmup + 15 measurement iterations, InProcessEmitToolchain)
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks            # SliderBenchmarks (default)
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks -- movegen # MoveGenBenchmarks (Kiwipete)
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks -- engine  # EngineBenchmarks (eval + cold-TT search)
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks -- queue   # QueueBenchmarks (single-thread)
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks -- load    # LoadBenchmarks (multi-thread)
```

Uses local SQLite (`chessarena.db`) by default; set `ConnectionStrings__Postgres` for PostgreSQL, `Auth__Secret` for public deployments, and `DOCKER_HOST` if using rootless Docker for UCI bots.

## API and SignalR reference

| Endpoint | Purpose |
| --- | --- |
| `GET /health` | Health check |
| `POST /api/auth/register` / `login` / `guest` | Account registration (PBKDF2, 409 on duplicate), login, or guest token |
| `POST /api/bots` | Register a Docker image or pasted-code UCI bot (Bearer auth, 409 on duplicate) |
| `GET /api/players` / `POST /api/players` | List or create players and bots |
| `POST /api/matches` | Queue a match (Bearer auth, validates distinct existing players, `202 Accepted`) |
| `POST /api/matches/invite` / `POST /api/matches/{id}/join` | Create or atomically join a friendly invite link |
| `GET /api/matches/live` / `GET /api/matches/{id}` | Live cached snapshots / finished match summary with replayed `MovesSan` and `Fen` |
| `POST /api/matchmaking` / `GET .../{queueId}` / `POST .../{queueId}/cancel` | Ranked Elo-window matchmaking (Bearer auth and ticket ownership) |
| `GET /api/leaderboard/{category}` | Top players (`?top=15&botsOnly=true`) |
| `WS /hubs/game` | SignalR hub: `JoinMatch`, `LeaveMatch`, `SubmitMove`, `Resign`, `OfferDraw`/`AcceptDraw`/`DeclineDraw`, `OfferTakeback`/`AcceptTakeback`/`DeclineTakeback` |

## Roadmap

- [x] Architecture and solution setup: runtime diagram, 6-project `.NET 11` Clean Architecture solution
- [x] Chess engine (`ChessArena.Domain`): 2-byte `Move`, hybrid bitboard+mailbox `Board` and FEN, precomputed Lazy/`PEXT`/Plain/Fancy Magic attacks, zero-alloc `MoveGenerator`, `MakeMove`/`UnmakeMove`, `Perft` (Startpos D5 and Kiwipete D4), incremental Zobrist, SAN notation, FIDE `GameRules`, `Evaluator`, `IMoveProvider`, `BuiltInEnginePlayer`
- [x] Application layer (`ChessArena.Application`): `TimeControl`, `EloCalculator`, `GameSession` (monotonic clocks, `BoardLock`, live controls, Observer events), `HumanMoveProvider` handshake, `MoveProviderFactory`, bounded `MatchQueue`, `MatchmakingService`, LINQ `LeaderboardService`
- [x] Infrastructure layer (`ChessArena.Infrastructure`): EF Core PostgreSQL/SQLite (`Entities`, `AppDbContext`, `MatchRepository` idempotent atomic Elo and unrated rules), `UciProtocol`, hardened Docker `UciDockerBotPlayer`, `PastedBotBuilder`
- [x] API and real-time layer (`ChessArena.Api`): Minimal API REST endpoints, `AuthService`, SignalR `GameHub`, `ActiveMatchRegistry`, `MatchWorker`, `InviteExpiryWorker`, `GlobalExceptionHandler`, Serilog (169/169 passing)
- [x] Frontend: Svelte 5 and `chessground` live board, lobby, bot code editor, invite links, matchmaking, leaderboard (16/16 passing)
- [x] Benchmarks: hardware vs. microcoded `PEXT`, Naive vs. Bitboard MoveGen (15-iteration CI), `lock+Queue` vs. `Channel` under load

## Author and division of work

Individual project by **Patryk Różański** — responsible for the full architecture and implementation across all layers (`ChessArena.Domain` engine, `ChessArena.Application` services, `ChessArena.Infrastructure` EF Core & Docker UCI runner, `ChessArena.Api` REST/SignalR backend, `ChessArena.Tests`, `ChessArena.Benchmarks`, and the Svelte 5 frontend).
