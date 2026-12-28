namespace ChessArena.Tests;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

// Desired-behaviour specification for the HTTP API. Tests in this file are written
// against how the API SHOULD behave; failures document known proper-behaviour gaps
// (unauthenticated match creation, self-match, token parsing, duplicate handling,
// matchmaking poll ownership) rather than being adjusted to match current code.
public class ProperBehaviourApiTests : IClassFixture<ChessArenaApiFactory>
{
    private readonly HttpClient _client;

    public ProperBehaviourApiTests(ChessArenaApiFactory factory)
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

    private static object MatchBody(string whiteId, string blackId) =>
        new
        {
            whitePlayerId = whiteId,
            blackPlayerId = blackId,
            initialSeconds = 180,
            incrementSeconds = 2,
            white = new { kind = 0, dockerImageTag = (string?)null, maxDepth = 3 },
            black = new { kind = 0, dockerImageTag = (string?)null, maxDepth = 3 },
        };

    [Fact]
    public async Task CreateMatch_WithoutToken_IsRejected401()
    {
        var a = await RegisterAsync("MatchAuthAlice");
        var b = await RegisterAsync("MatchAuthBob");

        var res = await _client.PostAsJsonAsync("/api/matches", MatchBody(a.Id, b.Id));

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task CreateMatch_SelfMatch_IsRejected400()
    {
        var a = await RegisterAsync("SelfMatchUser");
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/matches")
        {
            Content = JsonContent.Create(MatchBody(a.Id, a.Id)),
        };
        req.Headers.Authorization = new("Bearer", a.Token);

        var res = await _client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task CreateMatch_NonexistentPlayers_IsRejected()
    {
        var a = await RegisterAsync("MatchExistUser");
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/matches")
        {
            Content = JsonContent.Create(MatchBody(a.Id, Guid.NewGuid().ToString())),
        };
        req.Headers.Authorization = new("Bearer", a.Token);

        var res = await _client.SendAsync(req);

        Assert.Contains((int)res.StatusCode, new[] { 400, 404 });
    }

    [Fact]
    public async Task CreateMatch_GuestCannotQueueEngineMatchBetweenAccounts()
    {
        var alice = await RegisterAsync("GuestMatchAlice");
        var bob = await RegisterAsync("GuestMatchBob");
        var guestRes = await _client.PostAsync("/api/auth/guest", null);
        guestRes.EnsureSuccessStatusCode();
        var guest = (await guestRes.Content.ReadFromJsonAsync<AuthResult>())!;

        var req = new HttpRequestMessage(HttpMethod.Post, "/api/matches")
        {
            Content = JsonContent.Create(MatchBody(alice.Id, bob.Id)),
        };
        req.Headers.Authorization = new("Bearer", guest.Token);

        var res = await _client.SendAsync(req);

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    [Fact]
    public async Task CreateMatch_HumanPlayerWithEngineSpec_IsRejected400()
    {
        var alice = await RegisterAsync("EngineSpecAlice");
        var bob = await RegisterAsync("EngineSpecBob");
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/matches")
        {
            Content = JsonContent.Create(MatchBody(alice.Id, bob.Id)),
        };
        req.Headers.Authorization = new("Bearer", alice.Token);

        var res = await _client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task CreateMatch_HumanVsBot_IsAcceptedAndUnranked()
    {
        var alice = await RegisterAsync("HumanBotAlice");
        var players = await _client.GetFromJsonAsync<JsonElement>("/api/players");
        string botId = players
            .EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "Built-in Engine")
            .GetProperty("id")
            .GetString()!;
        var body = new
        {
            whitePlayerId = alice.Id,
            blackPlayerId = botId,
            initialSeconds = 180,
            incrementSeconds = 2,
            white = new { kind = 2, dockerImageTag = (string?)null, maxDepth = 3 },
            black = new { kind = 0, dockerImageTag = (string?)null, maxDepth = 3 },
        };
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/matches")
        {
            Content = JsonContent.Create(body),
        };
        req.Headers.Authorization = new("Bearer", alice.Token);

        var res = await _client.SendAsync(req);

        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var created = await res.Content.ReadFromJsonAsync<JsonElement>();
        string matchId = created.GetProperty("id").GetString()!;
        var summary = await _client.GetFromJsonAsync<JsonElement>($"/api/matches/{matchId}");
        Assert.False(summary.GetProperty("isRanked").GetBoolean());
    }

    [Fact]
    public async Task CreateMatch_HumanVsHuman_IsServerMarkedUnranked()
    {
        var alice = await RegisterAsync("DirectHumanAlice");
        var bob = await RegisterAsync("DirectHumanBob");
        var body = new
        {
            whitePlayerId = alice.Id,
            blackPlayerId = bob.Id,
            initialSeconds = 61,
            incrementSeconds = 0,
            white = new { kind = 2, dockerImageTag = (string?)null, maxDepth = 3 },
            black = new { kind = 2, dockerImageTag = (string?)null, maxDepth = 3 },
        };
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/matches")
        {
            Content = JsonContent.Create(body),
        };
        req.Headers.Authorization = new("Bearer", alice.Token);

        var res = await _client.SendAsync(req);

        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var created = await res.Content.ReadFromJsonAsync<JsonElement>();
        var summary = await _client.GetFromJsonAsync<JsonElement>(
            $"/api/matches/{created.GetProperty("id").GetString()}"
        );
        Assert.False(summary.GetProperty("isRanked").GetBoolean());
    }

    [Fact]
    public async Task CreateMatch_BotSpecCannotInjectDockerImageTag()
    {
        var alice = await RegisterAsync("DockerSpecAlice");
        var players = await _client.GetFromJsonAsync<JsonElement>("/api/players");
        string botId = players
            .EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "Built-in Engine")
            .GetProperty("id")
            .GetString()!;
        var body = new
        {
            whitePlayerId = alice.Id,
            blackPlayerId = botId,
            initialSeconds = 180,
            incrementSeconds = 2,
            white = new { kind = 2, dockerImageTag = (string?)null, maxDepth = 3 },
            black = new
            {
                kind = 1,
                dockerImageTag = "evil/not-a-bot:latest",
                maxDepth = 3,
            },
        };
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/matches")
        {
            Content = JsonContent.Create(body),
        };
        req.Headers.Authorization = new("Bearer", alice.Token);

        var res = await _client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Login_MissingFields_IsClientErrorNot500()
    {
        var res = await _client.PostAsJsonAsync(
            "/api/auth/login",
            new Dictionary<string, string?>()
        );

        Assert.Contains((int)res.StatusCode, new[] { 400, 401 });
    }

    [Fact]
    public async Task Register_UsernameContainingPipe_IsRejected400()
    {
        var res = await _client.PostAsJsonAsync(
            "/api/auth/register",
            new { name = "bad|name", password = "pass1234" }
        );

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Register_DuplicateUsername_Returns409()
    {
        await RegisterAsync("DupUser");
        var res = await _client.PostAsJsonAsync(
            "/api/auth/register",
            new { name = "DupUser", password = "pass1234" }
        );

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
    }

    [Fact]
    public async Task CreateBot_DuplicateName_Returns409()
    {
        var owner = await RegisterAsync("DupBotOwner");

        async Task<HttpStatusCode> CreateBot()
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/bots")
            {
                Content = JsonContent.Create(new { name = "DupBot" }),
            };
            req.Headers.Authorization = new("Bearer", owner.Token);
            return (await _client.SendAsync(req)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.Created, await CreateBot());
        Assert.Equal(HttpStatusCode.Conflict, await CreateBot());
    }

    [Fact]
    public async Task MatchmakingPoll_OtherPlayersToken_IsRejected()
    {
        var alice = await RegisterAsync("PollOwnerAlice");
        var bob = await RegisterAsync("PollOtherBob");

        var queueRes = await _client.PostAsJsonAsync(
            "/api/matchmaking",
            new { initialSeconds = 61, incrementSeconds = 0, token = alice.Token }
        );
        var queueBody = await queueRes.Content.ReadFromJsonAsync<JsonElement>();
        string queueId = queueBody.GetProperty("queueId").GetString()!;

        var bobPoll = new HttpRequestMessage(HttpMethod.Get, $"/api/matchmaking/{queueId}");
        bobPoll.Headers.Authorization = new("Bearer", bob.Token);
        var bobPollRes = await _client.SendAsync(bobPoll);
        Assert.Contains((int)bobPollRes.StatusCode, new[] { 401, 403 });

        var bobCancel = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/matchmaking/{queueId}/cancel"
        );
        bobCancel.Headers.Authorization = new("Bearer", bob.Token);
        var bobCancelRes = await _client.SendAsync(bobCancel);
        Assert.Contains((int)bobCancelRes.StatusCode, new[] { 401, 403 });

        // Owner's ticket is unaffected by the rejected attempts.
        var alicePoll = new HttpRequestMessage(HttpMethod.Get, $"/api/matchmaking/{queueId}");
        alicePoll.Headers.Authorization = new("Bearer", alice.Token);
        var alicePollRes = await _client.SendAsync(alicePoll);
        var aliceBody = await alicePollRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("waiting", aliceBody.GetProperty("status").GetString());
    }
}
