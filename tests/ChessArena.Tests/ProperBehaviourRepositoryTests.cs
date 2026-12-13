namespace ChessArena.Tests;

using ChessArena.Application;
using ChessArena.Domain;
using ChessArena.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Desired-behaviour specification for Elo completion: completing a match must be
// idempotent — applying it twice must change ratings exactly once.
public class ProperBehaviourRepositoryTests
{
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
    public async Task CompleteMatch_Twice_AppliesEloOnlyOnce()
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
            State = MatchLifecycleState.Queued,
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync();

        var repo = new MatchRepository(db);
        await repo.CompleteMatchAndUpdateEloAsync(match.Id, GameStatus.WhiteWinsByCheckmate);
        await repo.CompleteMatchAndUpdateEloAsync(match.Id, GameStatus.WhiteWinsByCheckmate);

        var ratings = await db
            .PlayerRatings.AsNoTracking()
            .OrderByDescending(r => r.Elo)
            .ToListAsync();
        Assert.Equal(1516, ratings[0].Elo); // 1500v1500 win = +16, applied once
        Assert.Equal(1484, ratings[1].Elo);
        Assert.Equal(1, ratings[0].Wins);
        Assert.Equal(1, ratings[1].Losses);
    }

    [Fact]
    public async Task BotVsHumanMatch_DoesNotChangeElo()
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
            IsRanked = true,
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync();

        var repo = new MatchRepository(db);
        await repo.CompleteMatchAndUpdateEloAsync(match.Id, GameStatus.WhiteWinsByCheckmate);

        var ratings = await db.PlayerRatings.AsNoTracking().ToListAsync();
        Assert.All(ratings, r => Assert.Equal(1500, r.Elo));
        Assert.All(ratings, r => Assert.Equal(0, r.Wins + r.Draws + r.Losses));
    }
}
