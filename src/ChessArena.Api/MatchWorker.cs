using ChessArena.Application;
using ChessArena.Domain;
using ChessArena.Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ChessArena.Api;

// Background consumer pulling MatchJobs off MatchQueue.
// SemaphoreSlim caps concurrent games at 4 so bot containers can't starve the host CPU/RAM.
public sealed class MatchWorker(
    IMatchQueue queue,
    IMoveProviderFactory providerFactory,
    IServiceScopeFactory scopeFactory,
    IHubContext<GameHub> hubContext,
    ActiveMatchRegistry registry,
    ILogger<MatchWorker> logger
) : BackgroundService
{
    private readonly SemaphoreSlim _slots = new(4, 4);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Task recovery = RecoverUnfinishedMatchesAsync(stoppingToken);
        await foreach (MatchJob job in queue.ReadAllAsync(stoppingToken))
        {
            await _slots.WaitAsync(stoppingToken);
            _ = RunMatchAsync(job, stoppingToken);
        }
        await recovery;
    }

    private async Task RecoverUnfinishedMatchesAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var repo = scope.ServiceProvider.GetRequiredService<MatchRepository>();
            var matches = await repo.GetUnfinishedMatchesAsync(ct);
            foreach (MatchEntity match in matches)
            {
                var players = await db
                    .Players.AsNoTracking()
                    .Where(p => p.Id == match.WhitePlayerId || p.Id == match.BlackPlayerId)
                    .ToDictionaryAsync(p => p.Id, ct);
                if (
                    !players.TryGetValue(match.WhitePlayerId, out var whitePlayer)
                    || !players.TryGetValue(match.BlackPlayerId, out var blackPlayer)
                )
                {
                    logger.LogWarning("Cannot recover match {MatchId}: player missing.", match.Id);
                    continue;
                }

                // shortcut: recovered clocks restart at initial time because remaining time is not persisted.
                await queue.EnqueueAsync(
                    new MatchJob(
                        match.Id,
                        match.WhitePlayerId,
                        match.BlackPlayerId,
                        RecoveredSpec(whitePlayer),
                        RecoveredSpec(blackPlayer),
                        new TimeControl(
                            TimeSpan.FromSeconds(match.InitialSecond),
                            TimeSpan.FromSeconds(match.IncrementSeconds)
                        ),
                        match.Moves.OrderBy(m => m.Ply).Select(m => new Move(m.RawMove)).ToList()
                    ),
                    ct
                );
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown during recovery: the next startup tries again.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Match recovery failed.");
        }
    }

    private static PlayerSpec RecoveredSpec(PlayerEntity player)
    {
        if (!player.Isbot)
            return new PlayerSpec(PlayerKind.Human);
        if (!string.IsNullOrWhiteSpace(player.DockerImageTag))
            return new PlayerSpec(PlayerKind.DockerBot, player.DockerImageTag, MaxDepth: 4);
        return new PlayerSpec(PlayerKind.BuiltInEngine, MaxDepth: 4);
    }

    private async Task RunMatchAsync(MatchJob job, CancellationToken ct)
    {
        IMoveProvider? white = null;
        IMoveProvider? black = null;
        try
        {
            // MatchWorker is a Singleton while AppDbContext is Scoped, so each match gets its own DI scope.
            using var scope = scopeFactory.CreateScope();

            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var repo = scope.ServiceProvider.GetRequiredService<MatchRepository>();

            var match = await db.Matches.FirstOrDefaultAsync(m => m.Id == job.MatchId, ct);
            if (match is not null)
            {
                match.State = MatchLifecycleState.InProgress;
                await db.SaveChangesAsync(ct);
            }
            white = providerFactory.Create(job.White);
            black = providerFactory.Create(job.Black);

            var players = await db
                .Players.AsNoTracking()
                .Where(p => p.Id == job.WhitePlayerId || p.Id == job.BlackPlayerId)
                .ToDictionaryAsync(p => p.Id, p => p.Name, ct);

            var session = new GameSession(
                white,
                black,
                job.TimeControl,
                id: job.MatchId,
                priorMoves: job.PriorMoves
            );
            var active = new ActiveMatch(
                job.MatchId,
                job.WhitePlayerId,
                job.BlackPlayerId,
                players.GetValueOrDefault(job.WhitePlayerId, "White"),
                players.GetValueOrDefault(job.BlackPlayerId, "Black"),
                session,
                white as HumanMoveProvider,
                black as HumanMoveProvider
            );
            active.RefreshSnapshot(); // initial cache, built before the session starts mutating
            string group = job.MatchId.ToString();

            // Handshake released: rebroadcast a fresh snapshot so clients rebase
            // their clocks to the true turn start (not registration time).
            session.Started += () =>
            {
                lock (active.Session.BoardLock)
                    active.RefreshSnapshot();
                _ = hubContext
                    .Clients.Group(group)
                    .SendAsync("MatchState", active.GetCachedSnapshot(), ct);
            };

            session.TakenBack += async () =>
            {
                await db
                    .Moves.Where(m => m.MatchId == job.MatchId && m.Ply > session.Moves.Count)
                    .ExecuteDeleteAsync(ct);
                lock (active.Session.BoardLock)
                    active.RefreshSnapshot();
                _ = hubContext
                    .Clients.Group(group)
                    .SendAsync("MatchState", active.GetCachedSnapshot(), ct);
            };

            session.MovePlayed += async e =>
            {
                db.Moves.Add(
                    new MoveEntity
                    {
                        MatchId = job.MatchId,
                        Ply = e.Ply,
                        RawMove = e.Move.Raw,
                    }
                );
                await db.SaveChangesAsync(ct);

                MovePlayedPayload payload;
                lock (active.Session.BoardLock)
                {
                    active.RefreshSnapshot();
                    payload = active.BuildMovePlayed(e);
                }
                _ = hubContext.Clients.Group(group).SendAsync("MovePlayed", payload, ct);
            };

            registry.TryAdd(active);
            GameStatus outcome = await session.RunAsync(ct);

            await repo.CompleteMatchAndUpdateEloAsync(job.MatchId, outcome, ct);
            await hubContext
                .Clients.Group(group)
                .SendAsync("GameEnded", new GameEndedPayload(job.MatchId, outcome.ToString()), ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Match {MatchId} failed.", job.MatchId);
        }
        finally
        {
            registry.TryRemove(job.MatchId);
            if (white is not null)
                providerFactory.Release(white);
            if (black is not null)
                providerFactory.Release(black);
            if (white is IAsyncDisposable w)
                await w.DisposeAsync();
            if (black is IAsyncDisposable b)
                await b.DisposeAsync();
            _slots.Release();
        }
    }
}
