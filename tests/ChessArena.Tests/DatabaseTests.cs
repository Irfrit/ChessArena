namespace ChessArena.Tests;

using ChessArena.Application;
using ChessArena.Domain;
using ChessArena.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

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
        };
        var bot = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "StockBot",
            Isbot = true,
            DockerImageTag = "bot:v1",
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

        // 3. LeaderboardService ranks Alice #1 (1516) and StockBot #2 (1484)
        var snapshots = await repo.GetRatingSnapshotsAsync();
        var top = LeaderboardService.GetTopPlayers(snapshots, TimeControlCategory.Blitz);
        Assert.Equal(2, top.Count);
        Assert.Equal("Alice", top[0].Name);
        Assert.Equal(1516, top[0].Elo);
        Assert.Equal("StockBot", top[1].Name);
        Assert.Equal(1484, top[1].Elo);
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
}
