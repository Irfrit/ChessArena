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

            var session = new GameSession(white, black, job.TimeControl, id: job.MatchId);
            string group = job.MatchId.ToString();

            session.MovePlayed += e =>
                _ = hubContext
                    .Clients.Group(group)
                    .SendAsync(
                        "MovePlayed",
                        new
                        {
                            e.GameId,
                            Uci = UciProtocol.ToUci(e.Move),
                            Side = e.Side.ToString(),
                            e.WhiteRemaining,
                            e.BlackRemaining,
                            e.Ply,
                            Fen = session.Board.ToFen(),
                        },
                        ct
                    );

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
            if (white is IAsyncDisposable w)
                await w.DisposeAsync();
            if (black is IAsyncDisposable b)
                await b.DisposeAsync();
            _slots.Release();
        }
    }
}
