namespace ChessArena.Tests;

using System.Text.Json;
using ChessArena.Api;
using ChessArena.Domain;

public class JsonContractTests
{
    [Fact]
    public void MatchSnapshot_SourceGeneratedJson_KeepsCamelCaseWireShape()
    {
        var snapshot = new MatchSnapshot(
            MatchId: Guid.NewGuid(),
            WhitePlayerId: Guid.NewGuid(),
            BlackPlayerId: Guid.NewGuid(),
            WhiteName: "White",
            BlackName: "Black",
            Fen: Board.StartFen,
            SideToMove: "White",
            WhiteRemaining: TimeSpan.FromSeconds(180),
            BlackRemaining: TimeSpan.FromSeconds(170),
            ServerNowMs: 1_700_000_000_000,
            Status: "InProgress",
            Category: "Blitz",
            Moves: ["e2e4"],
            MovesSan: ["e4"],
            LegalDests: new() { ["e2"] = ["e3", "e4"] },
            InCheck: false,
            CheckSquare: null,
            DrawOfferBy: null,
            TakebackBy: null,
            ReadyWhite: true,
            ReadyBlack: true
        );

        string json = JsonSerializer.Serialize(snapshot, AppJsonContext.Default.MatchSnapshot);
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        Assert.Equal(snapshot.MatchId, root.GetProperty("matchId").GetGuid());
        Assert.Equal("White", root.GetProperty("sideToMove").GetString());
        Assert.Equal("00:03:00", root.GetProperty("whiteRemaining").GetString());
        Assert.Equal("Blitz", root.GetProperty("category").GetString());
        Assert.Equal("e2e4", root.GetProperty("moves")[0].GetString());
        Assert.Equal("e4", root.GetProperty("movesSan")[0].GetString());
        Assert.Equal("e3", root.GetProperty("legalDests").GetProperty("e2")[0].GetString());
        Assert.True(root.GetProperty("readyWhite").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("checkSquare").ValueKind);
    }

    [Fact]
    public void MatchmakingStatusResponse_OmitsUnsetFields()
    {
        string waiting = JsonSerializer.Serialize(
            new MatchmakingStatusResponse("waiting", QueueId: Guid.NewGuid()),
            AppJsonContext.Default.MatchmakingStatusResponse
        );
        using (var doc = JsonDocument.Parse(waiting))
        {
            Assert.Equal("waiting", doc.RootElement.GetProperty("status").GetString());
            Assert.True(doc.RootElement.TryGetProperty("queueId", out _));
            Assert.False(doc.RootElement.TryGetProperty("matchId", out _));
        }

        string unknown = JsonSerializer.Serialize(
            new MatchmakingStatusResponse("unknown"),
            AppJsonContext.Default.MatchmakingStatusResponse
        );
        using var unknownDoc = JsonDocument.Parse(unknown);
        Assert.False(unknownDoc.RootElement.TryGetProperty("queueId", out _));
        Assert.False(unknownDoc.RootElement.TryGetProperty("matchId", out _));
    }
}
