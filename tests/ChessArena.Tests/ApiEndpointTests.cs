namespace ChessArena.Tests;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChessArena.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
    private readonly HttpClient _client;

    public ApiEndpointTests(ChessArenaApiFactory factory)
    {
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
}
