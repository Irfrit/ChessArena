using System.Text.Json;
using System.Text.Json.Serialization;
using ChessArena.Application;

namespace ChessArena.Api;

public sealed record HealthResponse(string Status);

// Null members are omitted so each poll response keeps the exact shape the client expects.
public sealed record MatchmakingStatusResponse(
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MatchId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? QueueId = null
);

// Shared shape for DrawOffered / DrawOfferDeclined / TakebackOffered / TakebackDeclined.
public sealed record OfferEventPayload(Guid MatchId, string By);

public sealed record GameEndedPayload(Guid MatchId, string Outcome);

// Source-generated metadata for every shape on the HTTP/SignalR hot paths.
// Web defaults keep the camelCase names the Svelte client and tests already expect.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(MatchSnapshot))]
[JsonSerializable(typeof(List<MatchSnapshot>))]
[JsonSerializable(typeof(MovePlayedPayload))]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(MatchmakingStatusResponse))]
[JsonSerializable(typeof(OfferEventPayload))]
[JsonSerializable(typeof(GameEndedPayload))]
[JsonSerializable(typeof(AuthRequest))]
[JsonSerializable(typeof(CreateBotRequest))]
[JsonSerializable(typeof(CreatePlayerRequest))]
[JsonSerializable(typeof(CreateMatchRequest))]
[JsonSerializable(typeof(CreateInviteRequest))]
[JsonSerializable(typeof(JoinMatchRequest))]
[JsonSerializable(typeof(MatchmakingRequest))]
[JsonSerializable(typeof(PlayerSpec))]
[JsonSerializable(typeof(PositionEvalResponse))]
[JsonSerializable(typeof(MatchHistoryItem))]
[JsonSerializable(typeof(List<MatchHistoryItem>))]
public partial class AppJsonContext : JsonSerializerContext;
