namespace ChessArena.Tests;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChessArena.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

// Boots the real API (Program.cs) against a throwaway in-memory SQLite database.
public class ChessArenaApiFactory : WebApplicationFactory<Program>
{
    // Shared-cache in-memory DB: each DbContext opens its own connection (a single
    // shared physical connection is not thread-safe under parallel test classes).
    // The master connection just keeps the in-memory database alive.
    private readonly string _connectionString =
        $"DataSource=ChessArenaTests{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
    private readonly SqliteConnection _connection;

    public ChessArenaApiFactory()
    {
        _connection = new SqliteConnection(_connectionString);
        _connection.Open();
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Auth:Secret"] = "chessarena-test-secret-change-in-prod-32bytes!",
                }
            )
        );
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.RemoveAll<AppDbContext>();
            services.AddDbContext<AppDbContext>(opt => opt.UseSqlite(_connectionString));
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _connection.Dispose();
        base.Dispose(disposing);
    }
}

public class ApiEndpointTests : IClassFixture<ChessArenaApiFactory>
{
    private readonly ChessArenaApiFactory _factory;
    private readonly HttpClient _client;

    public ApiEndpointTests(ChessArenaApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private sealed record AuthResult(string Id, string Name, string Token);

    private async Task<AuthResult> RegisterAsync(string name)
    {
        var res = await _client.PostAsJsonAsync(
            "/api/auth/register",
            new { name, password = "pass1234" }
        );
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<AuthResult>())!;
    }

    private async Task<AuthResult> GuestAsync()
    {
        var res = await _client.PostAsync("/api/auth/guest", null);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<AuthResult>())!;
    }

    [Fact]
    public async Task Health_ReturnsOk()
    {
        var res = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Guest_ReturnsTempIdentityWithToken_AndDistinctPerCall()
    {
        var a = await GuestAsync();
        var b = await GuestAsync();

        Assert.StartsWith("Guest-", a.Name);
        Assert.False(string.IsNullOrWhiteSpace(a.Token));
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public async Task Login_WrongPassword_Returns401_Not500()
    {
        await RegisterAsync("LoginUser");
        var res = await _client.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "LoginUser", password = "wrong-password" }
        );
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Leaderboard_ReturnsOk()
    {
        var res = await _client.GetAsync("/api/leaderboard/Blitz?top=5");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task BuiltInEngine_IsSeededInPlayers()
    {
        var players = await _client.GetFromJsonAsync<JsonElement>("/api/players");
        var names = players.EnumerateArray().Select(p => p.GetProperty("name").GetString());
        Assert.Contains("Built-in Engine", names);
    }

    [Fact]
    public async Task Players_ExcludesGuestIdentities()
    {
        AuthResult guest = await GuestAsync();
        var players = await _client.GetFromJsonAsync<JsonElement>("/api/players");
        Assert.DoesNotContain(
            players.EnumerateArray(),
            p => p.GetProperty("id").GetGuid() == Guid.Parse(guest.Id)
        );
    }

    [Fact]
    public async Task CreateBot_StoresDescription_AndAppearsInPlayers()
    {
        var owner = await RegisterAsync("BotOwner");
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/bots")
        {
            Content = JsonContent.Create(
                new { name = "DescBot", description = "A test bot with a description" }
            ),
        };
        req.Headers.Authorization = new("Bearer", owner.Token);

        var res = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);

        var players = await _client.GetFromJsonAsync<JsonElement>("/api/players");
        var bot = players
            .EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "DescBot");
        Assert.Equal(
            "A test bot with a description",
            bot.GetProperty("description").GetString()
        );
    }

    [Fact]
    public async Task Invite_CreateThenClaimByAnon_SecondJoinRejected()
    {
        var creator = await GuestAsync();
        var createRes = await _client.PostAsJsonAsync(
            "/api/matches/invite",
            new
            {
                colorChoice = "white",
                initialSeconds = 600,
                incrementSeconds = 0,
                token = creator.Token,
            }
        );
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var invite = await createRes.Content.ReadFromJsonAsync<JsonElement>();
        string matchId = invite.GetProperty("matchId").GetString()!;
        Assert.Equal("White", invite.GetProperty("color").GetString());
        Assert.False(invite.GetProperty("isRanked").GetBoolean());

        var waiting = await _client.GetFromJsonAsync<JsonElement>($"/api/matches/{matchId}");
        Assert.Equal("WaitingForOpponent", waiting.GetProperty("state").GetString());
        Assert.Equal(creator.Id, waiting.GetProperty("creatorPlayerId").GetString());
        string placeholderBlack = waiting.GetProperty("blackPlayerId").GetString()!;

        var joinRes = await _client.PostAsJsonAsync(
            $"/api/matches/{matchId}/join",
            new { token = (string?)null }
        );
        Assert.Equal(HttpStatusCode.OK, joinRes.StatusCode);
        var joined = await joinRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Black", joined.GetProperty("color").GetString());
        Assert.False(string.IsNullOrWhiteSpace(joined.GetProperty("token").GetString()));

        var after = await _client.GetFromJsonAsync<JsonElement>($"/api/matches/{matchId}");
        // Worker may already have picked the job up (Queued -> InProgress) by the time we read.
        Assert.Contains(after.GetProperty("state").GetString(), new[] { "Queued", "InProgress" });
        Assert.NotEqual(placeholderBlack, after.GetProperty("blackPlayerId").GetString());
        Assert.StartsWith("Guest-", after.GetProperty("blackName").GetString());

        var secondJoin = await _client.PostAsJsonAsync(
            $"/api/matches/{matchId}/join",
            new { token = (string?)null }
        );
        Assert.Equal(HttpStatusCode.BadRequest, secondJoin.StatusCode);
    }

    [Fact]
    public async Task Invite_CreatorCannotClaimOwnOpenSeat()
    {
        var creator = await RegisterAsync("InviteCreator");
        var createRes = await _client.PostAsJsonAsync(
            "/api/matches/invite",
            new
            {
                colorChoice = "black",
                initialSeconds = 180,
                incrementSeconds = 2,
                token = creator.Token,
            }
        );
        var invite = await createRes.Content.ReadFromJsonAsync<JsonElement>();
        string matchId = invite.GetProperty("matchId").GetString()!;
        Assert.Equal("Black", invite.GetProperty("color").GetString());

        var joinRes = await _client.PostAsJsonAsync(
            $"/api/matches/{matchId}/join",
            new { token = creator.Token }
        );
        Assert.Equal(HttpStatusCode.BadRequest, joinRes.StatusCode);
    }

    [Fact]
    public async Task Matchmaking_GuestToken_IsRejected401()
    {
        var guest = await GuestAsync();
        var res = await _client.PostAsJsonAsync(
            "/api/matchmaking",
            new { initialSeconds = 180, incrementSeconds = 2, token = guest.Token }
        );
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Matchmaking_TwoAccountsPairUp_AndWaitingPlayerPollsMatch()
    {
        var alice = await RegisterAsync("QueueAlice");
        var bob = await RegisterAsync("QueueBob");

        var first = await _client.PostAsJsonAsync(
            "/api/matchmaking",
            new { initialSeconds = 180, incrementSeconds = 2, token = alice.Token }
        );
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("waiting", firstBody.GetProperty("status").GetString());
        string aliceQueueId = firstBody.GetProperty("queueId").GetString()!;

        var second = await _client.PostAsJsonAsync(
            "/api/matchmaking",
            new { initialSeconds = 180, incrementSeconds = 2, token = bob.Token }
        );
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("matched", secondBody.GetProperty("status").GetString());
        string matchId = secondBody.GetProperty("matchId").GetString()!;

        var pollReq = new HttpRequestMessage(HttpMethod.Get, $"/api/matchmaking/{aliceQueueId}");
        pollReq.Headers.Authorization = new("Bearer", alice.Token);
        var pollRes = await _client.SendAsync(pollReq);
        pollRes.EnsureSuccessStatusCode();
        var poll = await pollRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("matched", poll.GetProperty("status").GetString());
        Assert.Equal(matchId, poll.GetProperty("matchId").GetString());

        var summary = await _client.GetFromJsonAsync<JsonElement>($"/api/matches/{matchId}");
        Assert.True(summary.GetProperty("isRanked").GetBoolean());
        var names = new[]
        {
            summary.GetProperty("whiteName").GetString(),
            summary.GetProperty("blackName").GetString(),
        };
        Assert.Contains("QueueAlice", names);
        Assert.Contains("QueueBob", names);
    }

    [Fact]
    public async Task Matchmaking_Cancel_RemovesFromQueue()
    {
        var carol = await RegisterAsync("QueueCarol");
        var queueRes = await _client.PostAsJsonAsync(
            "/api/matchmaking",
            new { initialSeconds = 60, incrementSeconds = 0, token = carol.Token }
        );
        var body = await queueRes.Content.ReadFromJsonAsync<JsonElement>();
        string queueId = body.GetProperty("queueId").GetString()!;

        var cancelReq = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/matchmaking/{queueId}/cancel"
        );
        cancelReq.Headers.Authorization = new("Bearer", carol.Token);
        var cancelRes = await _client.SendAsync(cancelReq);
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);

        var pollReq = new HttpRequestMessage(HttpMethod.Get, $"/api/matchmaking/{queueId}");
        pollReq.Headers.Authorization = new("Bearer", carol.Token);
        var pollRes = await _client.SendAsync(pollReq);
        pollRes.EnsureSuccessStatusCode();
        var poll = await pollRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unknown", poll.GetProperty("status").GetString());
    }

    [Fact]
    public async Task EvalEndpoint_ReturnsScoreAndDetectsMateInOne()
    {
        // White to move with Queen on g6, King on f6 vs Black King on h8 -> Qg7# is mate in 1.
        string mateInOneFen = Uri.EscapeDataString("7k/8/5KQ1/8/8/8/8/8 w - - 0 1");
        var res = await _client.GetAsync($"/api/eval?fen={mateInOneFen}&depth=3");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("mateIn").GetInt32());
        Assert.True(body.GetProperty("scoreCp").GetInt32() > 40_000);
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("bestMoveSan").GetString()));
    }

    [Fact]
    public async Task EvalEndpoint_ConcurrentRequestsReusePooledEngines()
    {
        string fen = Uri.EscapeDataString("7k/8/5KQ1/8/8/8/8/8 w - - 0 1");
        var tasks = Enumerable
            .Range(3, 4)
            .Select(depth => _client.GetFromJsonAsync<JsonElement>($"/api/eval?fen={fen}&depth={depth}"))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r =>
        {
            Assert.Equal(1, r.GetProperty("mateIn").GetInt32());
            Assert.True(r.GetProperty("scoreCp").GetInt32() > 40_000);
        });
    }

    [Fact]
    public async Task EvalEndpoint_InvalidOrMissingFen_Returns400()
    {
        var missing = await _client.GetAsync("/api/eval");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        var bad = await _client.GetAsync("/api/eval?fen=not-a-fen");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task MatchHistory_ListsCompletedMatchesWithFilters_AndSummaryHasFens()
    {
        var white = await RegisterAsync("HistoryWhite");
        var black = await RegisterAsync("HistoryBlack");

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ChessArena.Infrastructure.AppDbContext>();
            var matchId = Guid.NewGuid();
            db.Matches.Add(
                new ChessArena.Infrastructure.MatchEntity
                {
                    Id = matchId,
                    WhitePlayerId = Guid.Parse(white.Id),
                    BlackPlayerId = Guid.Parse(black.Id),
                    Category = ChessArena.Application.TimeControlCategory.Rapid,
                    InitialSecond = 600,
                    IncrementSeconds = 0,
                    State = ChessArena.Infrastructure.MatchLifecycleState.Completed,
                    Outcome = ChessArena.Domain.GameStatus.WhiteWinsByResignation,
                    CompletedAt = DateTimeOffset.UtcNow,
                    Moves =
                    [
                        new ChessArena.Infrastructure.MoveEntity
                        {
                            MatchId = matchId,
                            Ply = 1,
                            RawMove = new ChessArena.Domain.Move(
                                (int)ChessArena.Domain.Square.E2,
                                (int)ChessArena.Domain.Square.E4,
                                ChessArena.Domain.MoveFlags.DoublePawnPush
                            ).Raw,
                        },
                    ],
                }
            );
            await db.SaveChangesAsync();

            var filtered = await _client.GetFromJsonAsync<JsonElement>(
                $"/api/matches?category=Rapid&playerId={white.Id}&search=HistoryBlack"
            );
            Assert.Contains(
                filtered.EnumerateArray(),
                m => m.GetProperty("id").GetString() == matchId.ToString()
            );

            var summary = await _client.GetFromJsonAsync<JsonElement>($"/api/matches/{matchId}");
            var fens = summary.GetProperty("fens").EnumerateArray().Select(x => x.GetString()).ToList();
            Assert.Equal(2, fens.Count); // startpos + after 1. e4
            Assert.Equal(ChessArena.Domain.Board.StartFen, fens[0]);
            Assert.Equal(summary.GetProperty("fen").GetString(), fens[1]);
        }
    }

    [Fact]
    public void AuthService_ThrowsOutsideDevelopment_WhenSecretMissing()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var prod = new TestHostEnvironment("Production");
        Assert.Throws<InvalidOperationException>(() =>
        {
            _ = new ChessArena.Api.AuthService(config, prod);
        });

        var dev = new TestHostEnvironment("Development");
        var auth = new ChessArena.Api.AuthService(config, dev);
        Assert.False(string.IsNullOrWhiteSpace(auth.CreateToken(Guid.NewGuid(), "Dev")));
    }

    private sealed class TestHostEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "ChessArena.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Fact]
    public async Task MatchHistory_SearchAndLimitAreAppliedInQuery()
    {
        var white = await RegisterAsync("QueryWhite");
        var black = await RegisterAsync("QueryBlack");

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var older = Guid.NewGuid();
            var newer = Guid.NewGuid();
            var unrelated = Guid.NewGuid();
            db.Matches.AddRange(
                new MatchEntity
                {
                    Id = older,
                    WhitePlayerId = Guid.Parse(white.Id),
                    BlackPlayerId = Guid.Parse(black.Id),
                    Category = ChessArena.Application.TimeControlCategory.Rapid,
                    State = MatchLifecycleState.Completed,
                    Outcome = ChessArena.Domain.GameStatus.Draw,
                    CompletedAt = DateTimeOffset.UtcNow.AddMinutes(-10),
                },
                new MatchEntity
                {
                    Id = newer,
                    WhitePlayerId = Guid.Parse(black.Id),
                    BlackPlayerId = Guid.Parse(white.Id),
                    Category = ChessArena.Application.TimeControlCategory.Rapid,
                    State = MatchLifecycleState.Completed,
                    Outcome = ChessArena.Domain.GameStatus.Draw,
                    CompletedAt = DateTimeOffset.UtcNow,
                },
                new MatchEntity
                {
                    Id = unrelated,
                    WhitePlayerId = Guid.Parse(white.Id),
                    BlackPlayerId = Guid.Parse(white.Id),
                    Category = ChessArena.Application.TimeControlCategory.Rapid,
                    State = MatchLifecycleState.Completed,
                    Outcome = ChessArena.Domain.GameStatus.Draw,
                    CompletedAt = DateTimeOffset.UtcNow.AddMinutes(5),
                }
            );
            await db.SaveChangesAsync();

            var result = await _client.GetFromJsonAsync<JsonElement>(
                "/api/matches?search=queryblack&limit=1"
            );
            var items = result.EnumerateArray().ToList();
            Assert.Single(items);
            Assert.Equal(newer.ToString(), items[0].GetProperty("id").GetString());
            Assert.Equal("QueryBlack", items[0].GetProperty("whiteName").GetString());
            Assert.Equal("QueryWhite", items[0].GetProperty("blackName").GetString());

            var literalPercent = await _client.GetFromJsonAsync<JsonElement>(
                "/api/matches?search=%25&limit=100"
            );
            Assert.Empty(literalPercent.EnumerateArray());
        }
    }
}
