namespace ChessArena.Tests;

using ChessArena.Application;
using ChessArena.Domain;
using ChessArena.Infrastructure;
using System.Runtime.CompilerServices;
using ChessArena.Api;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

public class DatabaseTests
{
    private static async Task<(SqliteConnection Conn, AppDbContext db)> CreateInMemoryDatabase()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        await conn.OpenAsync();

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;

        var dbContext = new AppDbContext(options);
        await dbContext.Database.EnsureCreatedAsync();

        return (conn, dbContext);
    }

    private static async Task<(SqliteConnection Conn, AppDbContext Db)> CreateInMemoryDbAsync()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        await conn.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return (conn, db);
    }

    [Fact]
    public async Task MatchLifecycle_CrashRecover_EloTransatcion_AndLeaderboard_WorkEndtoEnd()
    {
        var (conn, db) = await CreateInMemoryDbAsync();
        await using var _c = conn;
        await using var _d = db;

        var alice = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "Alice",
            Isbot = false,
            PasswordHash = "test-hash",
        };
        // Human opponent: bot-vs-human games are unrated by policy, so the Elo
        // happy path must use two accounts to exercise rating updates.
        var bot = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "Bob",
            Isbot = false,
            PasswordHash = "test-hash",
        };

        db.Players.AddRange(alice, bot);
        db.PlayerRatings.AddRange(
            new PlayerRatingEntity
            {
                Id = Guid.NewGuid(),
                PlayerId = alice.Id,
                Category = TimeControlCategory.Blitz,
                Elo = 1500,
            },
            new PlayerRatingEntity
            {
                Id = Guid.NewGuid(),
                PlayerId = bot.Id,
                Category = TimeControlCategory.Blitz,
                Elo = 1500,
            }
        );

        var match = new MatchEntity
        {
            Id = Guid.NewGuid(),
            WhitePlayerId = alice.Id,
            BlackPlayerId = bot.Id,
            Category = TimeControlCategory.Blitz,
            InitialSecond = 180,
            IncrementSeconds = 2,
            State = MatchLifecycleState.Queued,
            Moves =
            [
                new MoveEntity
                {
                    Ply = 1,
                    RawMove = new Move(
                        (int)Square.E2,
                        (int)Square.E4,
                        MoveFlags.DoublePawnPush
                    ).Raw,
                },
                new MoveEntity
                {
                    Ply = 2,
                    RawMove = new Move(
                        (int)Square.E7,
                        (int)Square.E5,
                        MoveFlags.DoublePawnPush
                    ).Raw,
                },
            ],
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync();

        var repo = new MatchRepository(db);

        // 1. Crash recovery: Load match wit hits presisetd mvoes
        var unfinishedMatch = await repo.GetUnfinishedMatchesAsync();
        Assert.Single(unfinishedMatch);
        Assert.Equal(2, unfinishedMatch[0].Moves.Count);

        // 2. complete match and update elo atomically
        //
        await repo.CompleteMatchAndUpdateEloAsync(match.Id, GameStatus.WhiteWinsByCheckmate);

        Assert.Empty(await repo.GetUnfinishedMatchesAsync());

        // 3. LeaderboardService ranks Alice #1 (1516) and Bob #2 (1484)
        var snapshots = await repo.GetRatingSnapshotsAsync();
        var top = LeaderboardService.GetTopPlayers(snapshots, TimeControlCategory.Blitz);
        Assert.Equal(2, top.Count);
        Assert.Equal("Alice", top[0].Name);
        Assert.Equal(1516, top[0].Elo);
        Assert.Equal("Bob", top[1].Name);
        Assert.Equal(1484, top[1].Elo);
    }

    [Fact]
    public async Task GuestMatch_CompletesWithoutChangingElo()
    {
        var (conn, db) = await CreateInMemoryDbAsync();
        await using var _c = conn;
        await using var _d = db;

        var alice = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "Alice",
            Isbot = false,
            PasswordHash = "test-hash",
        };
        // Guests have no password and (by design) no rating rows at all.
        var guest = new PlayerEntity { Id = Guid.NewGuid(), Name = "Guest-12345", Isbot = false };
        db.Players.AddRange(alice, guest);
        db.PlayerRatings.Add(
            new PlayerRatingEntity
            {
                Id = Guid.NewGuid(),
                PlayerId = alice.Id,
                Category = TimeControlCategory.Blitz,
                Elo = 1500,
            }
        );
        var match = new MatchEntity
        {
            Id = Guid.NewGuid(),
            WhitePlayerId = alice.Id,
            BlackPlayerId = guest.Id,
            Category = TimeControlCategory.Blitz,
            InitialSecond = 180,
            IncrementSeconds = 2,
            State = MatchLifecycleState.InProgress,
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync();

        var repo = new MatchRepository(db);
        await repo.CompleteMatchAndUpdateEloAsync(match.Id, GameStatus.WhiteWinsByCheckmate);

        var rating = await db.PlayerRatings.AsNoTracking().SingleAsync();
        Assert.Equal(1500, rating.Elo);
        Assert.Equal(0, rating.Wins + rating.Draws + rating.Losses);
        Assert.Equal(
            MatchLifecycleState.Completed,
            (await db.Matches.AsNoTracking().SingleAsync()).State
        );
    }

    [Fact]
    public async Task UnrankedMatch_CompletesWithoutChangingElo()
    {
        var (conn, db) = await CreateInMemoryDbAsync();
        await using var _c = conn;
        await using var _d = db;

        var alice = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "Alice",
            Isbot = false,
            PasswordHash = "test-hash",
        };
        var bob = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "Bob",
            Isbot = false,
            PasswordHash = "test-hash",
        };
        db.Players.AddRange(alice, bob);
        db.PlayerRatings.AddRange(
            new PlayerRatingEntity
            {
                Id = Guid.NewGuid(),
                PlayerId = alice.Id,
                Category = TimeControlCategory.Blitz,
                Elo = 1500,
            },
            new PlayerRatingEntity
            {
                Id = Guid.NewGuid(),
                PlayerId = bob.Id,
                Category = TimeControlCategory.Blitz,
                Elo = 1500,
            }
        );
        var match = new MatchEntity
        {
            Id = Guid.NewGuid(),
            WhitePlayerId = alice.Id,
            BlackPlayerId = bob.Id,
            Category = TimeControlCategory.Blitz,
            InitialSecond = 180,
            IncrementSeconds = 2,
            State = MatchLifecycleState.InProgress,
            IsRanked = false,
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync();

        var repo = new MatchRepository(db);
        await repo.CompleteMatchAndUpdateEloAsync(match.Id, GameStatus.BlackWinsByCheckmate);

        var ratings = await db.PlayerRatings.AsNoTracking().ToListAsync();
        Assert.All(ratings, r => Assert.Equal(1500, r.Elo));
        Assert.All(ratings, r => Assert.Equal(0, r.Wins + r.Draws + r.Losses));
        Assert.Equal(
            MatchLifecycleState.Completed,
            (await db.Matches.AsNoTracking().SingleAsync()).State
        );
    }

    [Fact]
    public async Task UniqueIndex_PreventsDuplicateRatingPerPlayerAndCategory()
    {
        var (conn, db) = await CreateInMemoryDbAsync();
        await using var _c = conn;
        await using var _d = db;

        var player = new PlayerEntity { Id = Guid.NewGuid(), Name = "Alice" };
        db.Players.Add(player);
        db.PlayerRatings.Add(
            new PlayerRatingEntity
            {
                Id = Guid.NewGuid(),
                PlayerId = player.Id,
                Category = TimeControlCategory.Blitz,
            }
        );
        await db.SaveChangesAsync();

        db.PlayerRatings.Add(
            new PlayerRatingEntity
            {
                Id = Guid.NewGuid(),
                PlayerId = player.Id,
                Category = TimeControlCategory.Blitz,
            }
        );
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    private sealed class CapturingQueue : IMatchQueue
    {
        public TaskCompletionSource<MatchJob> Next { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public ValueTask EnqueueAsync(MatchJob job, CancellationToken ct = default)
        {
            Next.TrySetResult(job);
            return ValueTask.CompletedTask;
        }

        public async IAsyncEnumerable<MatchJob> ReadAllAsync(
            [EnumeratorCancellation] CancellationToken ct = default
        )
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class UnusedProviderFactory : IMoveProviderFactory
    {
        public IMoveProvider Create(PlayerSpec spec) => throw new NotSupportedException();

        public void Release(IMoveProvider provider) { }
    }

    [Fact]
    public async Task MatchWorker_StartupRecovery_EnqueuesUnfinishedMatchWithMoves()
    {
        await using var conn = new SqliteConnection("DataSource=:memory:");
        await conn.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        await using (var seed = new AppDbContext(options))
        {
            await seed.Database.EnsureCreatedAsync();
            var human = new PlayerEntity
            {
                Id = Guid.NewGuid(),
                Name = "RecoverHuman",
                Isbot = false,
                PasswordHash = "hash",
            };
            var bot = new PlayerEntity
            {
                Id = Guid.NewGuid(),
                Name = "RecoverBot",
                Isbot = true,
                DockerImageTag = "recover-bot:latest",
            };
            var match = new MatchEntity
            {
                Id = Guid.NewGuid(),
                WhitePlayerId = human.Id,
                BlackPlayerId = bot.Id,
                Category = TimeControlCategory.Rapid,
                InitialSecond = 180,
                IncrementSeconds = 2,
                State = MatchLifecycleState.InProgress,
                Moves =
                [
                    new MoveEntity
                    {
                        Ply = 1,
                        RawMove = new Move((int)Square.E2, (int)Square.E4, MoveFlags.DoublePawnPush).Raw,
                    },
                    new MoveEntity
                    {
                        Ply = 2,
                        RawMove = new Move((int)Square.E7, (int)Square.E5, MoveFlags.DoublePawnPush).Raw,
                    },
                ],
            };
            seed.Players.AddRange(human, bot);
            seed.Matches.Add(match);
            await seed.SaveChangesAsync();

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSignalR();
            services.AddDbContext<AppDbContext>(o => o.UseSqlite(conn));
            services.AddScoped<MatchRepository>();
            await using var provider = services.BuildServiceProvider();

            var queue = new CapturingQueue();
            var worker = new MatchWorker(
                queue,
                new UnusedProviderFactory(),
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<IHubContext<GameHub>>(),
                new ActiveMatchRegistry(),
                NullLogger<MatchWorker>.Instance
            );
            await worker.StartAsync(CancellationToken.None);
            MatchJob job = await queue.Next.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await worker.StopAsync(CancellationToken.None);

            Assert.Equal(match.Id, job.MatchId);
            Assert.Equal(PlayerKind.Human, job.White.Kind);
            Assert.Equal(PlayerKind.DockerBot, job.Black.Kind);
            Assert.Equal("recover-bot:latest", job.Black.DockerImageTag);
            Assert.Equal(TimeSpan.FromSeconds(180), job.TimeControl.InitialTime);
            Assert.Equal(TimeSpan.FromSeconds(2), job.TimeControl.Increment);
            Assert.NotNull(job.PriorMoves);
            Assert.Equal(2, job.PriorMoves!.Count);
            Assert.Equal((int)Square.E2, job.PriorMoves[0].From);
            Assert.Equal((int)Square.E4, job.PriorMoves[0].To);
            Assert.Equal((int)Square.E5, job.PriorMoves[1].To);
        }
    }
    [Fact]
    public async Task GuestCleanup_DeletesOnlyStaleUnreferencedGuests()
    {
        var (conn, db) = await CreateInMemoryDbAsync();
        await using var _c = conn;
        await using var _d = db;

        var staleTime = DateTimeOffset.UtcNow.AddHours(-30);
        var staleOrphan = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "Guest-Orphan",
            CreatedAt = staleTime,
        };
        var staleReferenced = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "Guest-InMatch",
            CreatedAt = staleTime,
        };
        var freshOrphan = new PlayerEntity { Id = Guid.NewGuid(), Name = "Guest-Fresh" };
        var account = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "OldAccount",
            PasswordHash = "hash",
            CreatedAt = staleTime,
        };
        var bot = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "OldBot",
            Isbot = true,
            CreatedAt = staleTime,
        };
        db.Players.AddRange(staleOrphan, staleReferenced, freshOrphan, account, bot);
        db.Matches.Add(
            new MatchEntity
            {
                Id = Guid.NewGuid(),
                WhitePlayerId = account.Id,
                BlackPlayerId = staleReferenced.Id,
                Category = TimeControlCategory.Blitz,
                InitialSecond = 180,
                IncrementSeconds = 2,
                State = MatchLifecycleState.Completed,
                Moves = [],
            }
        );
        await db.SaveChangesAsync();

        int removed = await GuestCleanupWorker.DeleteUnreferencedGuestsAsync(db);

        Assert.Equal(1, removed);
        Assert.False(await db.Players.AnyAsync(p => p.Id == staleOrphan.Id));
        Assert.True(await db.Players.AnyAsync(p => p.Id == staleReferenced.Id));
        Assert.True(await db.Players.AnyAsync(p => p.Id == freshOrphan.Id));
        Assert.True(await db.Players.AnyAsync(p => p.Id == account.Id));
        Assert.True(await db.Players.AnyAsync(p => p.Id == bot.Id));
    }
}
