namespace ChessArena.Tests;

using ChessArena.Api;
using ChessArena.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

public class InviteExpiryTests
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

    private static MatchEntity WaitingInvite(DateTimeOffset createdAt) =>
        new()
        {
            Id = Guid.NewGuid(),
            WhitePlayerId = Guid.NewGuid(),
            BlackPlayerId = Guid.NewGuid(),
            Category = ChessArena.Application.TimeControlCategory.Blitz,
            InitialSecond = 180,
            IncrementSeconds = 2,
            State = MatchLifecycleState.WaitingForOpponent,
            IsRanked = false,
            CreatedAt = createdAt,
        };

    [Fact]
    public async Task ExpireStaleInvites_AbortsOnlyStaleWaitingMatches()
    {
        var (conn, db) = await CreateInMemoryDbAsync();
        await using var _c = conn;
        await using var _d = db;

        var stale = WaitingInvite(DateTimeOffset.UtcNow.AddMinutes(-11));
        var fresh = WaitingInvite(DateTimeOffset.UtcNow.AddMinutes(-1));
        var staleButQueued = WaitingInvite(DateTimeOffset.UtcNow.AddMinutes(-30));
        staleButQueued.State = MatchLifecycleState.Queued;
        db.Matches.AddRange(stale, fresh, staleButQueued);
        await db.SaveChangesAsync();

        var worker = new InviteExpiryWorker(null!, NullLogger<InviteExpiryWorker>.Instance);
        int expired = await worker.ExpireStaleInvitesAsync(db);

        Assert.Equal(1, expired);
        var byId = await db.Matches.AsNoTracking().ToDictionaryAsync(m => m.Id);
        Assert.Equal(MatchLifecycleState.Aborted, byId[stale.Id].State);
        Assert.Equal(MatchLifecycleState.WaitingForOpponent, byId[fresh.Id].State);
        Assert.Equal(MatchLifecycleState.Queued, byId[staleButQueued.Id].State);
    }
}
