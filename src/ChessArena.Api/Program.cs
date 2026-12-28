using ChessArena.Api;
using ChessArena.Application;
using ChessArena.Domain;
using ChessArena.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateSlimBuilder(args);

// 1. Structured logging (Serilog). Default Microsoft.AspNetCore to Warning before reading
// configuration so every request isn't logged twice, while still letting appsettings/env override it.
builder.Host.UseSerilog(
    (ctx, cfg) =>
        cfg
            .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.Console()
            .ReadFrom.Configuration(ctx.Configuration)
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

// 3. DI registrations (Singleton queue/factories/auth/registry, Scoped repository, Hosted MatchWorker)
builder.Services.AddSingleton<IMatchQueue>(_ => new MatchQueue(256));
builder.Services.AddSingleton<IUciBotFactory, DockerUciBotFactory>();
builder.Services.AddSingleton<IMoveProviderFactory, MoveProviderFactory>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<ActiveMatchRegistry>();
builder.Services.AddSingleton<PositionEvalService>();
builder.Services.AddScoped<MatchRepository>();
builder.Services.AddHostedService<MatchWorker>();
builder.Services.AddSingleton<MatchmakingService>();
builder.Services.AddHostedService<InviteExpiryWorker>();
builder.Services.AddHostedService<GuestCleanupWorker>();

// 4. JSON, SignalR, Global Exception Handling & CORS (for Svelte 5 dev server)
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default)
);
builder.Services
    .AddSignalR()
    .AddJsonProtocol(o =>
    {
        o.PayloadSerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
        // SignalR's options have no reflection resolver by default; keep one as a fallback.
        o.PayloadSerializerOptions.TypeInfoResolverChain.Add(
            new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
        );
    });
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddCors(opt =>
    opt.AddDefaultPolicy(p =>
        p.WithOrigins("http://localhost:5173", "http://127.0.0.1:5173", "http://10.2.0.2:5173")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()
    )
);

var app = builder.Build();

app.UseExceptionHandler();
app.UseCors();
// Build-time static asset manifest: precompressed variants and ETags, no per-request file probing.
app.MapStaticAssets();

// Ensure DB tables exist on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();

    // Seed the built-in engine as a permanent bot player so nobody has to register it by hand.
    if (!await db.Players.AnyAsync(p => p.Name == "Built-in Engine"))
    {
        var engine = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = "Built-in Engine",
            Isbot = true,
            Description = "ChessArena's built-in C# engine (bitboards, alpha-beta + quiescence).",
        };
        db.Players.Add(engine);
        foreach (TimeControlCategory cat in Enum.GetValues<TimeControlCategory>())
            db.PlayerRatings.Add(
                new PlayerRatingEntity
                {
                    Id = Guid.NewGuid(),
                    PlayerId = engine.Id,
                    Category = cat,
                    Elo = 1200,
                }
            );
        await db.SaveChangesAsync();
    }
}

// 5. Minimal API Endpoints
app.MapGet("/health", () => new HealthResponse("ok"));

// Auth: PBKDF2 password hashing + HMAC-SHA256 signed token
app.MapPost(
    "/api/auth/register",
    async (AuthRequest req, AppDbContext db, AuthService auth, CancellationToken ct) =>
    {
        if (
            string.IsNullOrWhiteSpace(req.Name)
            || string.IsNullOrWhiteSpace(req.Password)
            || req.Password.Length < 4
        )
            throw new ArgumentException("Username and password (min 4 chars) are required.");

        string trimmed = req.Name.Trim();
        if (trimmed.Contains('|'))
            throw new ArgumentException("Username cannot contain the '|' character.");
        if (await db.Players.AnyAsync(p => p.Name == trimmed, ct))
            return Results.Conflict($"Username '{trimmed}' is already taken.");

        var player = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = trimmed,
            Isbot = false,
        };
        player.PasswordHash = auth.HashPassword(player, req.Password);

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
                Token = auth.CreateToken(player.Id, player.Name),
            }
        );
    }
);

app.MapPost(
    "/api/auth/login",
    async (AuthRequest req, AppDbContext db, AuthService auth, CancellationToken ct) =>
    {
        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Password))
            throw new ArgumentException("Username and password are required.");
        var player = await db.Players.FirstOrDefaultAsync(
            p => p.Name == req.Name.Trim() && !p.Isbot,
            ct
        );
        if (player is null || !auth.VerifyPassword(player, req.Password))
            throw new UnauthorizedAccessException("Invalid username or password.");

        return Results.Ok(
            new
            {
                player.Id,
                player.Name,
                Token = auth.CreateToken(player.Id, player.Name),
            }
        );
    }
);

app.MapPost(
    "/api/auth/guest",
    async (AppDbContext db, AuthService auth, CancellationToken ct) =>
    {
        var (player, token) = await PlayerFactory.CreateGuestAsync(db, auth, "Guest", ct);
        return Results.Ok(
            new
            {
                player.Id,
                player.Name,
                Token = token,
            }
        );
    }
);

// Logged-in users can register bots that anyone can challenge
app.MapPost(
    "/api/bots",
    async (
        CreateBotRequest req,
        HttpRequest http,
        AppDbContext db,
        AuthService auth,
        ILoggerFactory loggerFactory,
        CancellationToken ct
    ) =>
    {
        string? bearer = http.Headers.Authorization.FirstOrDefault()?.Replace("Bearer ", "");
        var caller =
            auth.ValidateToken(bearer ?? "")
            ?? throw new UnauthorizedAccessException("Login required.");

        if (string.IsNullOrWhiteSpace(req.Name))
            throw new ArgumentException("Bot name is required.");

        string trimmed = req.Name.Trim();
        if (await db.Players.AnyAsync(p => p.Name == trimmed, ct))
            return Results.Conflict(new { detail = $"Bot name '{trimmed}' is already taken." });

        string? dockerImageTag = string.IsNullOrWhiteSpace(req.DockerImageTag)
            ? null
            : req.DockerImageTag.Trim();
        if (!string.IsNullOrWhiteSpace(req.SourceCode))
        {
            string Language = PastedBotBuilder.NormalizeLanguage(req.Language);
            var built = await PastedBotBuilder.BuildAsync(
                Language,
                req.SourceCode,
                ct,
                loggerFactory.CreateLogger("PastedBotBuilder")
            );
            dockerImageTag = built.Tag;
        }

        var bot = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = req.Name.Trim(),
            Isbot = true,
            DockerImageTag = dockerImageTag,
            Description = string.IsNullOrWhiteSpace(req.Description)
                ? null
                : req.Description.Trim(),
            OwnerPlayerId = caller.PlayerId,
        };

        db.Players.Add(bot);
        foreach (TimeControlCategory cat in Enum.GetValues<TimeControlCategory>())
            db.PlayerRatings.Add(
                new PlayerRatingEntity
                {
                    Id = Guid.NewGuid(),
                    PlayerId = bot.Id,
                    Category = cat,
                    Elo = 1200,
                }
            );

        await db.SaveChangesAsync(ct);
        return Results.Created(
            $"/api/players/{bot.Id}",
            new
            {
                bot.Id,
                bot.Name,
                bot.Isbot,
                bot.DockerImageTag,
                bot.Description,
                bot.OwnerPlayerId,
            }
        );
    }
);

app.MapGet(
    "/api/matches/live",
    (ActiveMatchRegistry registry) =>
        registry.ListAll().Select(m => m.GetCachedSnapshot()).OfType<MatchSnapshot>().ToList()
);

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
            .Where(p => p.Isbot || p.PasswordHash != null)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Isbot,
                p.DockerImageTag,
                p.Description,
            })
            .ToListAsync(ct)
);

app.MapPost(
    "/api/matches",
    async (
        CreateMatchRequest req,
        HttpRequest http,
        AuthService auth,
        AppDbContext db,
        IMatchQueue queue,
        CancellationToken ct
    ) =>
    {
        string? bearer = http.Headers.Authorization.FirstOrDefault()?.Replace("Bearer ", "");

        var caller =
            PlayerFactory.TryResolveUser(auth, bearer)
            ?? throw new UnauthorizedAccessException("Login or guest session required.");

        if (req.InitialSeconds <= 0 || req.IncrementSeconds < 0)
            throw new ArgumentException("Invalid time control.");

        if (req.WhitePlayerId == req.BlackPlayerId)
            throw new ArgumentException("White and Black players must be different.");

        var players = await db
            .Players.AsNoTracking()
            .Where(p => p.Id == req.WhitePlayerId || p.Id == req.BlackPlayerId)
            .ToListAsync(ct);
        if (players.Count != 2)
            throw new KeyNotFoundException("One or both players were not found.");

        var white = players.First(p => p.Id == req.WhitePlayerId);
        var black = players.First(p => p.Id == req.BlackPlayerId);

        bool callerParticipates = caller.PlayerId == white.Id || caller.PlayerId == black.Id;
        bool callerOwnsBot =
            (white.Isbot && white.OwnerPlayerId == caller.PlayerId)
            || (black.Isbot && black.OwnerPlayerId == caller.PlayerId);
        if (!callerParticipates && !callerOwnsBot)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var whiteSpec = PlayerFactory.ResolveMatchSpec(white, req.White);
        var blackSpec = PlayerFactory.ResolveMatchSpec(black, req.Black);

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
            // Rated direct matches are bot-vs-bot only; ranked human games go through matchmaking.
            IsRanked = white.Isbot && black.Isbot,
        };

        db.Matches.Add(match);
        await db.SaveChangesAsync(ct);

        var job = new MatchJob(
            match.Id,
            req.WhitePlayerId,
            req.BlackPlayerId,
            whiteSpec,
            blackSpec,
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

app.MapPost(
    "/api/matches/invite",
    async (CreateInviteRequest req, AppDbContext db, AuthService auth, CancellationToken ct) =>
    {
        if (req.InitialSeconds <= 0 || req.IncrementSeconds < 0)
            throw new ArgumentException("Invalid time control.");

        string choice = (req.ColorChoice ?? "random").Trim().ToLowerInvariant();
        if (choice is not ("white" or "black" or "random"))
            throw new ArgumentException("ColorChoice must be white, black or random.");

        // Creator: your account if the token resolves to a real player, otherwise a fresh guest.
        Guid creatorId;
        string creatorToken;
        var caller = PlayerFactory.TryResolveUser(auth, req.Token);
        if (caller is not null && await db.Players.AnyAsync(p => p.Id == caller.Value.PlayerId, ct))
        {
            creatorId = caller.Value.PlayerId;
            creatorToken = req.Token!;
        }
        else
        {
            var (guest, token) = await PlayerFactory.CreateGuestAsync(db, auth, "Guest", ct);
            creatorId = guest.Id;
            creatorToken = token;
        }

        bool creatorWhite = choice switch
        {
            "white" => true,
            "black" => false,
            _ => Random.Shared.Next(2) == 0,
        };

        // Placeholder holds the open seat until someone claims it in Step 4b-5.
        var (placeholder, _) = await PlayerFactory.CreateGuestAsync(db, auth, "Guest-Invite", ct);

        var tc = new TimeControl(
            TimeSpan.FromSeconds(req.InitialSeconds),
            TimeSpan.FromSeconds(req.IncrementSeconds)
        );
        var match = new MatchEntity
        {
            Id = Guid.NewGuid(),
            WhitePlayerId = creatorWhite ? creatorId : placeholder.Id,
            BlackPlayerId = creatorWhite ? placeholder.Id : creatorId,
            Category = tc.Category,
            InitialSecond = req.InitialSeconds,
            IncrementSeconds = req.IncrementSeconds,
            State = MatchLifecycleState.WaitingForOpponent,
            IsRanked = false,
            CreatorPlayerId = creatorId,
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync(ct);

        return Results.Created(
            $"/api/matches/{match.Id}",
            new
            {
                MatchId = match.Id,
                Token = creatorToken,
                Color = creatorWhite ? "White" : "Black",
                match.IsRanked,
                State = match.State.ToString(),
                Category = tc.Category.ToString(),
            }
        );
    }
);

app.MapPost(
    "/api/matches/{id:guid}/join",
    async (
        Guid id,
        JoinMatchRequest? req,
        AppDbContext db,
        AuthService auth,
        IMatchQueue queue,
        CancellationToken ct
    ) =>
    {
        var match =
            await db.Matches.FirstOrDefaultAsync(m => m.Id == id, ct)
            ?? throw new KeyNotFoundException($"Match {id} not found.");
        if (match.State != MatchLifecycleState.WaitingForOpponent)
            throw new ArgumentException("This match is not waiting for an opponent.");

        var caller = PlayerFactory.TryResolveUser(auth, req?.Token);
        bool callerExists =
            caller is not null && await db.Players.AnyAsync(p => p.Id == caller.Value.PlayerId, ct);
        if (callerExists && caller!.Value.PlayerId == match.CreatorPlayerId)
            throw new ArgumentException(
                "You created this invite — share the link with your opponent."
            );

        // Opponent identity: your account if logged in, otherwise a fresh guest.
        Guid opponentId;
        string opponentToken;
        if (callerExists)
        {
            opponentId = caller!.Value.PlayerId;
            opponentToken = req!.Token!;
        }
        else
        {
            var (guest, token) = await PlayerFactory.CreateGuestAsync(db, auth, "Guest", ct);
            opponentId = guest.Id;
            opponentToken = token;
        }

        // The open seat is whichever side is NOT the creator — compute before reassigning.
        bool opponentWhite = match.CreatorPlayerId != match.WhitePlayerId;
        Guid whiteId = opponentWhite ? opponentId : match.WhitePlayerId;
        Guid blackId = opponentWhite ? match.BlackPlayerId : opponentId;

        int updated = await db
            .Matches.Where(m => m.Id == id && m.State == MatchLifecycleState.WaitingForOpponent)
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(m => m.WhitePlayerId, whiteId)
                        .SetProperty(m => m.BlackPlayerId, blackId)
                        .SetProperty(m => m.State, MatchLifecycleState.Queued),
                ct
            );

        if (updated != 1)
            throw new ArgumentException("This match is not waiting for an opponent.");

        await queue.EnqueueAsync(
            new MatchJob(
                match.Id,
                whiteId,
                blackId,
                new PlayerSpec(PlayerKind.Human),
                new PlayerSpec(PlayerKind.Human),
                new TimeControl(
                    TimeSpan.FromSeconds(match.InitialSecond),
                    TimeSpan.FromSeconds(match.IncrementSeconds)
                )
            ),
            ct
        );
        return Results.Ok(
            new
            {
                MatchId = match.Id,
                Token = opponentToken,
                Color = opponentWhite ? "White" : "Black",
                match.IsRanked,
            }
        );
    }
);

app.MapPost(
    "/api/matchmaking",
    async (
        MatchmakingRequest req,
        AppDbContext db,
        AuthService auth,
        MatchmakingService matchmaking,
        IMatchQueue queue,
        CancellationToken ct
    ) =>
    {
        if (req.InitialSeconds <= 0 || req.IncrementSeconds < 0)
            throw new ArgumentException("Invalid time control.");

        var caller =
            PlayerFactory.TryResolveUser(auth, req.Token)
            ?? throw new UnauthorizedAccessException("Login or guest session required.");
        var player = await db.Players.FirstOrDefaultAsync(p => p.Id == caller.PlayerId, ct);
        if (player is null)
            throw new UnauthorizedAccessException("Login or guest session required.");
        // Ranked queue is accounts only — guests play unrated (invite links / vs bot).
        if (player.PasswordHash is null)
            throw new UnauthorizedAccessException("Ranked matchmaking requires an account.");

        var tc = new TimeControl(
            TimeSpan.FromSeconds(req.InitialSeconds),
            TimeSpan.FromSeconds(req.IncrementSeconds)
        );
        int? rating = await db
            .PlayerRatings.Where(r => r.PlayerId == player.Id && r.Category == tc.Category)
            .Select(r => r.Elo)
            .FirstOrDefaultAsync(ct);

        var entry = new MatchmakingEntry(
            Guid.NewGuid(),
            player.Id,
            player.Name,
            req.InitialSeconds,
            req.IncrementSeconds,
            DateTimeOffset.UtcNow,
            rating ?? 1200
        );

        var pairing = matchmaking.Enqueue(entry);
        if (pairing is null)
            return Results.Ok(new MatchmakingStatusResponse("waiting", QueueId: entry.QueueId));

        var (waiting, arrived) = pairing;
        bool arrivedWhite = Random.Shared.Next(2) == 0;
        Guid whiteId = arrivedWhite ? arrived.PlayerId : waiting.PlayerId;
        Guid blackId = arrivedWhite ? waiting.PlayerId : arrived.PlayerId;

        var match = new MatchEntity
        {
            Id = Guid.NewGuid(),
            WhitePlayerId = whiteId,
            BlackPlayerId = blackId,
            Category = tc.Category,
            InitialSecond = req.InitialSeconds,
            IncrementSeconds = req.IncrementSeconds,
            State = MatchLifecycleState.Queued,
            IsRanked = true,
        };
        db.Matches.Add(match);
        await db.SaveChangesAsync(ct);
        await queue.EnqueueAsync(
            new MatchJob(
                match.Id,
                whiteId,
                blackId,
                new PlayerSpec(PlayerKind.Human),
                new PlayerSpec(PlayerKind.Human),
                tc
            ),
            ct
        );
        matchmaking.RecordResult(waiting.QueueId, match.Id);

        return Results.Ok(
            new MatchmakingStatusResponse("matched", MatchId: match.Id, QueueId: entry.QueueId)
        );
    }
);

app.MapGet(
    "/api/matchmaking/{queueId:guid}",
    (Guid queueId, HttpRequest http, AuthService auth, MatchmakingService matchmaking) =>
    {
        string? bearer = http.Headers.Authorization.FirstOrDefault()?.Replace("Bearer ", "");
        var caller =
            PlayerFactory.TryResolveUser(auth, bearer)
            ?? throw new UnauthorizedAccessException("Login required.");
        if (matchmaking.TryGetOwner(queueId, out Guid ownerId) && ownerId != caller.PlayerId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (matchmaking.TryGetResult(queueId, out Guid? matchId))
            return Results.Ok(new MatchmakingStatusResponse("matched", MatchId: matchId));
        if (matchmaking.IsWaiting(queueId))
            return Results.Ok(new MatchmakingStatusResponse("waiting", QueueId: queueId));
        return Results.Ok(new MatchmakingStatusResponse("unknown"));
    }
);

app.MapPost(
    "/api/matchmaking/{queueId:guid}/cancel",
    (Guid queueId, HttpRequest http, AuthService auth, MatchmakingService matchmaking) =>
    {
        string? bearer = http.Headers.Authorization.FirstOrDefault()?.Replace("Bearer ", "");
        var caller =
            PlayerFactory.TryResolveUser(auth, bearer)
            ?? throw new UnauthorizedAccessException("Login required.");
        if (matchmaking.TryGetOwner(queueId, out Guid ownerId) && ownerId != caller.PlayerId)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        matchmaking.Cancel(queueId);
        return Results.Ok(new { Status = "cancelled" });
    }
);

app.MapGet(
    "/api/eval",
    async (string? fen, int? depth, PositionEvalService evalService, CancellationToken ct) =>
    {
        if (string.IsNullOrWhiteSpace(fen))
            throw new ArgumentException("Query parameter 'fen' is required.");
        var result = await evalService.EvaluateAsync(fen, depth ?? 5, ct);
        return Results.Ok(result);
    }
);

app.MapGet(
    "/api/matches",
    async (
        string? category,
        Guid? playerId,
        string? search,
        int? limit,
        AppDbContext db,
        CancellationToken ct
    ) =>
    {
        int take = Math.Clamp(limit ?? 30, 1, 100);
        int categoryFilter = -1;
        if (!string.IsNullOrWhiteSpace(category))
        {
            if (!Enum.TryParse<TimeControlCategory>(category, ignoreCase: true, out var cat))
                throw new ArgumentException($"Invalid category '{category}'.");
            categoryFilter = (byte)cat;
        }

        string? namePattern = null;
        if (!string.IsNullOrWhiteSpace(search))
        {
            string escaped = search
                .Trim()
                .ToLowerInvariant()
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_");
            namePattern = $"%{escaped}%";
        }

        // Raw SQL sorts by the timestamp column, which EF's SQLite provider cannot translate.
        var sql = new System.Text.StringBuilder(
            """
            SELECT m."Id" AS "Value"
            FROM "Matches" AS m
            WHERE m."State" = {0}
            """
        );
        var args = new List<object> { (int)MatchLifecycleState.Completed };
        if (categoryFilter >= 0)
        {
            sql.Append($" AND m.\"Category\" = {{{args.Count}}}");
            args.Add(categoryFilter);
        }
        if (playerId is Guid pid)
        {
            sql.Append(
                $" AND (m.\"WhitePlayerId\" = {{{args.Count}}} OR m.\"BlackPlayerId\" = {{{args.Count}}})"
            );
            args.Add(pid);
        }
        if (namePattern is not null)
        {
            sql.Append(
                $" AND EXISTS (SELECT 1 FROM \"Players\" AS p WHERE (p.\"Id\" = m.\"WhitePlayerId\" OR p.\"Id\" = m.\"BlackPlayerId\") AND LOWER(p.\"Name\") LIKE {{{args.Count}}} ESCAPE '\\')"
            );
            args.Add(namePattern);
        }
        sql.Append(
            $" ORDER BY COALESCE(m.\"CompletedAt\", m.\"CreatedAt\") DESC LIMIT {{{args.Count}}}"
        );
        args.Add(take);

        var matchIds = await db
            .Database.SqlQuery<Guid>(
                System.Runtime.CompilerServices.FormattableStringFactory.Create(
                    sql.ToString(),
                    args.ToArray()
                )
            )
            .ToListAsync(ct);

        if (matchIds.Count == 0)
            return Results.Ok(Array.Empty<MatchHistoryItem>());

        var rows = await db
            .Matches.AsNoTracking()
            .Where(m => matchIds.Contains(m.Id))
            .Select(m => new
            {
                m.Id,
                m.WhitePlayerId,
                m.BlackPlayerId,
                m.Category,
                m.Outcome,
                m.IsRanked,
                m.InitialSecond,
                m.IncrementSeconds,
                MoveCount = m.Moves.Count,
                m.CreatedAt,
                m.CompletedAt,
            })
            .ToListAsync(ct);

        var playerIds = rows
            .SelectMany(r => new[] { r.WhitePlayerId, r.BlackPlayerId })
            .Distinct()
            .ToList();

        var names = await db
            .Players.AsNoTracking()
            .Where(p => playerIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        var byId = rows.ToDictionary(r => r.Id);
        var items = matchIds
            .Where(byId.ContainsKey)
            .Select(id => byId[id])
            .Select(r => new MatchHistoryItem(
                r.Id,
                r.WhitePlayerId,
                r.BlackPlayerId,
                names.GetValueOrDefault(r.WhitePlayerId, "White"),
                names.GetValueOrDefault(r.BlackPlayerId, "Black"),
                r.Category.ToString(),
                r.Outcome.ToString(),
                r.IsRanked,
                r.InitialSecond,
                r.IncrementSeconds,
                r.MoveCount,
                r.CompletedAt ?? r.CreatedAt
            ));

        return Results.Ok(items.ToList());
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

        var names = await db
            .Players.AsNoTracking()
            .Where(p => p.Id == match.WhitePlayerId || p.Id == match.BlackPlayerId)
            .ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        var orderedMoves = match
            .Moves.OrderBy(m => m.Ply)
            .Select(m => new Move(m.RawMove))
            .ToList();
        var replay = Board.FromFen();
        var fens = new List<string>(orderedMoves.Count + 1) { replay.ToFen() };
        foreach (var mv in orderedMoves)
        {
            if (!replay.MakeMove(mv, out _))
                break;
            fens.Add(replay.ToFen());
        }
        return Results.Ok(
            new
            {
                match.Id,
                State = match.State.ToString(),
                Outcome = match.Outcome.ToString(),
                Category = match.Category.ToString(),
                match.IsRanked,
                match.CreatorPlayerId,
                match.WhitePlayerId,
                match.BlackPlayerId,
                WhiteName = names.GetValueOrDefault(match.WhitePlayerId, "White"),
                BlackName = names.GetValueOrDefault(match.BlackPlayerId, "Black"),
                match.InitialSecond,
                match.IncrementSeconds,
                Moves = orderedMoves.Select(m => UciProtocol.ToUci(m)).ToList(),
                MovesSan = SanNotation.FormatGame(orderedMoves),
                Fen = replay.ToFen(),
                Fens = fens,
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

// SPA fallback: non-API routes serve the frontend shell (portable single-process deploy).
app.MapFallback(async context =>
{
    if (
        context.Request.Path.StartsWithSegments("/api")
        || context.Request.Path.StartsWithSegments("/hubs")
    )
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    if (!File.Exists("wwwroot/index.html"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    context.Response.ContentType = "text/html";
    await context.Response.SendFileAsync("wwwroot/index.html");
});

app.Run();

public sealed record AuthRequest(string Name, string Password);

public sealed record CreateBotRequest(
    string Name,
    string? DockerImageTag = null,
    string? SourceCode = null,
    string? Language = null,
    string? Description = null
);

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

internal static class PlayerFactory
{
    // ValidateToken throws on malformed/expired tokens; for guest-capable flows that just means "anonymous".
    public static (Guid PlayerId, string Name)? TryResolveUser(AuthService auth, string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;
        try
        {
            return auth.ValidateToken(token);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    public static PlayerSpec ResolveMatchSpec(PlayerEntity player, PlayerSpec? requested)
    {
        if (!player.Isbot)
        {
            if (requested is not null && requested.Kind != PlayerKind.Human)
                throw new ArgumentException("Engine specs are only allowed for bot players.");
            return new PlayerSpec(PlayerKind.Human);
        }

        if (
            requested is not null
            && requested.Kind is not (PlayerKind.BuiltInEngine or PlayerKind.DockerBot)
        )
            throw new ArgumentException("Invalid spec for bot player.");

        bool isDocker = !string.IsNullOrWhiteSpace(player.DockerImageTag);
        if (requested is not null && isDocker != (requested.Kind == PlayerKind.DockerBot))
            throw new ArgumentException("Bot spec does not match the bot's configured type.");

        int maxDepth = Math.Clamp(requested?.MaxDepth ?? 4, 1, 6);
        return isDocker
            ? new PlayerSpec(PlayerKind.DockerBot, player.DockerImageTag, maxDepth)
            : new PlayerSpec(PlayerKind.BuiltInEngine, MaxDepth: maxDepth);
    }

    public static async Task<(PlayerEntity Player, string Token)> CreateGuestAsync(
        AppDbContext db,
        AuthService auth,
        string prefix,
        CancellationToken ct
    )
    {
        string name;
        do
        {
            name = $"{prefix}-{Random.Shared.Next(100000):D5}";
        } while (await db.Players.AnyAsync(p => p.Name == name, ct));

        var player = new PlayerEntity
        {
            Id = Guid.NewGuid(),
            Name = name,
            Isbot = false,
        };
        db.Players.Add(player);
        await db.SaveChangesAsync(ct);
        return (player, auth.CreateToken(player.Id, player.Name));
    }
}

// Test hook: lets WebApplicationFactory<Program> boot the API in integration tests.
public partial class Program { }

public sealed record CreateInviteRequest(
    string? ColorChoice = null,
    int InitialSeconds = 180,
    int IncrementSeconds = 2,
    string? Token = null
);

public sealed record JoinMatchRequest(string? Token = null);

public sealed record MatchmakingRequest(int InitialSeconds, int IncrementSeconds, string Token);
