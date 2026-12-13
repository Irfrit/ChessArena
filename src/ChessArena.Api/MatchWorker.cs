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
        await foreach (MatchJob job in queue.ReadAllAsync(stoppingToken))
        {
            await _slots.WaitAsync(stoppingToken);
            _ = RunMatchAsync(job, stoppingToken);
        }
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

            var session = new GameSession(white, black, job.TimeControl, id: job.MatchId);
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
            registry.TryAdd(active);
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

            session.TakenBack += () =>
            {
                lock (active.Session.BoardLock)
                    active.RefreshSnapshot();
                _ = hubContext
                    .Clients.Group(group)
                    .SendAsync("MatchState", active.GetCachedSnapshot(), ct);
            };

            session.MovePlayed += e =>
            {
                object payload;
                lock (active.Session.BoardLock)
                {
                    active.RefreshSnapshot();
                    payload = new
                    {
                        e.GameId,
                        Uci = UciProtocol.ToUci(e.Move),
                        e.San,
                        Side = e.Side.ToString(),
                        SideToMove = session.Board.SideToMove.ToString(),
                        e.WhiteRemaining,
                        e.BlackRemaining,
                        e.Ply,
                        Fen = session.Board.ToFen(),
                        LegalDests = active.GetLegalDests(),
                        InCheck = active.GetCheckSquare() is not null,
                        CheckSquare = active.GetCheckSquare(),
                        DrawOfferBy = session.DrawOfferBy?.ToString(),
                        TakebackBy = session.TakebackBy?.ToString(),
                        ServerNowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    };
                }
                _ = hubContext.Clients.Group(group).SendAsync("MovePlayed", payload, ct);
            };

            GameStatus outcome = await session.RunAsync(ct);

            for (int i = 0; i < session.Moves.Count; i++)
                db.Moves.Add(
                    new MoveEntity
                    {
                        MatchId = job.MatchId,
                        Ply = i + 1,
                        RawMove = session.Moves[i].Raw,
                    }
                );
            await db.SaveChangesAsync(ct);

            await repo.CompleteMatchAndUpdateEloAsync(job.MatchId, outcome, ct);
            await hubContext
                .Clients.Group(group)
                .SendAsync("GameEnded", new { job.MatchId, Outcome = outcome.ToString() }, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Match {MatchId} failed.", job.MatchId);
        }
        finally
        {
            registry.TryRemove(job.MatchId);
            if (white is IAsyncDisposable w)
                await w.DisposeAsync();
            if (black is IAsyncDisposable b)
                await b.DisposeAsync();
            _slots.Release();
        }
    }
}
