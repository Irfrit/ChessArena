using ChessArena.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ChessArena.Api;

// Removes temporary guest identities that never took part in a match after 24 hours.
public sealed class GuestCleanupWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<GuestCleanupWorker> logger
) : BackgroundService
{
    public static readonly TimeSpan GuestRetention = TimeSpan.FromHours(24);

    // Deletes old guest players with no match references. Public and DB-taking for tests.
    public static async Task<int> DeleteUnreferencedGuestsAsync(
        AppDbContext db,
        CancellationToken ct = default
    )
    {
        var cutoff = DateTimeOffset.UtcNow - GuestRetention;
        // SQLite cannot translate DateTimeOffset comparisons in WHERE, so age-filter in memory.
        var guests = await db
            .Players.Where(p => !p.Isbot && p.PasswordHash == null)
            .ToListAsync(ct);
        var stale = guests.Where(p => p.CreatedAt < cutoff).ToList();
        if (stale.Count == 0)
            return 0;

        Guid[] staleIds = [.. stale.Select(p => p.Id)];
        var referenced = await db
            .Matches.Where(m =>
                staleIds.Contains(m.WhitePlayerId)
                || staleIds.Contains(m.BlackPlayerId)
                || (m.CreatorPlayerId != null && staleIds.Contains(m.CreatorPlayerId.Value))
            )
            .Select(m => new { m.WhitePlayerId, m.BlackPlayerId, m.CreatorPlayerId })
            .ToListAsync(ct);
        var referencedIds = referenced
            .SelectMany(r => new Guid?[] { r.WhitePlayerId, r.BlackPlayerId, r.CreatorPlayerId })
            .OfType<Guid>()
            .ToHashSet();
        var unreferenced = stale.Where(p => !referencedIds.Contains(p.Id)).ToList();
        if (unreferenced.Count == 0)
            return 0;

        Guid[] deleteIds = [.. unreferenced.Select(p => p.Id)];
        var ratings = await db
            .PlayerRatings.Where(r => deleteIds.Contains(r.PlayerId))
            .ToListAsync(ct);
        db.PlayerRatings.RemoveRange(ratings);
        db.Players.RemoveRange(unreferenced);
        await db.SaveChangesAsync(ct);
        return unreferenced.Count;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            int removed = await DeleteUnreferencedGuestsAsync(db, stoppingToken);
            if (removed > 0)
                logger.LogInformation("Deleted {Count} unreferenced guest player(s).", removed);
        }
    }
}
