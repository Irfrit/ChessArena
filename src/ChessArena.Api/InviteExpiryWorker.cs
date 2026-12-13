using ChessArena.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ChessArena.Api;

// Cancels friendly invites nobody claimed within 10 minutes (matches the matchmaking TTL).
public sealed class InviteExpiryWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<InviteExpiryWorker> logger
) : BackgroundService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    // One sweep: abort stale WaitingForOpponent matches. Returns how many were expired.
    // (Public and DB-taking so tests can call it directly without the timer loop.)
    public async Task<int> ExpireStaleInvitesAsync(AppDbContext db, CancellationToken ct = default)
    {
        var cutoff = DateTimeOffset.UtcNow - Lifetime;
        // SQLite cannot translate DateTimeOffset comparisons in WHERE, so filter CreatedAt in memory.
        var waiting = await db
            .Matches.Where(m => m.State == MatchLifecycleState.WaitingForOpponent)
            .ToListAsync(ct);
        var stale = waiting.Where(m => m.CreatedAt < cutoff).ToList();

        if (stale.Count == 0)
            return 0;

        foreach (var match in stale)
            match.State = MatchLifecycleState.Aborted;
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Expired {Count} stale invite match(es).", stale.Count);
        return stale.Count;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await ExpireStaleInvitesAsync(db, stoppingToken);
        }
    }
}
