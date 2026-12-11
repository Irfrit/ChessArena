using ChessArena.Api;
using ChessArena.Application;
using ChessArena.Domain;
using ChessArena.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// 1. Structured logging (Serilog)
builder.Host.UseSerilog(
    (ctx, cfg) => cfg.WriteTo.Console().ReadFrom.Configuration(ctx.Configuration)
);

// 2. Database: PostgreSQL if configured, otherwise local SQLite file (zero-setup dev)
string? pgConn = builder.Configuration.GetConnectionString("Postgres");
builder.Services.AddDbContext<AppDbContext>(opt =>
{
    if (!string.IsNullOrWhiteSpace(pgConn))
        opt.UseNpgsql(pgConn);
    else
        opt.UseSqlite("Data Source=chessarena.db");
});

// 3. DI registrations (Singleton queue/factories, Scoped repository, Hosted MatchWorker)
builder.Services.AddSingleton<IMatchQueue>(_ => new MatchQueue(256));
builder.Services.AddSingleton<IUciBotFactory, DockerUciBotFactory>();
builder.Services.AddSingleton<IMoveProviderFactory, MoveProviderFactory>();
builder.Services.AddScoped<MatchRepository>();
builder.Services.AddHostedService<MatchWorker>();

// 4. SignalR, Global Exception Handling & CORS (for Svelte 5 dev server)
builder.Services.AddSignalR();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddCors(opt =>
    opt.AddDefaultPolicy(p =>
        p.WithOrigins("http://localhost:5173").AllowAnyHeader().AllowAnyMethod().AllowCredentials()
    )
);

var app = builder.Build();

app.UseExceptionHandler();
app.UseCors();

// Ensure DB tables exist on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
}

// 5. Minimal API Endpoints
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost(
    "/api/players",
    async (CreatePlayerRequest req, AppDbContext db, CancellationToken ct) =>
    {
        if (string.IsNullOrWhiteSpace(req.Name))
            throw new ArgumentException("Player name is required.");

        var player = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = req.Name.Trim(),
            Isbot = req.IsBot,
            DockerImageTag = req.DockerImageTag,
        };

        db.Players.Add(player);
        foreach (TimeControlCategory cat in Enum.GetValues<TimeControlCategory>())
            db.PlayerRatings.Add(
                new PlayerRatingEntity
                {
                    Id = Guid.NewGuid(),
                    PlayerId = player.Id,
                    Category = cat,
                    Elo = 1200,
                }
            );

        await db.SaveChangesAsync(ct);
        return Results.Created(
            $"/api/players/{player.Id}",
            new
            {
                player.Id,
                player.Name,
                player.Isbot,
                player.DockerImageTag,
            }
        );
    }
);

app.MapGet(
    "/api/players",
    async (AppDbContext db, CancellationToken ct) =>
        await db
            .Players.AsNoTracking()
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Isbot,
                p.DockerImageTag,
            })
            .ToListAsync(ct)
);

app.MapPost(
    "/api/matches",
    async (CreateMatchRequest req, AppDbContext db, IMatchQueue queue, CancellationToken ct) =>
    {
        if (req.InitialSeconds <= 0 || req.IncrementSeconds < 0)
            throw new ArgumentException("Invalid time control.");

        var tc = new TimeControl(
            TimeSpan.FromSeconds(req.InitialSeconds),
            TimeSpan.FromSeconds(req.IncrementSeconds)
        );
        var match = new MatchEntity
        {
            Id = Guid.NewGuid(),
            WhitePlayerId = req.WhitePlayerId,
            BlackPlayerId = req.BlackPlayerId,
            Category = tc.Category,
            InitialSecond = req.InitialSeconds,
            IncrementSeconds = req.IncrementSeconds,
            State = MatchLifecycleState.Queued,
        };

        db.Matches.Add(match);
        await db.SaveChangesAsync(ct);

        var job = new MatchJob(
            match.Id,
            req.WhitePlayerId,
            req.BlackPlayerId,
            req.White ?? new PlayerSpec(PlayerKind.BuiltInEngine, MaxDepth: 4),
            req.Black ?? new PlayerSpec(PlayerKind.BuiltInEngine, MaxDepth: 4),
            tc
        );
        await queue.EnqueueAsync(job, ct);

        return Results.Accepted(
            $"/api/matches/{match.Id}",
            new
            {
                match.Id,
                match.State,
                Category = tc.Category.ToString(),
            }
        );
    }
);

app.MapGet(
    "/api/matches/{id:guid}",
    async (Guid id, AppDbContext db, CancellationToken ct) =>
    {
        var match =
            await db
                .Matches.AsNoTracking()
                .Include(m => m.Moves)
                .FirstOrDefaultAsync(m => m.Id == id, ct)
            ?? throw new KeyNotFoundException($"Match {id} not found.");

        return Results.Ok(
            new
            {
                match.Id,
                State = match.State.ToString(),
                Outcome = match.Outcome.ToString(),
                Category = match.Category.ToString(),
                Moves = match
                    .Moves.OrderBy(m => m.Ply)
                    .Select(m => UciProtocol.ToUci(new Move(m.RawMove)))
                    .ToList(),
            }
        );
    }
);

app.MapGet(
    "/api/leaderboard/{category}",
    async (
        TimeControlCategory category,
        int? top,
        bool? botsOnly,
        MatchRepository repo,
        CancellationToken ct
    ) =>
    {
        var snapshots = await repo.GetRatingSnapshotsAsync(ct);
        return Results.Ok(
            LeaderboardService.GetTopPlayers(snapshots, category, top ?? 10, botsOnly)
        );
    }
);

app.MapHub<GameHub>("/hubs/game");

app.Run();

public sealed record CreatePlayerRequest(
    string Name,
    bool IsBot = false,
    string? DockerImageTag = null
);

public sealed record CreateMatchRequest(
    Guid WhitePlayerId,
    Guid BlackPlayerId,
    int InitialSeconds = 180,
    int IncrementSeconds = 2,
    PlayerSpec? White = null,
    PlayerSpec? Black = null
);
