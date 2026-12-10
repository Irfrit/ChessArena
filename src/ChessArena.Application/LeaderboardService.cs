namespace ChessArena.Application;

public sealed record PlayerRatingSnapshot(
    Guid PlayerId,
    string Name,
    bool IsBot,
    TimeControlCategory Category,
    int Elo,
    int Wins,
    int Draws,
    int Losses
)
{
    public int GamesPlayed => Wins + Draws + Losses;
    public double WinRate => GamesPlayed == 0.0 ? 0.0 : (double)Wins / GamesPlayed;
}

public sealed record LeaderboardEntry(
    int Rank,
    Guid PlayerId,
    string Name,
    bool IsBot,
    int Elo,
    int GamesPlayed,
    double WinRate
);

public sealed record CategorySummary(
    TimeControlCategory Category,
    int ActivePlayers,
    double AverageElo,
    int TopElo
);

public static class LeaderboardService
{
    public static IReadOnlyList<LeaderboardEntry> GetTopPlayers(
        IEnumerable<PlayerRatingSnapshot> ratings,
        TimeControlCategory category,
        int top = 10,
        bool? botsOnly = null
    )
    {
        return ratings
            .Where(r =>
                r.Category == category
                && r.GamesPlayed > 0
                && (botsOnly is null || r.IsBot == botsOnly)
            )
            .OrderByDescending(r => r.Elo)
            .ThenByDescending(r => r.Wins)
            .Take(top)
            .Select(
                (r, i) =>
                    new LeaderboardEntry(
                        i + 1,
                        r.PlayerId,
                        r.Name,
                        r.IsBot,
                        r.Elo,
                        r.GamesPlayed,
                        r.WinRate
                    )
            )
            .ToList();
    }

    public static IReadOnlyList<CategorySummary> GetCategorySummaries(
        IEnumerable<PlayerRatingSnapshot> ratings
    )
    {
        return ratings
            .Where(r => r.GamesPlayed > 0)
            .GroupBy(r => r.Category)
            .Select(g => new CategorySummary(
                g.Key,
                g.Count(),
                Math.Round(g.Average(x => x.Elo), 1),
                g.Max(x => x.Elo)
            ))
            .OrderBy(s => s.Category)
            .ToList();
    }
}
