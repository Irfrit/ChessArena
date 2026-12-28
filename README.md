# ChessArena

> Full-stack chess platform and sandboxed UCI bot arena written from scratch in C# / .NET 11 and Svelte 5.

Inspired by [Optimizing Bishop, Rook, and Queen Move Generation in a Chess Engine (Aryan Naraghi, CppCon)](https://www.youtube.com/watch?v=i4XWhpoKPDs).

## What this project does

ChessArena lets humans, guests, a built-in engine, and user-submitted Dockerised UCI bots play timed games (Bullet, Blitz, Rapid, Classical) with live SignalR boards, in-game controls (ready handshake, resign, draw offers, takebacks, promotion picker, SAN move history), shareable invite links, Elo-window matchmaking, and per-category leaderboards.

The chess engine (`ChessArena.Domain`) is built from scratch with zero third-party chess libraries: 64-bit bitboards, precomputed hardware `BMI2`/`PEXT` and compact Fancy Magic sliding attacks, zero-allocation move generation, incremental Zobrist hashing, SAN notation, FIDE end-of-game rules, and an Alpha-Beta/Quiescence/Transposition-Table search with MVV-LVA and killer-move ordering, delta-pruned quiescence, principal variation search, and late move reductions.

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
| `ChessArena.Domain` | Bitboards, precomputed attack tables, zero-alloc move gen, `MakeMove`/`UnmakeMove`, `Perft`, Zobrist, SAN notation, FIDE rules, PVS/LMR/delta-pruned quiescence engine, `IMoveProvider` | None (pure C#) |
| `ChessArena.Application` | `TimeControl`, `EloCalculator`, `GameSession` (clocks, `BoardLock`, live actions, async persistence hooks, recovery replay), `HumanMoveProvider`, pooling `MoveProviderFactory`, bounded `MatchQueue`, TTL-pruning `MatchmakingService`, LINQ `LeaderboardService` | `Domain` |
| `ChessArena.Infrastructure` | EF Core (`Entities`, `AppDbContext`, `MatchRepository`), null-safe `UciProtocol`, hardened Docker `UciDockerBotPlayer` (drains stderr, kills process tree), `PastedBotBuilder` | `Application` |
| `ChessArena.Api` | Minimal API REST endpoints, `AuthService` (PBKDF2 + HMAC-SHA256, requires `Auth:Secret` outside Development), SignalR `GameHub`, incremental `ActiveMatchRegistry`, move-persisting/recovering `MatchWorker`, `PositionEvalService`, `InviteExpiryWorker`, `GuestCleanupWorker`, `GlobalExceptionHandler`, Serilog | `Application`, `Infrastructure` |
| `ChessArena.Tests` | 213 xUnit tests (Domain engine/`Perft`/Zobrist/SAN, `HumanMoveProvider`, `MatchmakingService` TTL, `PastedBotBuilder`, SQLite EF Core, startup recovery, SignalR `GameHub` behaviour, full `WebApplicationFactory` HTTP API specs, auth token/password security, exception mapping) | `Domain`, `Application`, `Infrastructure`, `Api` |
| `ChessArena.Benchmarks` | `BenchmarkDotNet` and multi-threaded load harness (Lazy/`PEXT`/Magic/Fancy Magic, Naive vs. Bitboard MoveGen, `lock+Queue` vs. `Channel`) | `Domain`, `Application` |
| `frontend/` | Svelte 5, TypeScript, `chessground`, and `@microsoft/signalr` client split into view components (`AppHeader`, `PlayTab`, `LeaderboardTab`, `LiveTab`, `HistoryTab`, `BotsTab`, `MatchView`, `BotModal`) with global styling in `app.css` (16 Vitest tests) | REST + SignalR |

`ChessArena.Domain` has zero external dependencies by design, so rules, move generation, SAN, and search compile and run without starting PostgreSQL, HTTP, or Docker.

## Course rubric and engineering evidence

| Requirement | Implementation in ChessArena |
| --- | --- |
| >= 3 projects / Clean Architecture | 6 `.NET 11` projects (`Domain`, `Application`, `Infrastructure`, `Api`, `Tests`, `Benchmarks`) plus `frontend/` |
| Modern C# / .NET 11 | `readonly record struct`, `Span<T>` / `ReadOnlySpan<T>` / `stackalloc`, `Bmi2.X64` / `BitOperations` intrinsics, primary constructors, pattern matching, `IAsyncDisposable`, `ExecuteUpdateAsync`, injectable `TimeProvider` |
| Dependency injection | Constructor DI across `Program.cs`, `MatchWorker`, `GameHub`, `AuthService`, `MoveProviderFactory`, and `IUciBotFactory` (Dependency Inversion) |
| Design patterns (beyond DI) | Strategy (`IMoveProvider`), Factory (`MoveProviderFactory` + `IUciBotFactory`), Observer (`GameSession` events), Repository (`MatchRepository`), Producer-Consumer (`MatchQueue` + `MatchWorker`) |
| LINQ | `LeaderboardService` (`Where`, `OrderByDescending`, `ThenByDescending`, `Take`, indexed `Select`) and EF Core projections/queries in `MatchRepository` and `Program.cs` |
| Async/await and concurrency | `GameSession` linked `CancellationTokenSource`, awaited persistence events, `TaskCompletionSource` mailboxes (`HumanMoveProvider`, `WaitForTurnAsync`, event-driven `ActiveMatchRegistry.WaitForMatchAsync`), `Channel<MatchJob>`, `SemaphoreSlim(4,4)`, `BackgroundService` workers, `BoardLock`, `ConcurrentBag` engine pool, and lock-free cached snapshots |
| EF Core persistence | `AppDbContext` Fluent API (composite unique indexes, explicit FKs), PostgreSQL (`Npgsql`) and SQLite, atomic Elo transactions (`OrderBy(r => r.PlayerId)` deadlock avoidance), atomic `ExecuteUpdateAsync` invite join |
| Error handling and validation | `GlobalExceptionHandler` (`IExceptionHandler`) mapping domain, auth, and not-found errors to RFC 7807 `ProblemDetails` JSON, `409 Conflict` duplicate checks, and `401`/`403` auth and ticket-ownership checks |
| Logging | `Serilog.AspNetCore` structured application and exception logging, with ASP.NET request logging raised to `Warning` |
| Automated behaviour tests | 213/213 xUnit tests (`Perft`, Zobrist, SAN, EF Core, startup recovery, SignalR Hub, HTTP API, auth security) and 16/16 Vitest frontend tests |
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
- `BuiltInEnginePlayer` implements `IMoveProvider` with material and Piece-Square Tables (`sq ^ 56` rank mirroring), Iterative Deepening, Negamax with Alpha-Beta pruning, principal variation search, late move reductions, MVV-LVA and killer-move ordering, capture-only delta-pruned quiescence at `depth == 0`, and a 262,144-entry Transposition Table packed into 16-byte entries. The search keeps a running white-positive score: it is seeded once from `Evaluator.WhiteScore`, updated per make/unmake by `Evaluator.MoveDelta`, and read directly at leaves, so evaluation is O(1) instead of walking every piece.
- Search runs on a private `_searchBoard` copied from the caller's position with `Board.CopyFrom`, so concurrent snapshot reads never observe in-place make/unmake mutations.

### 2. Application layer (`ChessArena.Application`)
- `HumanMoveProvider` bridges SignalR `SubmitMove` calls into `GameSession` using an idempotent `TaskCompletionSource<Move>` mailbox and a `WaitReadyAsync` handshake gate so clocks stay paused until both humans are connected. `GameHub.JoinMatch` uses an event-driven registry waiter instead of a fixed poll, so a join that arrives while the match is queued receives its snapshot and marks ready as soon as the worker registers the game.
- `GameSession` tracks elapsed time with monotonic `Stopwatch.GetTimestamp()` and enforces timeouts with a linked `CancellationTokenSource`; clocks stay frozen during the ready handshake and start cleanly once every human is ready. All live `Board` mutations (legality checks, SAN formatting, `MakeMove`/`UnmakeMove`, end-of-game rules, UCI parsing, snapshot rebuilds) run under `BoardLock`. Each turn generates legal moves twice at most — once for validation and SAN disambiguation, once for the opponent's reply and FIDE status — caches the resulting legal-move list for snapshot reuse, and feeds providers from a flat history buffer without a per-turn `ToArray()` copy. Resign, draw offers, and takebacks are synchronized under `_actionGate`, interrupting pending waits through `_interruptCts` and waking `SubmitMove` waiters via `PulseTurnWaiters()`; takebacks also clear stale buffered human moves and pending draw offers.
- `MovePlayed` and `TakenBack` are awaited async events, so move persistence and takeback cleanup complete inside the game loop instead of waiting for game end. `GameSession` can also replay stored moves in its constructor to restore board position, SAN history, repetition history, and terminal status after a crash.
- `MatchmakingService` pairs players on the same time control using a widening Elo window (`100 + waitedSeconds * 5`), tracks per-ticket ownership, and prunes queued tickets, ownership entries, and match results after a 10-minute TTL (injectable `TimeProvider` for deterministic tests). Re-queueing releases the previous ticket's ownership.
- `MoveProviderFactory` creates built-in engines, human providers, or Docker UCI bots through the injected `IUciBotFactory`, and pools released `BuiltInEnginePlayer` instances (up to 8, clearing each engine's transposition table between games and reconfiguring depth) so matches do not allocate a fresh 4 MiB table per game.
- `MatchQueue` wraps a bounded `Channel<MatchJob>` (`BoundedChannelFullMode.Wait`) to decouple HTTP requests from multi-minute games with async backpressure.
- `LeaderboardService` ranks active players per `TimeControlCategory` (`Bullet`, `Blitz`, `Rapid`, `Classical`) with optional `botsOnly` filtering.

### 3. Infrastructure layer (`ChessArena.Infrastructure`)
- `Entities`, `AppDbContext`, and `MatchRepository` map `Players`, `PlayerRatings` (unique `(PlayerId, Category)`), `Matches`, and `Moves` (unique `(MatchId, Ply)`). The app uses PostgreSQL (`Npgsql`) when configured and SQLite locally for zero-setup dev and tests.
- `CompleteMatchAndUpdateEloAsync` checks for prior completion inside an explicit SQL transaction and loads rating rows ordered by `PlayerId` (`OrderBy(r => r.PlayerId)`) to avoid circular-wait deadlocks. Rated games are matchmaking human-vs-human pairings and direct bot-vs-bot matches; guests, invites, direct human-vs-human matches, and human-vs-bot matches are unrated.
- `UciProtocol` converts between 2-byte `Move` values and UCI strings (`e2e4`, `e7e8q`), returning `null` instead of throwing for malformed or illegal UCI input.
- `UciDockerBotPlayer` starts bot containers through `ProcessStartInfo.ArgumentList` (avoiding shell injection) with `--network none`, `--memory=256m --memory-swap=256m`, `--cpus=1`, `--pids-limit=32`, `--read-only`, `--cap-drop=ALL`, and `--security-opt=no-new-privileges`. A background task continuously drains stderr so a chatty bot cannot block on a full pipe, and `DisposeAsync()` kills the process tree and awaits the drain. `PastedBotBuilder` packages user-pasted Python, C++, C#, JavaScript, or Go bot code into a local Docker UCI image.

### 4. API and real-time layer (`ChessArena.Api`)
- The host uses `WebApplication.CreateSlimBuilder`, source-generated `System.Text.Json` metadata for HTTP and SignalR payloads, `MapStaticAssets` (build-time manifest, precompressed variants, ETags), and a `Microsoft.AspNetCore: Warning` Serilog override so requests are not logged twice.
- `AuthService` hashes passwords with PBKDF2 (`PasswordHasher<PlayerEntity>`) and signs stateless HMAC-SHA256 bearer tokens verified with `CryptographicOperations.FixedTimeEquals`. It uses a hardcoded fallback secret only in the `Development` environment and throws on startup if `Auth:Secret` is missing in any other environment.
- `MatchWorker` caps concurrent games with `SemaphoreSlim(4, 4)`, opens a fresh DI scope per match, persists each move as it is played (deleting rows beyond the new move count on takeback), and refreshes an immutable `MatchSnapshot` under `BoardLock` whenever the board changes (`Started`, `MovePlayed`, `TakenBack`). On startup it requeues unfinished `Queued`/`InProgress` matches, infers player specs from stored players, and replays stored moves. Recovered games restart their clocks from the match's initial time because remaining clock time is not persisted yet.
- `ActiveMatch` keeps UCI/SAN move history in persistent immutable lists (appending one move or truncating on takeback) and reuses `GameSession`'s cached post-move legal-move list instead of rebuilding history and regenerating moves on every ply. `ActiveMatch.GetLiveSnapshot()` projects the cached remaining time to the current UTC instant without touching the live board, and `GameHub` refreshes/serves snapshots as players become ready. `GameHub` and `GET /api/matches/live` serve snapshots from `ActiveMatchRegistry`, so spectators never touch the live board or stall the game loop.
- `PositionEvalService` serves `/api/eval` with two pre-created pooled engines (one per slot), a 150 ms per-request search budget, clamped depth 1..6, and a bounded in-memory cache (`SizeLimit = 4096`) keyed by depth and FEN.
- `InviteExpiryWorker` aborts unclaimed invites after 10 minutes, `GuestCleanupWorker` deletes unreferenced guest identities older than 24 hours, and `POST /api/matches/{id}/join` uses a single conditional `ExecuteUpdateAsync(... WHERE State = WaitingForOpponent)` so concurrent joins cannot enqueue duplicate jobs. `GET /api/players` lists only registered accounts and bots, hiding transient guests.
- `GET /api/matches` pushes category/player/search filtering, ordering, and limit into SQL (escaping `%`, `_`, and `\` in search patterns); `GET /api/matches/{id}` returns replayed `MovesSan`, final `Fen`, and every ply's `Fens` for review. `POST /api/matches` requires the caller to participate or own a bot and validates specs, clamping engine depth to 1..6; `IsRanked` is set server-side (true only for direct bot-vs-bot matches, with human-vs-human direct matches unranked).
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

| Workload | Naive `[8,8]` | Bitboard (Before Tuning) | Bitboard (Pass 1) | Bitboard (Pass 4) | Bitboard (Pass 5) | vs. Naive | Tuning Gain | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: | --- | --- | ---: |
| Legal move generation (1 position) | 2,580.3 ns +/- 8.9 ns | 1,374.0 ns | 976.2 ns | 902.2 ns | **843.2 ns +/- 1.6 ns** | **3.06x faster** | **-38.6% (1.63x)** | 0 B |
| `Perft(3)` (97,862 nodes) | 5.989 ms +/- 0.015 ms | 3.248 ms | 2.208 ms | 2.105 ms | **1.863 ms +/- 0.005 ms** | **3.21x faster** | **-42.6% (1.74x)** | 0 B |

See [BlazingFastDotnet Optimization Passes](#blazingfastdotnet-optimization-passes) below for the step-by-step breakdown of every pass.

### 3. Engine search: incremental evaluation, capture-only quiescence & search loop (Zen 3, 15 iterations)

[`EngineBenchmarks`](benchmarks/ChessArena.Benchmarks/EngineBenchmarks.cs) measures the leaf evaluator and fixed-depth searches across four distinct game phases (tactical Kiwipete, opening Startpos, closed middlegame, and rook/pawn endgame). Each search clears the transposition table first, so a warm table cannot mask evaluation cost.

| Workload | Baseline | Pass 2 (DeepSeek V4.1 Flash) | Pass 3 (Gemini 4 Neon) | Pass 4 (Gemini 4 Neon) | Pass 5 (Gemini 4 Neon) | Pass 6 (DeepSeek V4.1 Flash) | Pass 7 (DeepSeek V4.1 Flash) | Total Gain | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `Evaluate` — Kiwipete | 22.45 ns | 19.41 ns | 18.96 ns | 19.55 ns | **19.55 ns** | 19.55 ns (unchanged) | 19.55 ns (unchanged) | **-12.9% (1.15x)** | 0 B |
| `Evaluate` — dense middlegame | 22.18 ns | 19.45 ns | 18.72 ns | 19.51 ns | **19.51 ns** | 19.51 ns (unchanged) | 19.51 ns (unchanged) | **-12.0% (1.14x)** | 0 B |
| Search depth 4 — Kiwipete | 6.499 ms | 5.414 ms (-16.7%) | 3.560 ms (-45.2%) | 3.074 ms (-52.7%) | 2.892 ms | 2.825 ms +/- 0.007 ms *(neutral vs P5 rerun)* | **898.8 us +/- 3.6 us** | **-86.2% (7.23x)** | 0 B |
| Search depth 5 — Startpos | 1.373 ms | 1.129 ms (-17.8%) | 0.887 ms (-35.4%) | 0.673 ms (-51.0%) | 0.647 ms | **0.518 ms +/- 0.001 ms** | — | **-62.3% (2.65x)** | 0 B |
| Search depth 4 — Middlegame | — | — | — | 1.695 ms | 1.541 ms | 1.404 ms +/- 0.004 ms | **653.3 us +/- 6.6 us** | **-61.5% (2.59x vs P4 baseline)** | 0 B |
| Search depth 5 — Endgame | — | — | — | 285.0 us | 253.9 us | **237.4 us +/- 0.7 us** | — | **-16.7% (1.20x vs P4 baseline)** | 0 B |

### 4. Queue concurrency: `lock + Queue<T>` vs. `Channel<T>` (Zen 3)

| Benchmark | `lock + Queue<T>` | `Channel<T>` | Takeaway |
| --- | --- | --- | --- |
| Single-threaded BDN (`QueueBenchmarks`) | **9.2 ns** | 28.8 ns | Uncontended thin-lock beats channel bookkeeping |
| Multi-threaded load (`LoadBenchmarks`) | Drops from 43.9 to ~11 Mops/s | Holds ~34 Mops/s (async) | Coarse `Monitor` degrades under contention while `Channel<T>` scales with async backpressure |

### Performance takeaways
- On Zen 2, `Bmi2.X64.IsSupported` returns `true` even though `PEXT` is microcoded (7.2x to 8.4x slower than Fancy Magic). Fancy Magic uses 2.74x less RAM than Plain Magic (`841 KiB` vs. `2.25 MiB`) and stays fast across every x86-64 CPU.
- Combining bitboards (`tzcnt` + O(1) magic/PEXT lookups + L1 empty-board ray pre-filters) with safe .NET 11 JIT tuning and `localsinit`-free hot paths brings `Perft(3)` on Kiwipete to 1.863 ms (~52.5M nodes/sec, 3.21x faster than the `[8,8]` array board) with `0 B` heap allocations.
- Incremental evaluation, capture-only delta-pruned quiescence, flat move stacks, TT-move-first cutoffs, killer-move ordering, principal variation search, and late move reductions cut fixed-depth search times dramatically: depth-4 Kiwipete drops from 6.499 ms to 898.8 us (-86.2%, 7.23x faster), depth-5 Startpos drops from 1.373 ms to 0.518 ms (-62.3%, 2.65x faster), and depth-4 Middlegame drops from 1.695 ms to 653.3 us (-61.5%, 2.59x faster) — all with `0 B` heap allocations.
- Single-threaded microbenchmarks can mislead on concurrency primitives: `lock + Queue<T>` is 3x faster at 1 thread (9.2 ns vs. 28.8 ns) but loses nearly 4x throughput under multi-thread contention, which is why `MatchQueue` uses `System.Threading.Channels`.

## BlazingFastDotnet Optimization Passes

The engine, move generator, game loop, and API were tuned across **seven iterative passes** guided by [BlazingFastDotnet](https://github.com/EgorBo/BlazingFastDotnet) principles: **100% safe C#** (zero `unsafe` blocks), **0 B allocations** on every search and move-generation hot path, and **strict BenchmarkDotNet verification** across multiple suites before keeping any change.

| Pass | Model | Primary Target | Headline Result |
| --- | --- | --- | --- |
| **Pass 1** | Gemini 4 Neon | `Board.MakeMove`/`UnmakeMove`, `MoveGenerator` | `Perft(3)` `3.248 ms -> 2.208 ms` (-32.0%), Legal movegen `1,374 ns -> 976.2 ns` (-29.0%) |
| **Pass 2** | DeepSeek V4.1 Flash | `Evaluator`, `BuiltInEnginePlayer`, `Api`, `GameSession` | Search D4 Kiwipete `6.499 ms -> 5.414 ms` (-16.7%), D5 Startpos `1.373 ms -> 1.129 ms` (-17.8%), AOT-friendly JSON & slim host |
| **Pass 3** | Gemini 4 Neon | Code review, `Quiesce` capture generator, `Evaluator` | Search D4 Kiwipete `5.414 ms -> 3.560 ms` (-34.2% further), D5 Startpos `1.129 ms -> 0.887 ms` (-21.4% further) |
| **Pass 4** | Gemini 4 Neon | `IsSquareAttacked`, `SliderAttacks`, `Board`, `Negamax` loop | `Perft(3)` `-> 2.105 ms`, Legal movegen `-> 902.2 ns`, Search D4 `-> 3.074 ms` (2.11x), D5 `-> 0.673 ms` (2.04x) |
| **Pass 5** | Gemini 4 Neon | `localsinit` elimination, flat move stacks, TT-move-first | `Perft(3)` `-> 1.863 ms` (**3.21x vs Naive**, 52.5M nps), Legal movegen `-> 843.2 ns` (**3.06x**), Search D4 `-> 2.892 ms` (**2.25x**), D5 `-> 0.647 ms` (**2.12x**), Middlegame `-9.0%`, Endgame `-10.9%` |
| **Pass 6** | DeepSeek V4.1 Flash | `BuiltInEnginePlayer` killer-move ordering | Search D5 Startpos `644.9 us -> 517.8 us` (-19.7%), D4 Middlegame `1.502 ms -> 1.404 ms` (-6.5%), D5 Endgame `253.7 us -> 237.4 us` (-6.4%), Kiwipete neutral; `Perft(3)` unchanged (`1.829 ms`) |
| **Pass 7** | DeepSeek V4.1 Flash | `BuiltInEnginePlayer` PVS + late move reductions | Search D4 Kiwipete `2.911 ms -> 898.8 us` (-69.1%), D4 Middlegame `1.439 ms -> 653.3 us` (-54.6%), `0 B` allocated |

### Pass 1 — Board & MoveGenerator hot paths (Gemini 4 Neon)
- **3-XOR move application:** Replaced separate `RemovePiece` + `PutPiece` helper calls in `Board.MakeMove` and `UnmakeMove` with a single `fromTo = fromBit | toBit` XOR across the piece bitboard, side occupancy, and combined occupancy.
- **Local register caching & dead-work elimination:** Hoisted `Bitboards`, `Occupancies`, `Mailbox`, `Zobrist.PieceKeys`, and `Hash` into locals so RyuJIT keeps them in registers instead of reloading fields after every write. Skipped redundant Zobrist updates in `UnmakeMove` (restoring `undo.Hash` directly) and skipped castling Zobrist XORs when castling rights did not change.
- **Integer division & bounds-check elimination:** Replaced `/ 6`, `% 6`, and `% 8` with compare/subtract and bitmasks (`& 7`, `>> 3`), cached `ref int count` in a local register inside `MoveGenerator.AddMoves`, split quiet and capture destination loops to eliminate per-move branching, and sliced `board.Bitboards.AsSpan((int)byColor * 6, 6)` in `IsSquareAttacked` so RyuJIT proves length 6 once and drops all 6 inner bounds checks.

### Pass 2 — Incremental evaluation, TT packing, API & game loop (DeepSeek V4.1 Flash)
- **Precombined PSTs & O(1) leaf evaluation:** Flattened the jagged `int[][]` piece-square tables into flat `material + PST` tables and moved evaluation into the search—seeding `_eval` once via `Evaluator.WhiteScore` and applying `Evaluator.MoveDelta` per make/unmake so quiescence leaves read `_eval` in O(1) instead of walking all 12 bitboards.
- **Cache-friendly transposition table:** Reordered `TtEntry` fields (`ulong`, `int`, `Move`, `byte`, `TtFlag`) to pack from 24 bytes down to **16 bytes**, shrinking the default `2^18` table from 6 MiB to 4 MiB so more probes stay cache-resident. Replaced `% 6` in `ScoreMove` with compare/subtract and added `ResetTranspositionTable()`.
- **Leaner ASP.NET Core & SignalR surface:** Switched to `WebApplication.CreateSlimBuilder`, added a source-generated `AppJsonContext` (shared across HTTP and SignalR) with typed records (`MatchSnapshot`, `MovePlayedPayload`, `OfferEventPayload`, `GameEndedPayload`, `MatchmakingStatusResponse`), switched static hosting to build-time `MapStaticAssets()`, and raised `Microsoft.AspNetCore` default log level to `Warning` to eliminate duplicate per-request console logs.
- **Zero-copy game session & race fix:** Merged `GameSession` legal-move generation so one pass handles legality + SAN disambiguation and the reply pass handles check/mate suffix + FIDE status under `BoardLock` (closing a hub-thread race with `GameRules.GetStatus`). Replaced the per-turn `_history.ToArray()` copy with a flat `ulong[]` buffer, cached all 64 UCI square strings in `UciProtocol`, and simplified `Board` EP/castling square arithmetic.

### Pass 3 — Code review, capture-only quiescence & branchless PST (Gemini 4 Neon)
- **Capture/promotion-only quiescence generator:** Profiling `Quiesce` (which accounts for ~70–85% of search nodes) showed it was calling `GeneratePseudoLegalMoves`—generating every quiet move and running up to 6 castling `IsSquareAttacked` checks per node—only to throw ~85% of them away in a compaction loop. Adding `MoveGenerator.GeneratePseudoLegalCaptures` with fixed `stackalloc Move[128]` / `stackalloc int[128]` buffers cut depth-4 Kiwipete search time by another **34.2%** and depth-5 Startpos by **21.4%** with identical move ordering.
- **Branchless `SignedValue`:** Collapsed separate `WhiteValues` and `BlackValues` arrays into a single `int[12 * 64]` `SignedValues` table with Black scores pre-negated, turning `SignedValue` into one branchless load.
- **Review hardening:** Renamed the suffixless SAN overload to `SanNotation.FormatWithoutSuffix` to avoid overload ambiguity, moved Serilog's `Microsoft.AspNetCore` override before `ReadFrom.Configuration` so config/env vars can still override it, and added Black-to-move `MoveDelta` and capture-generator parity tests.

### Pass 4 — L1 attack pre-filters, RyuJIT codegen & search-loop tuning (Gemini 4 Neon)
- **L1-resident empty-board slider ray pre-filters:** `IsSquareAttacked` runs on every `MakeMove` and returns `false` ~95% of the time—meaning it previously probed the 841 KiB `PextTable` twice on almost every move even when no enemy slider sat on the king's rank, file, or diagonal. Precomputing two 512 B L1-resident tables (`Attacks.RookPseudo` and `Attacks.BishopPseudo`) skips ~80% of slider table probes. Combining pawn, knight, and king checks into one bitwise OR lets superscalar load ports issue all 3 L1 loads in parallel with a single branch.
- **RyuJIT inlining & zero-copy slider entries:** Marked `SliderAttacks` lookup helpers `[MethodImpl(MethodImplOptions.AggressiveInlining)]`, replaced value copies of 16-byte `PextEntry` and 24-byte `MagicEntry` structs with `ref readonly`, and branched directly on JIT-constant `Bmi2.X64.IsSupported`.
- **Fast-path `MakeMove`/`UnmakeMove` & bitboard-shift pawn captures:** Added `Quiet` and `Capture` fast paths in `Board.MakeMove`/`UnmakeMove` and `Evaluator.MoveDelta` (skipping promotion/EP/castling checks on ~90% of moves), hoisted `EnPassant` out of the per-pawn loop, checked E1/E8 once when both castling sides are available, and rewrote `GeneratePawnCapturesAndPromotions` with bitboard shifts so quiescence nodes with no pawn captures do zero pawn-loop iterations.
- **Search-loop JIT hygiene:**
  - Partitioned positive-scored moves (`TT`, captures, promotions) into `[0..scoredCount)` during scoring in `Negamax` so `PickNextMove` only sorts those ~4–6 moves instead of running O(n²) scans over zero-scored quiet moves.
  - Replaced `ref TtEntry` with an integer `ttIndex` in `Negamax` so RyuJIT no longer spills a GC-tracked interior pointer (`byref`) across recursive calls, and replaced dynamic `stackalloc int[count]` with fixed `stackalloc` to avoid `localloc` frame-pointer overhead.
  - Guarded `IsRepetition` with `HalfmoveClock >= 4` (starting 4 plies back, since a 2-ply repetition is impossible) and added raw-index `Evaluator.PieceValuesByIndex` for branchless MVV-LVA scoring.
- **Allocation cleanup:** Replaced `Board.ToFen()`'s `StringBuilder` + string interpolations with a single `stackalloc char[128]` allocation and switched `ActiveMatch.GetLegalDests` to `CollectionsMarshal.GetValueRefOrAddDefault`.

### Pass 5 — `localsinit` elimination, flat move stacks & TT-move-first (Gemini 4 Neon)
- **Eliminating hidden `.locals init` stack zeroing in `Perft` & `GenerateLegalMoves`:** Without `[SkipLocalsInit]` (which requires `AllowUnsafeBlocks`), .NET zero-fills every constant-size `stackalloc` in the method prologue *before* the first branch executes. In `MoveGenerator.Perft`, all 97,862 `depth == 0` leaf calls on Kiwipete were zero-filling 512 B (~50 MB total) just to `return 1`. Splitting `PerftCore` and incrementing `nodes++` at `depth == 1` (still running full `MakeMove`/`UnmakeMove` legality checks on every leaf move) dropped `Perft(3)` by **-11.5%** (`2.105 ms -> 1.863 ms`, **52.5M nodes/sec**). Compacting legal moves in-place inside `GameRules.GenerateLegalMoves` removed a redundant 512 B `stackalloc` buffer per call, dropping `LegalMoveCount_Bitboard` by **-6.5%** (`902.2 ns -> 843.2 ns`).
- **Stockfish-style flat L1-resident move/score stacks:** Replaced `stackalloc` buffers in `Negamax` (1,024 B) and `Quiesce` (768 B) with flat `_moveStack` / `_scoreStack` arrays sliced by `moveStart` across plies. Early returns (`depth <= 0`, TT cutoffs, repetitions, `standPat >= beta`, `captureCount == 0`, TT-move cutoffs) now write zero bytes instead of zero-filling ~1 KiB per node, keeping active plies tightly packed in L1d.
- **TT-move-first before full move generation:** Added an exact `MoveGenerator.IsPseudoLegal` verifier (collision-safe against 64-bit Zobrist collisions, backed by 8 new parity tests) so `Negamax` tries the cached TT best move *before* calling `GeneratePseudoLegalMoves`. Cut-nodes that fail high on the TT move (~85% of cut-nodes) return immediately without generating or scoring the remaining ~35–45 moves. Verified across four chess phases: Kiwipete D4 `-7.1%` (`2.892 ms`), Startpos D5 `-6.2%` (`646.5 us`), closed Middlegame D4 `-9.0%` (`1.541 ms`), and rook/pawn Endgame D5 `-10.9%` (`253.9 us`).

### Pass 6 — Killer-move ordering in `Negamax` (DeepSeek V4.1 Flash)
- **Problem:** `Negamax` ordered the TT move, MVV-LVA captures, and promotions, but tried all remaining quiet moves in raw move-generation order. In quiet positions, TT misses repeatedly searched poor quiet moves first, inflating the node count.
- **Killer slots per ply:** `BuiltInEnginePlayer` now keeps two quiet moves per ply that most recently caused a beta cutoff (`_killers[MaxPly * 2]`), shifting the previous killer into slot 2 on a new cutoff. Matching was folded into the existing `Negamax` capture-partition loop (no second pass, no O(n²) quiet sort), scoring killer 1/2 at `60_000`/`50_000` — below captures (`100_000+`) and promotions (`90_000`) but above unsorted quiets. `ResetTranspositionTable()` clears the killer table with the TT so benchmarks and new games start from a clean state.
- **Measured in the same session** (15 iterations, 0 B allocated; Pass 5 baseline rerun immediately before the change to control run-to-run CPU variance):

| Workload | Pass 5 same-session baseline | Pass 6 | Gain |
| --- | ---: | ---: | ---: |
| Search depth 4 — Kiwipete | 2.818 ms | 2.825 ms | +0.2% (neutral) |
| Search depth 5 — Startpos | 644.9 us | **517.8 us** | **-19.7% (1.25x)** |
| Search depth 4 — Middlegame | 1.502 ms | **1.404 ms** | **-6.5% (1.07x)** |
| Search depth 5 — Endgame | 253.7 us | **237.4 us** | **-6.4% (1.07x)** |

Tactical Kiwipete is capture-dominated, where MVV-LVA already orders most cuts and the extra killer comparisons are neutral; quiet opening/middlegame/endgame positions benefit strongly. Move generation was unchanged (`LegalMoveCount_Bitboard` ~837 ns, `Perft(3)` ~1.829 ms) and all tests passed at that pass, including two new black-promotion and black-en-passant pseudo-legal move tests.

### Pass 7 — Principal variation search & late move reductions (DeepSeek V4.1 Flash)
- **Principal variation search (PVS):** The first legal move at each node is searched with the full window; later moves are probed with a null window (`-alpha - 1, -alpha`) and re-searched with the full window only when they beat alpha. Most non-PV moves fail low without paying for a full-window search.
- **Late move reductions (LMR):** Quiet moves after the first three legal moves, at depth 3 or deeper, outside check are searched one ply shallower first; the null-window search and PVS re-search bring any improving move back to full depth. Promotions and captures are never reduced.
- **Measured in the same session** (15 iterations, 0 B allocated):

| Workload | Baseline | Pass 7 | Gain |
| --- | ---: | ---: | ---: |
| Search depth 4 — Kiwipete | 2.911 ms | **898.8 us** | **-69.1% (3.24x)** |
| Search depth 4 — Middlegame | 1.439 ms | **653.3 us** | **-54.6% (2.20x)** |

All tests pass, including mate-in-one, free-piece capture, and quiescence blunder-avoidance checks.

### Dead-code cleanup
- Removed `OfflineMagicFinder` (offline table-generation scaffold no longer used by runtime code), the unused `Counter.svelte` starter component, unused `LeaderboardService.GetCategorySummaries`/`CategorySummary`, and test-only `MatchmakingService.WaitingCount`.

### What BenchmarkDotNet caught and reverted
- **Full SWAR pawn unrolling in `MoveGenerator` (Pass 1):** Slowed `Perft(3)` by **+10%** (`2.33 ms -> 2.57 ms`) because the larger method exceeded RyuJIT's inlining budget and increased L1i cache pressure — reverted.
- **Incremental eval inside `Board.MakeMove` (Pass 2):** Slowed `Perft(3)` by **+15%** because move-generation-only callers paid for evaluation — moved incremental tracking into `BuiltInEnginePlayer` instead.
- **Bitwise `offset | sq` indexing in `Evaluator` (Pass 4):** Regressed `Evaluate` by **~1 ns** (`18.96 ns -> 19.84 ns`) because RyuJIT folds `offset + sq` into x86 indexed addressing (`[base + idx*4]`) better than bitwise `|` — reverted back to `+`.
- **Bitboard-shift full pawn generation (Pass 6):** Replacing the per-pawn push/capture loop with shift-expanded destination bitboards was neutral/slightly negative: legal movegen `836.9 ns -> 837.3 ns`, `Perft(3)` `1.829 ms -> 1.824 ms` (within noise), and search moved +0.1%/-0.6%/+0.7%/+2.3% across the four phases. The existing per-pawn loop is smaller and already JIT-friendly — reverted.
- **History heuristic first-quiet pick (Pass 6):** Adding a per-side history table and promoting the highest-history quiet move regressed every search phase versus killer-only (Kiwipete +6.4%, Startpos +12.8%, Middlegame +12.7%, Endgame +8.7%) because the extra per-node linear scan outweighed better ordering — reverted.
- **`UndoState` 24 → 16 byte packing (Pass 6):** Narrowing `EnPassantSquare`/`HalfmoveClock` to `short`/`ushort` gave no measurable gain (`Perft(3)` +0.5%, search mixed within noise) and introduced range-truncation risk — reverted to plain `int` fields.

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
# Full .NET test suite (213 tests, ~2 s)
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

Uses local SQLite (`chessarena.db`) by default; set `ConnectionStrings__Postgres` for PostgreSQL, `Auth__Secret` for every deployment outside `Development` (startup throws if it is missing), and `DOCKER_HOST` if using rootless Docker for UCI bots.

## API and SignalR reference

| Endpoint | Purpose |
| --- | --- |
| `GET /health` | Health check |
| `POST /api/auth/register` / `login` / `guest` | Account registration (PBKDF2, 409 on duplicate), login, or transient guest token |
| `POST /api/bots` | Register a Docker image or pasted-code UCI bot (Bearer auth, 409 on duplicate) |
| `GET /api/players` / `POST /api/players` | List registered accounts and bots (guests hidden) or create players/bots |
| `POST /api/matches` | Queue a direct match (Bearer auth, caller must play or own a bot, engine specs only for bots, `202 Accepted`) |
| `POST /api/matches/invite` / `POST /api/matches/{id}/join` | Create or atomically join a friendly invite link (unclaimed invites expire after 10 minutes) |
| `GET /api/matches` / `GET /api/matches/live` / `GET /api/matches/{id}` | Completed match history (category/player/search filters and limit applied in SQL), live cached snapshots (incremental immutable history), and match summary with replayed `MovesSan`, `Fen`, and `Fens` |
| `GET /api/eval` | Bounded-depth engine evaluation (`?fen=...&depth=5`, clamped 1..6) returning White-positive centipawns, forced mate-in-N, and best move SAN (pooled reusable engines, bounded FEN+depth cache) |
| `POST /api/matchmaking` / `GET .../{queueId}` / `POST .../{queueId}/cancel` | Ranked Elo-window matchmaking (Bearer auth, ticket ownership, 10-minute TTL cleanup) |
| `GET /api/leaderboard/{category}` | Top players (`?top=15&botsOnly=true`) |
| `WS /hubs/game` | SignalR hub: `JoinMatch`, `LeaveMatch`, `SubmitMove`, `Resign`, `OfferDraw`/`AcceptDraw`/`DeclineDraw`, `OfferTakeback`/`AcceptTakeback`/`DeclineTakeback` |

## Roadmap

- [x] Architecture and solution setup: runtime diagram, 6-project `.NET 11` Clean Architecture solution
- [x] Chess engine (`ChessArena.Domain`): 2-byte `Move`, hybrid bitboard+mailbox `Board` and FEN, precomputed Lazy/`PEXT`/Plain/Fancy Magic attacks, zero-alloc `MoveGenerator`, `MakeMove`/`UnmakeMove`, `Perft` (Startpos D5 and Kiwipete D4), incremental Zobrist, SAN notation, FIDE `GameRules`, `Evaluator`, `IMoveProvider`, `BuiltInEnginePlayer` (PVS, LMR, delta-pruned quiescence, killer moves, private search board)
- [x] Application layer (`ChessArena.Application`): `TimeControl`, `EloCalculator`, `GameSession` (monotonic clocks, `BoardLock`, live controls, async persistence events, recovery replay, cached legal moves), `HumanMoveProvider` handshake, pooling `MoveProviderFactory`, bounded `MatchQueue`, TTL-pruning `MatchmakingService`, LINQ `LeaderboardService`
- [x] Infrastructure layer (`ChessArena.Infrastructure`): EF Core PostgreSQL/SQLite (`Entities`, `AppDbContext`, `MatchRepository` idempotent atomic Elo and unrated rules), null-safe `UciProtocol`, hardened Docker `UciDockerBotPlayer` (stderr drain, process-tree kill), `PastedBotBuilder`
- [x] API and real-time layer (`ChessArena.Api`): Minimal API REST endpoints (SQL-side match history, authorized match creation), `AuthService` (dev-only fallback secret), pooled/cached `PositionEvalService`, SignalR `GameHub` with event-driven joins, incremental `ActiveMatchRegistry`, move-persisting/recovering `MatchWorker`, `InviteExpiryWorker`, `GuestCleanupWorker`, `GlobalExceptionHandler`, Serilog (213/213 passing)
- [x] Frontend: Svelte 5 and `chessground` live board, spectator/review eval bar, match history tab with move-by-move replay, lobby, bot code editor, invite links, matchmaking, leaderboard split into view components (`AppHeader`, `PlayTab`, `LeaderboardTab`, `LiveTab`, `HistoryTab`, `BotsTab`, `MatchView`, `BotModal`) (16/16 passing)
- [x] Benchmarks: hardware vs. microcoded `PEXT`, Naive vs. Bitboard MoveGen (15-iteration CI), `lock+Queue` vs. `Channel` under load

## Author and division of work

Individual project by **Patryk Różański** — responsible for the full architecture and implementation across all layers (`ChessArena.Domain` engine, `ChessArena.Application` services, `ChessArena.Infrastructure` EF Core & Docker UCI runner, `ChessArena.Api` REST/SignalR backend, `ChessArena.Tests`, `ChessArena.Benchmarks`, and the Svelte 5 frontend).
