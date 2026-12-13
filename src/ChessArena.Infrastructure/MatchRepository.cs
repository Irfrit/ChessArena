namespace ChessArena.Infrastructure;

using ChessArena.Application;
using ChessArena.Domain;
using Microsoft.EntityFrameworkCore;

public sealed class MatchRepository(AppDbContext db)
{
    // Crash recovery on startup: pull any unfinished match along with moves already saved.
    public Task<List<MatchEntity>> GetUnfinishedMatchesAsync(CancellationToken ct = default)
    {
        return db
            .Matches.Include(m => m.Moves)
            .Where(m =>
                m.State == MatchLifecycleState.Queued || m.State == MatchLifecycleState.InProgress
            )
            .ToListAsync(ct);
    }

    // Read-only projection for the LINQ leaderboard -- AsNoTracking skips change-tracker overhead.
    public Task<List<PlayerRatingSnapshot>> GetRatingSnapshotsAsync(CancellationToken ct = default)
    {
        return db
            .PlayerRatings.AsNoTracking()
            .Select(r => new PlayerRatingSnapshot(
                r.PlayerId,
                r.Player.Name,
                r.Player.Isbot,
                r.Category,
                r.Elo,
                r.Wins,
                r.Draws,
                r.Losses
            ))
            .ToListAsync(ct);
    }

    public async Task CompleteMatchAndUpdateEloAsync(
        Guid matchId,
        GameStatus outcome,
        CancellationToken ct = default
    )
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var match =
            await db.Matches.FirstOrDefaultAsync(m => m.Id == matchId, ct)
            ?? throw new KeyNotFoundException($"Match with id {matchId} not found.");

        if (match.State == MatchLifecycleState.Completed)
            return; // already completed, nothing to do

        match.State = MatchLifecycleState.Completed;

        match.Outcome = outcome;

        match.CompletedAt = DateTime.UtcNow;

        // Guest games are unrated: if either side is a guest (not a bot, no password), nothing to update.
        var sides = await db
            .Players.AsNoTracking()
            .Where(p => p.Id == match.WhitePlayerId || p.Id == match.BlackPlayerId)
            .Select(p => new { p.Isbot, p.PasswordHash })
            .ToListAsync(ct);

        bool involvesGuest = sides.Any(p => !p.Isbot && p.PasswordHash is null);

        bool mixedtypes = sides.Any(p => p.Isbot) && sides.Any(p => !p.Isbot);
        if (!match.IsRanked || involvesGuest || mixedtypes)
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return;
        }

        // Sort by PlayerId so two concurrent matches updating the same pair never deadlock.
        var ratings = await db
            .PlayerRatings.Where(r =>
                (r.PlayerId == match.WhitePlayerId || r.PlayerId == match.BlackPlayerId)
                && r.Category == match.Category
            )
            .OrderBy(r => r.PlayerId)
            .ToListAsync(ct);

        var whiteRating =
            ratings.FirstOrDefault(r => r.PlayerId == match.WhitePlayerId)
            ?? throw new KeyNotFoundException(
                $"White player rating not found for match {matchId}."
            );
        var blackRating =
            ratings.FirstOrDefault(r => r.PlayerId == match.BlackPlayerId)
            ?? throw new KeyNotFoundException(
                $"Black player rating not found for match {matchId}."
            );
        double whiteScore = outcome switch
        {
            GameStatus.WhiteWinsByCheckmate
            or GameStatus.WhiteWinsByTimeout
            or GameStatus.WhiteWinsByResignation
            or GameStatus.WhiteWinsByIllegalMove => 1.0,
            GameStatus.BlackWinsByCheckmate
            or GameStatus.BlackWinsByTimeout
            or GameStatus.BlackWinsByResignation
            or GameStatus.BlackWinsByIllegalMove => 0.0,
            _ => 0.5,
        };

        var (newWhite, newBlack) = EloCalculator.Calculate(
            whiteRating.Elo,
            blackRating.Elo,
            whiteScore
        );
        whiteRating.Elo = newWhite;
        blackRating.Elo = newBlack;

        if (whiteScore == 1.0)
        {
            whiteRating.Wins++;
            blackRating.Losses++;
        }
        else if (whiteScore == 0.0)
        {
            blackRating.Wins++;
            whiteRating.Losses++;
        }
        else
        {
            whiteRating.Draws++;
            blackRating.Draws++;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
