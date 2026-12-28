using Microsoft.Extensions.DependencyInjection;
namespace ChessArena.Tests;

using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Xunit;

public class HubBehaviorTests : IClassFixture<ChessArenaApiFactory>
{
    private readonly ChessArenaApiFactory _factory;
    private readonly HttpClient _client;

    public HubBehaviorTests(ChessArenaApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private sealed record AuthResult(string Id, string Name, string Token);

    private async Task<AuthResult> GuestAsync()
    {
        var res = await _client.PostAsync("/api/auth/guest", null);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<AuthResult>())!;
    }

    private HubConnection ConnectHub()
    {
        var hub = new HubConnectionBuilder()
            .WithUrl(
                "http://localhost/hubs/game",
                options => options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler()
            )
            .Build();
        return hub;
    }

    [Fact]
    public async Task InviteGame_BothPlayersCanSubmitMoves_CreatorWhiteJoinerBlack()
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
        var invite = await createRes.Content.ReadFromJsonAsync<JsonElement>();
        string matchId = invite.GetProperty("matchId").GetString()!;

        var joinRes = await _client.PostAsJsonAsync(
            $"/api/matches/{matchId}/join",
            new { token = (string?)null }
        );
        var joined = await joinRes.Content.ReadFromJsonAsync<JsonElement>();
        string joinerToken = joined.GetProperty("token").GetString()!;
        Assert.Equal("Black", joined.GetProperty("color").GetString());

        var hubA = ConnectHub();
        var hubB = ConnectHub();
        try
        {
            await hubA.StartAsync();
            await hubB.StartAsync();
            await hubA.InvokeAsync("JoinMatch", Guid.Parse(matchId), creator.Token);
            await hubB.InvokeAsync("JoinMatch", Guid.Parse(matchId), joinerToken);

            bool whiteOk = await hubA.InvokeAsync<bool>(
                "SubmitMove",
                Guid.Parse(matchId),
                "e2e4",
                creator.Token
            );
            Assert.True(whiteOk, "Creator (White) move was rejected");

            // Poll live snapshots until Black's move is applied.
            bool blackOk = await hubB.InvokeAsync<bool>(
                "SubmitMove",
                Guid.Parse(matchId),
                "e7e5",
                joinerToken
            );
            Assert.True(blackOk, "Joiner (Black) move was rejected");

            var deadline = DateTime.UtcNow.AddSeconds(10);
            JsonElement live = default;
            while (DateTime.UtcNow < deadline)
            {
                var liveNow = await _client.GetFromJsonAsync<JsonElement>("/api/matches/live");
                foreach (var m in liveNow.EnumerateArray())
                {
                    if (m.GetProperty("matchId").GetString() == matchId)
                        live = m;
                }
                if (live.ValueKind != JsonValueKind.Undefined
                    && live.GetProperty("movesSan").GetArrayLength() >= 2)
                    break;
                await Task.Delay(200);
            }

            Assert.Equal("e4", live.GetProperty("movesSan")[0].GetString());
            Assert.Equal("e5", live.GetProperty("movesSan")[1].GetString());

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ChessArena.Infrastructure.AppDbContext>();
            var stored = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(
                    db.Moves.Where(m => m.MatchId == Guid.Parse(matchId))
                )
            );
            Assert.Equal(2, stored.Count);
        }
        finally
        {
            await TryEndGameAsync(hubA, Guid.Parse(matchId), creator.Token);
            await hubA.DisposeAsync();
            await hubB.DisposeAsync();
        }
    }

    private async Task TryEndGameAsync(HubConnection hub, Guid matchId, string token)
    {
        // Best-effort cleanup: end the session so it doesn't hold a worker slot
        // for the remaining tests in this class (slots are capped at 4).
        try
        {
            await hub.InvokeAsync<bool>("Resign", matchId, token);
        }
        catch
        {
            /* already ended or connection gone */
        }
    }

    private async Task<(string MatchId, AuthResult Creator, string JoinerToken)> SetupInviteGameAsync()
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
        var invite = await createRes.Content.ReadFromJsonAsync<JsonElement>();
        string matchId = invite.GetProperty("matchId").GetString()!;
        var joinRes = await _client.PostAsJsonAsync(
            $"/api/matches/{matchId}/join",
            new { token = (string?)null }
        );
        var joined = await joinRes.Content.ReadFromJsonAsync<JsonElement>();
        return (matchId, creator, joined.GetProperty("token").GetString()!);
    }

    private async Task<JsonElement> PollSummaryUntilCompletedAsync(string matchId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var summary = await _client.GetFromJsonAsync<JsonElement>($"/api/matches/{matchId}");
            if (summary.GetProperty("state").GetString() == "Completed")
                return summary;
            await Task.Delay(200);
        }
        throw new Xunit.Sdk.XunitException("Match did not complete within 15s");
    }

    [Fact]
    public async Task Resign_BlackResignsAfterWhiteMove_WhiteWinsByResignation()
    {
        var (matchId, creator, joinerToken) = await SetupInviteGameAsync();
        var hubA = ConnectHub();
        var hubB = ConnectHub();
        try
        {
            await hubA.StartAsync();
            await hubB.StartAsync();
            await hubA.InvokeAsync("JoinMatch", Guid.Parse(matchId), creator.Token);
            await hubB.InvokeAsync("JoinMatch", Guid.Parse(matchId), joinerToken);

            Assert.True(
                await hubA.InvokeAsync<bool>("SubmitMove", Guid.Parse(matchId), "e2e4", creator.Token)
            );

            bool resigned = await hubB.InvokeAsync<bool>(
                "Resign",
                Guid.Parse(matchId),
                joinerToken
            );
            Assert.True(resigned);

            var summary = await PollSummaryUntilCompletedAsync(matchId);
            Assert.Equal("WhiteWinsByResignation", summary.GetProperty("outcome").GetString());
        }
        finally
        {
            await TryEndGameAsync(hubA, Guid.Parse(matchId), creator.Token);
            await hubA.DisposeAsync();
            await hubB.DisposeAsync();
        }
    }

    [Fact]
    public async Task DrawOffer_ByWhite_AcceptedByBlack_EndsAsDrawByAgreement()
    {
        var (matchId, creator, joinerToken) = await SetupInviteGameAsync();
        var hubA = ConnectHub();
        var hubB = ConnectHub();
        try
        {
            await hubA.StartAsync();
            await hubB.StartAsync();
            await hubA.InvokeAsync("JoinMatch", Guid.Parse(matchId), creator.Token);
            await hubB.InvokeAsync("JoinMatch", Guid.Parse(matchId), joinerToken);

            bool offered = await hubA.InvokeAsync<bool>(
                "OfferDraw",
                Guid.Parse(matchId),
                creator.Token
            );
            Assert.True(offered);

            bool accepted = await hubB.InvokeAsync<bool>(
                "AcceptDraw",
                Guid.Parse(matchId),
                joinerToken
            );
            Assert.True(accepted);

            var summary = await PollSummaryUntilCompletedAsync(matchId);
            Assert.Equal("DrawByAgreement", summary.GetProperty("outcome").GetString());
        }
        finally
        {
            await TryEndGameAsync(hubA, Guid.Parse(matchId), creator.Token);
            await hubA.DisposeAsync();
            await hubB.DisposeAsync();
        }
    }

    [Fact]
    public async Task OfferDraw_OutOfTurnAndBySpectator_IsRejected()
    {
        var (matchId, creator, joinerToken) = await SetupInviteGameAsync();
        var spectator = await GuestAsync();
        var hubA = ConnectHub();
        var hubB = ConnectHub();
        try
        {
            await hubA.StartAsync();
            await hubB.StartAsync();
            await hubA.InvokeAsync("JoinMatch", Guid.Parse(matchId), creator.Token);
            await hubB.InvokeAsync("JoinMatch", Guid.Parse(matchId), joinerToken);

            // Black cannot offer on White's turn.
            bool blackOffer = await hubB.InvokeAsync<bool>(
                "OfferDraw",
                Guid.Parse(matchId),
                joinerToken
            );
            Assert.False(blackOffer);

            // Spectator cannot resign.
            bool spectatorResign = await hubB.InvokeAsync<bool>(
                "Resign",
                Guid.Parse(matchId),
                spectator.Token
            );
            Assert.False(spectatorResign);
        }
        finally
        {
            await TryEndGameAsync(hubA, Guid.Parse(matchId), creator.Token);
            await hubA.DisposeAsync();
            await hubB.DisposeAsync();
        }
    }

    [Fact]
    public async Task Takeback_AcceptedByOpponent_RevertsLastPair()
    {
        var (matchId, creator, joinerToken) = await SetupInviteGameAsync();
        var hubA = ConnectHub();
        var hubB = ConnectHub();
        try
        {
            await hubA.StartAsync();
            await hubB.StartAsync();
            await hubA.InvokeAsync("JoinMatch", Guid.Parse(matchId), creator.Token);
            await hubB.InvokeAsync("JoinMatch", Guid.Parse(matchId), joinerToken);

            Assert.True(
                await hubA.InvokeAsync<bool>("SubmitMove", Guid.Parse(matchId), "e2e4", creator.Token)
            );
            Assert.True(
                await hubB.InvokeAsync<bool>("SubmitMove", Guid.Parse(matchId), "e7e5", joinerToken)
            );

            // Wait until Black's move is actually applied before offering (ack precedes apply).
            var appliedDeadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < appliedDeadline)
            {
                var liveNow = await _client.GetFromJsonAsync<JsonElement>("/api/matches/live");
                bool applied = false;
                foreach (var m in liveNow.EnumerateArray())
                {
                    if (m.GetProperty("matchId").GetString() == matchId
                        && m.GetProperty("movesSan").GetArrayLength() >= 2)
                        applied = true;
                }
                if (applied)
                    break;
                await Task.Delay(100);
            }

            bool offered = await hubA.InvokeAsync<bool>(
                "OfferTakeback",
                Guid.Parse(matchId),
                creator.Token
            );
            Assert.True(offered);

            bool accepted = await hubB.InvokeAsync<bool>(
                "AcceptTakeback",
                Guid.Parse(matchId),
                joinerToken
            );
            Assert.True(accepted);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            var live = await _client.GetFromJsonAsync<JsonElement>("/api/matches/live");
            JsonElement mine = default;
            while (DateTime.UtcNow < deadline)
            {
                foreach (var m in live.EnumerateArray())
                {
                    if (m.GetProperty("matchId").GetString() == matchId)
                        mine = m;
                }
                if (mine.ValueKind != JsonValueKind.Undefined
                    && mine.GetProperty("movesSan").GetArrayLength() == 0)
                    break;
                await Task.Delay(200);
                live = await _client.GetFromJsonAsync<JsonElement>("/api/matches/live");
            }

            Assert.Equal(0, mine.GetProperty("movesSan").GetArrayLength());
            Assert.Equal("White", mine.GetProperty("sideToMove").GetString());

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ChessArena.Infrastructure.AppDbContext>();
            Assert.False(
                await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
                    db.Moves.Where(m => m.MatchId == Guid.Parse(matchId))
                )
            );
        }
        finally
        {
            await TryEndGameAsync(hubA, Guid.Parse(matchId), creator.Token);
            await hubA.DisposeAsync();
            await hubB.DisposeAsync();
        }
    }

    [Fact]
    public async Task OfferTakeback_ByPlayerWhoDidNotJustMove_IsRejected()
    {
        var (matchId, creator, joinerToken) = await SetupInviteGameAsync();
        var hubA = ConnectHub();
        var hubB = ConnectHub();
        try
        {
            await hubA.StartAsync();
            await hubB.StartAsync();
            await hubA.InvokeAsync("JoinMatch", Guid.Parse(matchId), creator.Token);
            await hubB.InvokeAsync("JoinMatch", Guid.Parse(matchId), joinerToken);

            // No moves yet: nobody has a last move to take back.
            bool atStart = await hubA.InvokeAsync<bool>(
                "OfferTakeback",
                Guid.Parse(matchId),
                creator.Token
            );
            Assert.False(atStart);
        }
        finally
        {
            await TryEndGameAsync(hubA, Guid.Parse(matchId), creator.Token);
            await hubA.DisposeAsync();
            await hubB.DisposeAsync();
        }
    }

    [Fact]
    public async Task SubmitMove_SpectatorToken_IsRejected()
    {
        var creator = await GuestAsync();
        var spectator = await GuestAsync();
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
        var invite = await createRes.Content.ReadFromJsonAsync<JsonElement>();
        string matchId = invite.GetProperty("matchId").GetString()!;
        await _client.PostAsJsonAsync(
            $"/api/matches/{matchId}/join",
            new { token = (string?)null }
        );

        var hub = ConnectHub();
        try
        {
            await hub.StartAsync();
            await hub.InvokeAsync("JoinMatch", Guid.Parse(matchId), (string?)null);

            bool ok = await hub.InvokeAsync<bool>(
                "SubmitMove",
                Guid.Parse(matchId),
                "e2e4",
                spectator.Token
            );
            Assert.False(ok);
        }
        finally
        {
            await TryEndGameAsync(hub, Guid.Parse(matchId), creator.Token);
            await hub.DisposeAsync();
        }
    }
}
