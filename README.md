# ChessArena

> Full-stack chess platform and sandboxed UCI bot arena written from scratch in C# / .NET 11 + Svelte 5.

Inspired by [Optimizing Bishop, Rook, and Queen Move Generation in a Chess Engine — Aryan Naraghi (CppCon)](https://www.youtube.com/watch?v=i4XWhpoKPDs).

## What This Project Does

ChessArena lets humans, guests, a built-in engine, and user-submitted Dockerised UCI bots play timed games (**Bullet, Blitz, Rapid, Classical**) with real-time SignalR boards, live controls (ready handshake, resign, draw offers, takebacks, promotion picker, SAN move history), shareable invite links, Elo-window matchmaking, and per-category leaderboards.

The chess engine (`ChessArena.Domain`) is built from scratch with **zero third-party chess libraries**: 64-bit bitboards, precomputed hardware `BMI2`/`PEXT` and compact Fancy Magic sliding attacks, zero-allocation move generation, incremental Zobrist hashing, SAN notation, FIDE end-of-game rules, and an Alpha-Beta/Quiescence/Transposition-Table search.

## Architecture

![ChessArena Runtime Architecture](docs/architecture.png)

### Solution Layout (6 .NET Projects + Svelte 5 Frontend)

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
| `ChessArena.Tests` | **150 xUnit tests** (Domain engine/`Perft`/Zobrist/SAN, `HumanMoveProvider`, `MatchmakingService`, `PastedBotBuilder`, SQLite EF Core, SignalR `GameHub` behaviour, full `WebApplicationFactory` HTTP API specs) | `Domain`, `Application`, `Infrastructure`, `Api` |
| `ChessArena.Benchmarks` | `BenchmarkDotNet` + multi-threaded load harness (Lazy/`PEXT`/Magic/Fancy Magic, Naive vs. Bitboard MoveGen, `lock+Queue` vs. `Channel`) | `Domain`, `Application` |
| `frontend/` | Svelte 5 + TypeScript + `chessground` + `@microsoft/signalr` client (**16 Vitest tests**) | REST + SignalR |

`ChessArena.Domain` has zero external dependencies by design: rules, move generation, SAN, and search compile and run without starting PostgreSQL, HTTP, or Docker.

## Course Rubric & Engineering Evidence

| Requirement | Implementation in ChessArena |
| --- | --- |
| **≥ 3 Projects / Clean Architecture** | 6 `.NET 11` projects (`Domain`, `Application`, `Infrastructure`, `Api`, `Tests`, `Benchmarks`) + `frontend/` |
| **Modern C# / .NET 11** | `readonly record struct`, `Span<T>` / `stackalloc`, `CollectionsMarshal.AsSpan`, `Bmi2.X64` / `BitOperations` intrinsics, primary constructors, pattern matching, `IAsyncDisposable`, `ExecuteUpdateAsync` |
| **Dependency Injection** | Constructor DI across `Program.cs`, `MatchWorker`, `GameHub`, `AuthService`, `MoveProviderFactory` + `IUciBotFactory` (Dependency Inversion) |
| **Design Patterns (beyond DI)** | **Strategy** (`IMoveProvider`), **Factory** (`MoveProviderFactory` + `IUciBotFactory`), **Observer** (`GameSession` events), **Repository** (`MatchRepository`), **Producer-Consumer** (`MatchQueue` + `MatchWorker`) |
| **LINQ** | `LeaderboardService` (`Where`, `OrderByDescending`, `ThenByDescending`, `Take`, indexed `Select`, `GroupBy`, `Average`, `Max`) and EF Core projections in `MatchRepository` / `Program.cs` |
| **Real `async`/`await` & Concurrency** | `GameSession` linked `CancellationTokenSource`, `TaskCompletionSource` mailboxes (`HumanMoveProvider`, `WaitForTurnAsync`), `Channel<MatchJob>`, `SemaphoreSlim(4,4)`, `BackgroundService`, `BoardLock` + lock-free cached snapshots |
| **EF Core Persistence** | `AppDbContext` Fluent API (composite unique indexes, explicit FKs), PostgreSQL (`Npgsql`) + SQLite, atomic Elo transactions (`OrderBy(r => r.PlayerId)` deadlock avoidance), atomic `ExecuteUpdateAsync` invite join |
| **Error Handling & Validation** | `GlobalExceptionHandler` (`IExceptionHandler`) mapping domain/auth/not-found errors to RFC 7807 `ProblemDetails` JSON, `409 Conflict` duplicate checks, `401`/`403` auth & ticket-ownership checks |
| **Logging** | `Serilog.AspNetCore` structured request & exception logging |
| **Automated Behaviour Tests** | **150/150** xUnit tests (`Perft`, Zobrist, SAN, EF Core, SignalR Hub, HTTP API) + **16/16** Vitest frontend tests |
| **Benchmarks** | `BenchmarkDotNet` (`[MemoryDiagnoser]`, `0 B` allocated) + multi-threaded contention harness |

## How Each Layer Works

### 1. Chess Engine (`ChessArena.Domain`)
- **2-byte `Move` (`readonly record struct Move(ushort Raw)`):** Packs `From` (6 bits), `To` (6 bits), and `Flags` (4 bits) into 16 bits instead of a 24+ byte heap `class`. 32 moves fit in one 64-byte L1 cache line with zero GC pressure.
- **Hybrid Bitboard + Mailbox `Board`:** 12 flat `ulong` piece bitboards (`(int)color * 6 + (int)type`), 3 precomputed occupancies (`White`, `Black`, `All`), and a `byte[64]` mailbox so `RemovePiece` and capture lookups run in `O(1)`. Coordinates use Little-Endian Rank-File (`A1 = 0 .. H8 = 63`).
- **Precomputed Attack Tables & Zero-Alloc MoveGen:** `GeneratedSliderAttackTables.cs` bakes magic/PEXT tables into source for instant startup. `GeneratePseudoLegalMoves` writes into a caller-owned `stackalloc Move[256]` (`Span<Move>`) using `BitOperations.TrailingZeroCount` (`tzcnt`) and `bb &= bb - 1`. Verified to the exact node on **Startpos Depth 5 (`4,865,609`)** and **Kiwipete Depth 4 (`4,085,603`)**.
- **Incremental Zobrist Hashing, SAN & FIDE `GameRules`:** `PutPiece`, `RemovePiece`, and `MakeMove` update `Board.Hash` in `O(1)` via XOR. `SanNotation` formats full disambiguated algebraic notation (`Raxd1+`, `e8=Q#`). `GameRules.GetStatus` enforces FIDE priority order (checkmate/stalemate before 50-move, 3-fold repetition, and insufficient material).
- **Built-in Engine (`BuiltInEnginePlayer : IMoveProvider`):** Material + Piece-Square Tables (`sq ^ 56` rank mirroring), Iterative Deepening, Negamax with Alpha-Beta pruning, MVV-LVA move ordering, Quiescence search at `depth == 0`, and a 262,144-entry Transposition Table.

### 2. Application Layer (`ChessArena.Application`)
- **`HumanMoveProvider`:** Bridges SignalR `SubmitMove` calls into `GameSession` via an idempotent `TaskCompletionSource<Move>` mailbox and a `WaitReadyAsync` handshake gate so clocks stay frozen until both humans are connected and ready.
- **`GameSession` Concurrency & Live Controls:**
  - Measures elapsed thinking time with monotonic `Stopwatch.GetTimestamp()` and enforces timeouts via a linked `CancellationTokenSource`.
  - Serializes all live `Board` mutations (legality check, SAN formatting, `MakeMove`/`UnmakeMove`, UCI parsing, snapshot rebuilds) under `BoardLock`.
  - Coordinates live resign, draw offers, and takebacks under `_actionGate`, interrupting pending waits cleanly via `_interruptCts` and waking `SubmitMove` waiters via `PulseTurnWaiters()`.
- **`MatchmakingService`:** Lichess-style widening Elo window (`100 + waitedSeconds * 5`) with per-ticket ownership tracking.
- **Bounded `MatchQueue` (`Channel<MatchJob>`):** Decouples HTTP requests from multi-minute games with `BoundedChannelFullMode.Wait` backpressure.
- **LINQ `LeaderboardService`:** Ranks active players per `TimeControlCategory` (`Bullet`, `Blitz`, `Rapid`, `Classical`) with optional `botsOnly` filtering and per-category aggregates.

### 3. Infrastructure Layer (`ChessArena.Infrastructure`)
- **EF Core Persistence (`Entities`, `AppDbContext`, `MatchRepository`):** Maps `Players`, `PlayerRatings` (unique `(PlayerId, Category)`), `Matches`, and `Moves` (unique `(MatchId, Ply)`). Supports PostgreSQL (`Npgsql`) in production and local SQLite for zero-setup dev/tests.
- **Idempotent Atomic Elo & Rating Policy:** `CompleteMatchAndUpdateEloAsync` guards against double-completion inside an explicit SQL transaction and loads rating rows sorted by `PlayerId` (`OrderBy(r => r.PlayerId)`) to prevent circular-wait deadlocks. Guests, friendly invites, and human-vs-bot matches are unrated; human-vs-human and bot-vs-bot matches update Elo.
- **UCI Protocol, Hardened Docker Sandbox & `PastedBotBuilder`:** `UciDockerBotPlayer` launches containers via `ProcessStartInfo.ArgumentList` (no shell injection) with `--network none`, `--memory=256m --memory-swap=256m`, `--cpus=1`, `--pids-limit=32`, `--read-only`, `--cap-drop=ALL`, `--security-opt=no-new-privileges`, and cleans up on `DisposeAsync()`. `PastedBotBuilder` lets users paste Python/C++/C#/JS/Go bot source code and builds a sandboxed UCI image.

### 4. API & Real-Time Layer (`ChessArena.Api`)
- **`AuthService`:** PBKDF2 password hashing (`PasswordHasher<PlayerEntity>`) and stateless HMAC-SHA256 tokens verified with `CryptographicOperations.FixedTimeEquals`.
- **`ActiveMatchRegistry` + `MatchWorker`:** `MatchWorker` caps concurrent games with `SemaphoreSlim(4, 4)`, opens a fresh DI scope per match, and rebuilds an immutable `LiveMatchSnapshot` under `BoardLock` whenever the board changes (`Started`, `MovePlayed`, `TakenBack`). SignalR `GameHub` and `GET /api/matches/live` serve that cached snapshot without touching the live board or stalling the game loop.
- **`InviteExpiryWorker` + Atomic Invite Join:** `POST /api/matches/{id}/join` uses a single conditional SQL `ExecuteUpdateAsync(... WHERE State = WaitingForOpponent)` so concurrent joins can never enqueue duplicate match jobs.
- **`GlobalExceptionHandler` (`IExceptionHandler`) + Serilog:** Maps `ArgumentException` → `400`, `UnauthorizedAccessException` → `401`, `KeyNotFoundException` → `404`, and unexpected errors → `500` as RFC 7807 `ProblemDetails` JSON.

## Benchmarks

Measured with **.NET 11**, **BenchmarkDotNet 0.15.8** (`Job.ShortRun`, `InProcessEmitToolchain`, `[MemoryDiagnoser]`, **`0 B` allocated** across all engine/movegen hot paths).

### 1. Sliding-Piece Attack Lookups — Hardware `PEXT` vs. Microcoded `PEXT`

The two machines below run different CPUs and OSes (Linux vs. Windows 11), so **raw nanoseconds are not compared across machines** — each table compares **lookup methods within the same CPU** to isolate hardware `BMI2`/`PEXT` vs. microcoded `PEXT`.

#### Machine A — Hardware `BMI2`/`PEXT` (AMD Ryzen 7 5700X, Zen 3, Linux)

| Piece  |     Lazy |         PEXT | Plain Magic | Fancy Magic | `PEXT` vs. Fancy Magic |
| ------ | -------: | -----------: | ----------: | ----------: | --- |
| Rook   | 5.189 ns | **1.003 ns** |    1.375 ns |    1.354 ns | **1.35× faster** |
| Bishop | 4.621 ns | **1.017 ns** |    1.284 ns |    1.238 ns | **1.22× faster** |
| Queen  | 9.661 ns | **1.509 ns** |    2.351 ns |    2.216 ns | **1.47× faster** |

#### Machine B — Microcoded `BMI2`/`PEXT` (AMD Ryzen 5 3600, Zen 2, Windows 11, 5-run median)

| Piece  |      Lazy |      PEXT | Plain Magic |  Fancy Magic | `PEXT` vs. Fancy Magic |
| ------ | --------: | --------: | ----------: | -----------: | --- |
| Rook   |  7.135 ns | 15.444 ns |    1.817 ns | **1.832 ns** | **8.4× slower** (2.2× slower than Lazy) |
| Bishop |  6.712 ns | 12.038 ns |    1.784 ns | **1.670 ns** | **7.2× slower** (1.8× slower than Lazy) |
| Queen  | 13.742 ns | 25.190 ns |    3.095 ns | **3.000 ns** | **8.4× slower** (1.8× slower than Lazy) |

<details>
<summary>Full BenchmarkDotNet output &amp; Table Memory Footprint</summary>

#### Table Memory Footprint

| Implementation | `ulong` Entries |     Bytes | Size      |
| -------------- | --------------: | --------: | --------- |
| PEXT           |         107,648 |   861,184 | ~841 KiB  |
| Plain Magic    |         294,912 | 2,359,296 | ~2.25 MiB |
| Fancy Magic    |         107,648 |   861,184 | ~841 KiB  |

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

### 2. Move Generation — Naive `[8,8]` Array vs. Bitboards (Kiwipete, Zen 3)

`[GlobalSetup]` asserts both implementations agree on Kiwipete (`48` legal moves, `Perft(3) = 97,862`).

| Workload | Naive `[8,8]` | Bitboard (Before Tuning) | Bitboard (Tuned) | vs. Naive | Tuning Gain | Allocated |
| --- | ---: | ---: | ---: | --- | --- | ---: |
| Legal move generation (1 position) | 2,566.1 ns | 1,374.0 ns | **952.2 ns** | **2.69× faster** | **-30.7% (1.44×)** | 0 B |
| `Perft(3)` (97,862 nodes) | 5.991 ms | 3.248 ms | **2.234 ms** | **2.68× faster** | **-31.2% (1.45×)** | 0 B |

*Tuned with [BlazingFastDotnet](https://github.com/EgorBo/BlazingFastDotnet) and Gemini Neon (100% safe C#, zero `unsafe`, verified step-by-step against BenchmarkDotNet):*
- Replaced `RemovePiece`/`PutPiece` in `Board.MakeMove` and `UnmakeMove` with a 3-XOR `fromTo` fast path, local array/hash caching, skipped dead Zobrist lookups in `UnmakeMove`, skipped unchanged castling Zobrist loads, and replaced `/ 6`, `% 6`, `% 8` with compare/mask ops.
- Cached `ref int count` in a local register and split quiet/capture bitboards in `MoveGenerator.AddMoves`; replaced signed `sq / 8` with `sq >> 3` and sliced `board.Bitboards.AsSpan(offset, 6)` in `IsSquareAttacked`.
- Tested and reverted full White/Black SWAR pawn unrolling after `Perft(3)` regressed by +10% (2.33 → 2.57 ms) from exceeding RyuJIT's inlining budget and bloating L1i cache.

### 3. Queue Concurrency — `lock + Queue<T>` vs. `Channel<T>` (Zen 3)

| Benchmark | `lock + Queue<T>` | `Channel<T>` | Takeaway |
| --- | --- | --- | --- |
| Single-threaded BDN (`QueueBenchmarks`) | **9.2 ns** | 28.8 ns | Uncontended thin-lock beats channel bookkeeping |
| Multi-threaded load (`LoadBenchmarks`) | Collapses **43.9 → ~11 Mops/s** | Holds **~34 Mops/s** (async) | Coarse `Monitor` degrades under contention; `Channel<T>` scales + gives async backpressure |

### Key Performance Takeaways
- **Zen 2 microcode `PEXT` trap:** `Bmi2.X64.IsSupported` returns `true` on Zen 2 even though `PEXT` is microcoded (7.2–8.4× slower than Fancy Magic). Fancy Magic uses **2.74× less RAM** than Plain Magic (`841 KiB` vs. `2.25 MiB`) and stays fast across every x86-64 CPU.
- **Bitboard MoveGen:** Eliminating 64-square scans (`tzcnt`) + O(1) magic lookups cuts both single-node legal movegen and full `Perft(3)` in half with `0 B` heap allocations.
- **Never choose concurrency primitives from 1-thread microbenchmarks:** `lock + Queue<T>` wins at 1 thread (9.2 ns vs. 28.8 ns) but collapses ~4× under multi-thread contention, justifying `System.Threading.Channels` for `MatchQueue`.

## Running Locally

### Quick Deploy (Single Port — API + Built Frontend)

```bash
# Builds Svelte frontend into wwwroot and publishes API to publish/chessarena-portable/
./publish-portable.sh
ASPNETCORE_URLS=http://0.0.0.0:5125 ./publish/chessarena-portable/ChessArena.Api
```

Open `http://localhost:5125` in your browser. (Pass `--self-contained` to bundle the .NET runtime into the output folder.)

### Development Mode (Hot Reload)

```bash
# Terminal 1 — API (use --no-launch-profile so ASPNETCORE_URLS is respected)
ASPNETCORE_URLS=http://0.0.0.0:5125 dotnet run --no-launch-profile --project src/ChessArena.Api

# Terminal 2 — Svelte 5 dev server
VITE_API_URL=http://localhost:5125 npm --prefix frontend run dev -- --host 0.0.0.0 --port 5173
```

### Tests & Benchmarks

```bash
# Full .NET test suite (150 tests, ~2 s)
dotnet test -c Release

# Frontend typecheck & Vitest suite (16 tests)
npm --prefix frontend run check && npm --prefix frontend test

# BenchmarkDotNet & multi-threaded load suites
dotnet run -c Release --project benchmarks/ChessArena.Benchmarks
```

*Configuration notes:* Uses local SQLite (`chessarena.db`) by default; set `ConnectionStrings__Postgres` for PostgreSQL, `Auth__Secret` for public deployments, and `DOCKER_HOST` if using rootless Docker for UCI bots.

## API & SignalR Reference

| Endpoint | Purpose |
| --- | --- |
| `GET /health` | Health check |
| `POST /api/auth/register` / `login` / `guest` | Account registration (PBKDF2, 409 on duplicate), login, or guest token |
| `POST /api/bots` | Register a Docker image or pasted-code UCI bot (Bearer auth, 409 on duplicate) |
| `GET /api/players` / `POST /api/players` | List or create players/bots |
| `POST /api/matches` | Queue a match (Bearer auth, validates distinct existing players, `202 Accepted`) |
| `POST /api/matches/invite` / `POST /api/matches/{id}/join` | Create or atomically join a friendly invite link |
| `GET /api/matches/live` / `GET /api/matches/{id}` | Live cached snapshots / finished match summary with replayed `MovesSan` & `Fen` |
| `POST /api/matchmaking` / `GET .../{queueId}` / `POST .../{queueId}/cancel` | Ranked Elo-window matchmaking (Bearer auth + ticket ownership) |
| `GET /api/leaderboard/{category}` | Top players (`?top=15&botsOnly=true`) |
| `WS /hubs/game` | SignalR hub: `JoinMatch`, `LeaveMatch`, `SubmitMove`, `Resign`, `OfferDraw`/`AcceptDraw`/`DeclineDraw`, `OfferTakeback`/`AcceptTakeback`/`DeclineTakeback` |

## Roadmap

- [x] **Architecture & Solution Setup:** Runtime diagram, 6-project `.NET 11` Clean Architecture solution
- [x] **Chess Engine (`ChessArena.Domain`):** 2-byte `Move`, hybrid bitboard+mailbox `Board` + FEN, precomputed Lazy/`PEXT`/Plain/Fancy Magic attacks, zero-alloc `MoveGenerator`, `MakeMove`/`UnmakeMove`, `Perft` (Startpos D5 & Kiwipete D4), incremental Zobrist, SAN notation, FIDE `GameRules`, `Evaluator`, `IMoveProvider`, `BuiltInEnginePlayer`
- [x] **Application Layer (`ChessArena.Application`):** `TimeControl`, `EloCalculator`, `GameSession` (monotonic clocks, `BoardLock`, live controls, Observer events), `HumanMoveProvider` handshake, `MoveProviderFactory`, bounded `MatchQueue`, `MatchmakingService`, LINQ `LeaderboardService`
- [x] **Infrastructure Layer (`ChessArena.Infrastructure`):** EF Core PostgreSQL/SQLite (`Entities`, `AppDbContext`, `MatchRepository` idempotent atomic Elo + unrated rules), `UciProtocol`, hardened Docker `UciDockerBotPlayer`, `PastedBotBuilder`
- [x] **API & Real-Time Layer (`ChessArena.Api`):** Minimal API REST endpoints, `AuthService`, SignalR `GameHub`, `ActiveMatchRegistry`, `MatchWorker`, `InviteExpiryWorker`, `GlobalExceptionHandler`, Serilog (**150/150 passing**)
- [x] **Frontend:** **Svelte 5 + `chessground`** live board, lobby, bot code editor, invite links, matchmaking, leaderboard (**16/16 passing**)
- [x] **Benchmarks:** Hardware vs. microcoded `PEXT`, Naive vs. Bitboard MoveGen, `lock+Queue` vs. `Channel` under load
